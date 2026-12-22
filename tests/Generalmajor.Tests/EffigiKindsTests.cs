using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

// Images of other kinds, made and read by the real qemu-img, zstd, xz and libewf's programs. They are looked for in the folder that the
// environment variable GENERALMAJOR_TOOLS names, else in publish\tools of this solution ("dotnet publish" puts them there).
// Where they are not found, the tests that need them fail if the variable is set (a release sets it), and else pass without having tested anything.
public sealed partial class EffigiTests
{
    internal static readonly string? named = Environment.GetEnvironmentVariable("GENERALMAJOR_TOOLS");
    internal static readonly string tools = named ?? Up(AppContext.BaseDirectory);
    private static readonly string none = EffigiTools.Folder;

    private static string Up(string? at)
    {
        while (at is not null && !File.Exists(Path.Combine(at, "Spoke-Generalmajor.slnx"))) at = Path.GetDirectoryName(at);
        return at is null ? "" : Path.Combine(at, "publish", "tools");
    }

    private static bool WithTools()
    {
        EffigiTools.Folder = tools;
        var there = File.Exists(EffigiTools.QemuImg) && File.Exists(EffigiTools.Zstd) && File.Exists(EffigiTools.Xz) && EffigiEwf.Missing.Length == 0;
        Assert.True(there || named is null, $"GENERALMAJOR_TOOLS names {named}, but not all the programs are there.");
        return there;
    }

    /// <summary>Like a used disk of 4 MiB: a partition table, and data among empty space.</summary>
    private static byte[] SmallDisk()
    {
        var b = new byte[4 * MiB];
        Put32(b, 440, 0x12345678);
        b[450] = 0x83; Put32(b, 454, 2048); Put32(b, 458, 4096); Put16(b, 510, 0xAA55);
        new Random(5).NextBytes(b.AsSpan(MiB, 300_000));
        Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("the same words again and again ", 9000))).CopyTo(b, 2 * MiB);
        new Random(6).NextBytes(b.AsSpan(4 * MiB - 700));
        return b;
    }

    private EffigiRequest From(string image, string to) => new() { Old = EffigiImages.Source(image).Disk ?? throw new InvalidOperationException(EffigiImages.Source(image).Why), NewImage = Path.Combine(dir, to), Root = Path.Combine(dir, "copies"), Volumes = () => Volume(dir) };

    /// <summary>The disk inside an image, by way of a convert into a raw one.</summary>
    private byte[] Inside(string image)
    {
        var raw = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".img");
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(image, raw))));
        return File.ReadAllBytes(raw);
    }

    private void NothingLeft() => Assert.DoesNotContain(Directory.GetFiles(dir, "*.effigi-*", SearchOption.AllDirectories), f => !f.EndsWith(".effigi-report.txt", StringComparison.Ordinal) && !f.EndsWith(".effigi-e01.txt", StringComparison.Ordinal));

    // ---- made

    [Theory]
    [InlineData("vhdx")]
    [InlineData("qcow2")]
    [InlineData("vmdk")]
    [InlineData("vdi")]
    [InlineData("hdd")]
    [InlineData("zst")]
    public void With_the_programs_a_disk_becomes_an_image_of_another_kind(string format)
    {
        if (!WithTools()) return;
        var s = Two();
        var plain = Path.Combine(dir, "plain.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s) with { New = null, NewImage = plain, Volumes = () => Volume(dir) })));
        var file = EffigiImages.PathOn(Volume(dir)[0], EffigiDisk.All(s)[0], format, new(2026, 12, 11));
        Assert.EndsWith("2026-12-11 Old Disk WD10 123456." + (format == "zst" ? "img.zst" : format), file);
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = file, Volumes = () => Volume(dir) });
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(["Partition table check", "Image file", "Damaged files", .. format == "zst" ? ["Packed into zstd", "Checked the zstd file"] : new[] { $"Made the {format} file", "Compared" }, "Raw working copy"], job.Steps.Select(x => x.Step));
        NothingLeft();
        Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.SparseFile) && format == "vhdx", "Windows opens no VHDX that is sparse");
        Assert.Equal((true, format, OldSize), (EffigiImages.About(file).Ok, EffigiImages.About(file).Format, EffigiImages.About(file).DiskSize));
        Assert.Equal(file, Assert.Single(EffigiImages.Find(Volume(dir))).Path);
        Assert.Equal(("GPT", 4), (EffigiImages.Source(file).Disk!.Style, EffigiImages.Source(file).Disk!.Parts.Count));
        Same(File.ReadAllBytes(plain), Inside(file));
        NothingLeft();
    }

    [Theory]
    [InlineData("vhdx", "img")]
    [InlineData("qcow2", "img")]
    [InlineData("vmdk", "vhd")]
    [InlineData("vdi", "qcow2")]
    [InlineData("hdd", "vhdx")]
    [InlineData("img.zst", "vhdx")]
    [InlineData("qcow2", "img.zst")]
    [InlineData("vhd", "img.zst")]
    [InlineData("vhd", "vmdk")]
    public void With_the_programs_one_image_becomes_another(string first, string second)
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        var from = Write("from.img", disk);
        // Letters of other languages and a comma, which qemu-img reads as its own.
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(from, "Fjern, æøå." + first))));
        var one = Path.Combine(dir, "Fjern, æøå." + first);
        var job = new EffigiJob(Storage(), From(one, "two." + second) with { Level = "fast" });
        Assert.StartsWith($"done: Converted into {EffigiImages.FormatOf("x." + second)} and compared", Run(job));
        Assert.Contains(job.Steps, x => x is { Step: "Compared" or "Checked the zstd file", Ok: true });
        Same(disk, Inside(Path.Combine(dir, "two." + second)));
        Same(disk, File.ReadAllBytes(from));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_a_vmdk_for_ESXi_is_one_packed_stream()
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(Write("from.img", disk), "x.vmdk") with { Esxi = true })));
        Assert.Contains("streamOptimized", Encoding.Latin1.GetString(Image("x.vmdk")));
        Same(disk, Inside(Path.Combine(dir, "x.vmdk")));
    }

    [Fact]
    public void With_the_programs_the_zstd_levels_differ_and_the_hash_is_the_disks()
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        // Data with something in it for a higher level to find.
        for (var i = 0; i < MiB; i++) disk[2 * MiB + i] = (byte)(Math.Sin(i / 7.0) * Math.Cos(i / 1013.0) * 60 + i * 31 % 5);
        var from = Write("from.img", disk);
        var sizes = new List<long>();
        foreach (var level in new[] { "fast", "normal", "best" })
        {
            var job = new EffigiJob(Storage(), From(from, level + ".img.zst") with { Level = level });
            Assert.StartsWith("done: ", Run(job));
            Assert.Contains(System.Convert.ToHexString(SHA256.HashData(disk)), job.Steps.First(x => x.Step == "Checked the zstd file").Message);
            Assert.Contains("SHA-256 of the disk inside:  " + System.Convert.ToHexString(SHA256.HashData(disk)), File.ReadAllText(job.ReportFile));
            sizes.Add(new FileInfo(Path.Combine(dir, level + ".img.zst")).Length);
        }
        Assert.True(sizes[0] > sizes[1] && sizes[1] > sizes[2], string.Join(' ', sizes));
    }

    [Fact]
    public void With_the_programs_an_every_byte_copy_into_zstd_keeps_the_disks_own_hash()
    {
        if (!WithTools()) return;
        var s = Two();
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = Path.Combine(dir, "all.img.zst"), EveryByte = true, Volumes = () => Volume(dir) });
        Assert.StartsWith("done: ", Run(job));
        var hash = System.Convert.ToHexString(SHA256.HashData(Image("old.img")));
        Assert.Contains(hash, job.Steps.First(x => x.Step == "Hashes of the copy").Message);
        Assert.Contains(hash, job.Steps.First(x => x.Step == "Checked the zstd file").Message);
        Same(Image("old.img"), Inside(Path.Combine(dir, "all.img.zst")));
    }

    [Theory]
    [InlineData("qcow2", "Comparing")]
    [InlineData("qcow2", "Making the qcow2 file")]
    [InlineData("img.zst", "Packing into zstd")]
    [InlineData("img.zst", "Checking the zstd file")]
    [InlineData("clonezilla", "Writing the Clonezilla image")]
    [InlineData("clonezilla", "Checking the Clonezilla image")]
    [InlineData("E01", "Packing into E01")]
    [InlineData("E01", "Checking the E01")]
    public void With_the_programs_a_stop_keeps_the_raw_copy_and_Go_on_only_makes_the_file(string format, string phase)
    {
        if (!WithTools()) return;
        var s = Two();
        var file = Path.Combine(dir, "x." + format);
        var ask = Ask(s) with { New = null, NewImage = file, Volumes = () => Volume(dir) };
        using var stop = new CancellationTokenSource();
        var job = new EffigiJob(s, ask);
        using var watch = new System.Threading.Timer(_ => { if (job.Phase == phase) stop.Cancel(); }, null, 0, 1);
        var said = Run(job, stop.Token);
        // The work may be over before the stop is seen: then there is nothing to go on with.
        if (said.StartsWith("done: ", StringComparison.Ordinal)) return;
        Assert.StartsWith($"stopped: Stopped. The {EffigiTools.Word(EffigiImages.FormatOf(file))} was not finished, so it was deleted.", said);
        Assert.False(File.Exists(file) || Directory.Exists(file));
        Assert.Equal(OldSize, new FileInfo(file + EffigiImages.Working).Length);
        var read = 0;
        var again = new EffigiJob(s, ask) { Open = Pretend.FromLater((_, _) => read++) };
        Assert.StartsWith("done: ", Run(again));
        Assert.Equal((0, job.Folder), (read, again.Folder));
        Assert.True(EffigiImages.About(file).Ok);
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_a_file_that_could_not_be_made_leaves_the_raw_copy()
    {
        if (!WithTools()) return;
        var s = Two();
        var file = Path.Combine(dir, "x.qcow2");
        // A folder with the file's name comes there while the disk is copied.
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = file, Volumes = () => Volume(dir) }) { Open = Pretend.To((_, _) => Directory.CreateDirectory(file)) };
        Assert.StartsWith("failed: A file with this name is already there.", Run(job));
        Assert.Equal(OldSize, new FileInfo(file + EffigiImages.Working).Length);
        Assert.True(Directory.Exists(file));
    }

    // ---- read

    private static byte[] Big(long v, int bytes) { var b = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); return b[^bytes..]; }

    private static byte[] Zlib(byte[] data)
    {
        var m = new MemoryStream();
        using (var z = new ZLibStream(m, CompressionLevel.Fastest, true)) z.Write(data);
        return m.ToArray();
    }

    /// <summary>bochs: a "Growing" redolog, version 2, as published.</summary>
    private static byte[] Bochs(byte[] raw)
    {
        const int Extent = 32768;
        var n = raw.Length / Extent;
        var h = new byte[Ss];
        "Bochs Virtual HD Image"u8.CopyTo(h); "Redolog"u8.CopyTo(h.AsSpan(32)); "Growing"u8.CopyTo(h.AsSpan(48));
        Put32(h, 64, 0x20000); Put32(h, 68, 512); Put32(h, 72, n); Put32(h, 76, 512); Put32(h, 80, Extent); Put64(h, 88, raw.Length);
        var ones = Enumerable.Repeat((byte)255, 512).ToArray();
        return [.. h, .. Enumerable.Range(0, n).SelectMany(BitConverter.GetBytes), .. Enumerable.Range(0, n).SelectMany(i => ones.Concat(raw[(i * Extent)..((i + 1) * Extent)]))];
    }

    /// <summary>cloop: V2.0, as published.</summary>
    private static byte[] Cloop(byte[] raw)
    {
        const int Block = 65536;
        var n = raw.Length / Block;
        var head = new byte[128];
        "#!/bin/sh\n#V2.0 Format\nmodprobe cloop file=$0 && mount -r -t iso9660 /dev/cloop $1\n"u8.CopyTo(head);
        var blocks = Enumerable.Range(0, n).Select(i => Zlib(raw[(i * Block)..((i + 1) * Block)])).ToList();
        var at = 128L + 8 + 8 * (n + 1);
        return [.. head, .. Big(Block, 4), .. Big(n, 4), .. Enumerable.Range(0, n + 1).SelectMany(i => Big(at + blocks.Take(i).Sum(x => x.Length), 8)), .. blocks.SelectMany(x => x)];
    }

    /// <summary>dmg: a raw one, as published: the bytes, a list in XML, and 512 bytes that start with "koly".</summary>
    private static byte[] Dmg(byte[] raw)
    {
        var sectors = raw.Length / Ss;
        var mish = new byte[204];
        "mish"u8.CopyTo(mish);
        Big(1, 4).CopyTo(mish, 4); Big(sectors, 8).CopyTo(mish, 16); Big(2, 4).CopyTo(mish, 36);
        byte[] Chunk(long type, long start, long count, long at, long length) => [.. Big(type, 4), .. Big(0, 4), .. Big(start, 8), .. Big(count, 8), .. Big(at, 8), .. Big(length, 8)];
        byte[] all = [.. mish, .. Chunk(1, 0, sectors, 0, raw.Length), .. Chunk(0xFFFFFFFF, sectors, 0, raw.Length, 0)];
        var list = Encoding.ASCII.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\">\n<dict>\n\t<key>resource-fork</key>\n\t<dict>\n\t\t<key>blkx</key>\n\t\t<array>\n\t\t\t<dict>\n\t\t\t\t<key>Data</key>\n\t\t\t\t<data>\n\t\t\t\t{System.Convert.ToBase64String(all)}\n\t\t\t\t</data>\n\t\t\t</dict>\n\t\t</array>\n\t</dict>\n</dict>\n</plist>\n");
        var koly = new byte[Ss];
        "koly"u8.CopyTo(koly);
        foreach (var (at, b) in new[] { (4, Big(4, 4)), (8, Big(512, 4)), (12, Big(1, 4)), (32, Big(raw.Length, 8)), (0xD8, Big(raw.Length, 8)), (0xE0, Big(list.Length, 8)), (0x1EC, Big(sectors, 8)) }) b.CopyTo(koly, at);
        return [.. raw, .. list, .. koly];
    }

    private static byte[] Gzip(byte[] raw)
    {
        var m = new MemoryStream();
        using (var z = new GZipStream(m, CompressionLevel.Fastest, true)) z.Write(raw);
        return m.ToArray();
    }

    /// <summary>What a program of the bundle says.</summary>
    private static byte[] Bundled(string program, params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var m = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(m);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return m.ToArray();
    }

    /// <summary>That disk as an image of that kind, not made by Effigi.</summary>
    private string Sample(string kind, byte[] disk)
    {
        var raw = Write("sample.raw", disk);
        var file = Path.Combine(dir, "sample." + kind);
        switch (kind)
        {
            case "bochs": File.WriteAllBytes(file, Bochs(disk)); break;
            case "cloop": File.WriteAllBytes(file, Cloop(disk)); break;
            case "dmg": File.WriteAllBytes(file, Dmg(disk)); break;
            case "img.gz": File.WriteAllBytes(file, Gzip(disk)); break;
            case "img.xz": File.WriteAllBytes(file, Bundled(EffigiTools.Xz, "-c", "-0", raw)); break;
            case "E01" or "Ex01": Bundled(Path.Combine(EffigiTools.Folder, "ewf", "ewfacquire.exe"), "-u", "-f", kind == "E01" ? "encase6" : "encase7-v2", "-t", EffigiEwf.Name(Path.Combine(dir, "sample")), EffigiEwf.Name(raw)); break;
            case "img.zst": File.WriteAllBytes(file, Bundled(EffigiTools.Zstd, "-c", "-q", "-1", raw)); break;
            case "split.vmdk" or "flat.vmdk": Bundled(EffigiTools.QemuImg, "convert", "-f", "raw", "-O", "vmdk", "-o", "subformat=" + (kind == "split.vmdk" ? "twoGbMaxExtentSparse" : "monolithicFlat"), raw, file); break;
            default: Bundled(EffigiTools.QemuImg, "convert", "-f", "raw", "-O", kind switch { "vhd" => "vpc", "hdd" or "hds" => "parallels", _ => kind }, raw, file); break;
        }
        return file;
    }

    [Theory]
    [InlineData("vhdx")]
    [InlineData("vhd")]
    [InlineData("qcow2")]
    [InlineData("vmdk")]
    [InlineData("split.vmdk")]
    [InlineData("flat.vmdk")]
    [InlineData("vdi")]
    [InlineData("hdd")]
    [InlineData("hds")]
    [InlineData("dmg")]
    [InlineData("qed")]
    [InlineData("qcow")]
    [InlineData("bochs")]
    [InlineData("cloop")]
    [InlineData("img.gz")]
    [InlineData("img.xz")]
    [InlineData("img.zst")]
    [InlineData("E01")]
    [InlineData("Ex01")]
    public void With_the_programs_an_image_of_another_kind_is_read(string kind)
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        var file = Sample(kind, disk);
        var before = File.ReadAllBytes(file);
        var (d, why) = EffigiImages.Source(file);
        Assert.True(d is not null, why);
        // qemu-img rounds a growing .vhd up to whole cylinders.
        Assert.True(kind == "vhd" ? d.Size >= disk.Length : d.Size == disk.Length, $"{d.Size}");
        Assert.Equal(("MBR", 1), (d.Style, d.Parts.Count));
        var inside = Inside(file);
        Same(disk, inside.AsSpan(0, disk.Length));
        Only(0, inside.AsSpan(disk.Length));
        // Known by its bytes, under any name.
        if (kind is not ("vhd" or "split.vmdk" or "flat.vmdk" or "E01" or "Ex01"))
        {
            File.Copy(file, Path.Combine(dir, "unnamed.bin"));
            Assert.Equal(d.ImageFormat, EffigiImages.Source(Path.Combine(dir, "unnamed.bin")).Disk!.ImageFormat);
        }
        Same(before, File.ReadAllBytes(file));
        NothingLeft();
    }

    [Theory]
    [InlineData("vhdx")]
    [InlineData("img.gz")]
    [InlineData("E01")]
    public void With_the_programs_an_image_of_another_kind_goes_onto_a_disk(string kind)
    {
        if (!WithTools()) return;
        var disk = GptDisk();
        var s = Two();
        File.WriteAllBytes(Path.Combine(dir, "old.img"), disk);
        var file = Sample(kind, disk);
        var ask = Ask(s) with { Old = EffigiImages.Source(file).Disk! };
        // Stopped while the disk is written: what was unpacked is used again.
        using var stop = new CancellationTokenSource();
        Assert.StartsWith("stopped: ", Run(new EffigiJob(s, ask) { Open = Pretend.To((_, _) => stop.Cancel()) }, stop.Token));
        var work = file + ".effigi-unpacked.raw";
        var made = File.GetLastWriteTimeUtc(work);
        File.SetLastWriteTimeUtc(work, made.AddDays(-1));
        var unpacked = true;
        var job = new EffigiJob(s, ask) { Open = (d, w) => { unpacked &= File.GetLastWriteTimeUtc(work) == made.AddDays(-1); return EffigiMedium.Open(d, w); } };
        Assert.StartsWith("done: ", Run(job));
        Assert.True(unpacked);
        Assert.DoesNotContain(job.Steps, x => !x.Ok);
        var n = Image("new.img");
        Same(disk.AsSpan((int)EfiAt, (int)EfiSize), n.AsSpan((int)EfiAt, (int)EfiSize));
        Same(disk.AsSpan((int)(WinAt + 1000 * Cluster), 100 * Cluster), n.AsSpan((int)(WinAt + 1000 * Cluster), 100 * Cluster));
        Same(disk.AsSpan((int)RecAt, (int)RecSize), n.AsSpan((int)job.Plan!.Move!.To, (int)RecSize));
        NothingLeft();
    }

    [Theory]
    [InlineData("vhdx")]
    [InlineData("vhd")]
    [InlineData("qcow2")]
    [InlineData("vmdk")]
    [InlineData("vdi")]
    [InlineData("hdd")]
    [InlineData("qed")]
    [InlineData("cloop")]
    [InlineData("img.gz")]
    [InlineData("img.xz")]
    [InlineData("img.zst")]
    [InlineData("E01")]
    public void With_the_programs_an_image_that_is_cut_short_or_damaged_makes_nothing(string kind)
    {
        if (!WithTools()) return;
        var file = Sample(kind, SmallDisk());
        var b = File.ReadAllBytes(file);
        Write("cut." + kind, b[..^(b.Length / 3)]);
        // Only these carry a checksum of every byte.
        if (kind.StartsWith("img.", StringComparison.Ordinal) || kind == "E01")
        {
            b[200_000] ^= 0x55;
            Write("bad." + kind, b);
        }
        var ask = From(Path.Combine(dir, "sample.raw"), "to.img");
        foreach (var name in new[] { "cut", "bad" })
        {
            var f = Path.Combine(dir, $"{name}.{kind}");
            var (d, why) = EffigiImages.Source(f);
            if (d is null) Assert.NotEqual("", why);
            else
                foreach (var to in new[] { "to.img", "to.qcow2" })
                {
                    Assert.StartsWith("failed: ", Run(new EffigiJob(Storage(), ask with { Old = d, NewImage = Path.Combine(dir, to) })));
                    Assert.False(File.Exists(Path.Combine(dir, to)));
                }
            NothingLeft();
        }
    }

    [Fact]
    public void With_the_programs_a_stop_while_unpacking_leaves_nothing()
    {
        if (!WithTools()) return;
        using var stop = new CancellationTokenSource();
        var job = new EffigiJob(Storage(), From(Sample("img.gz", GptDisk()), "to.img"));
        using var watch = new System.Threading.Timer(_ => { if (job.Phase.StartsWith("Unpacking", StringComparison.Ordinal)) stop.Cancel(); }, null, 0, 1);
        if (Run(job, stop.Token) is var said && said.StartsWith("done: ", StringComparison.Ordinal)) return;
        Assert.StartsWith("stopped: ", said);
        Assert.False(File.Exists(Path.Combine(dir, "to.img")));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_images_that_cannot_be_used_say_why()
    {
        if (!WithTools()) return;
        string Why(string file) => EffigiImages.Source(Path.Combine(dir, file)).Why;
        var raw = Write("base.raw", SmallDisk());
        foreach (var (kind, name) in new[] { ("qcow2", "diff.qcow2"), ("qed", "diff.qed"), ("qcow", "diff.qcow") })
        {
            Bundled(EffigiTools.QemuImg, "create", "-f", kind, "-F", "raw", "-b", raw, Path.Combine(dir, name));
            Assert.StartsWith("This image holds only what differs from another image file", Why(name));
        }
        // The data in another file.
        Bundled(EffigiTools.QemuImg, "create", "-f", "qcow2", "-o", "data_file=" + Path.Combine(dir, "other.raw"), Path.Combine(dir, "data.qcow2"), "1M");
        Assert.StartsWith("This image holds only what differs from another image file", Why("data.qcow2"));
        Sample("split.vmdk", SmallDisk());
        File.Delete(Path.Combine(dir, "sample.split-s001.vmdk"));
        Assert.StartsWith("A part of this VMDK is missing (sample.split-s001.vmdk)", Why("sample.split.vmdk"));
        File.WriteAllText(Path.Combine(dir, "far.vmdk"), File.ReadAllText(Path.Combine(dir, "sample.split.vmdk")).Replace("sample.split-s001.vmdk", @"\\.\PhysicalDrive9", StringComparison.Ordinal));
        Assert.StartsWith("This VMDK names files in another folder", Why("far.vmdk"));
        foreach (var kind in new[] { "vhdx", "qcow2", "vmdk", "vdi", "hdd", "dmg", "qed", "qcow", "bochs", "cloop", "gz", "xz", "zst" })
        {
            Write("wrong." + kind, SmallDisk());
            Assert.StartsWith($"This file ends in .{kind} but its bytes are not those of that kind", Why("wrong." + kind));
        }
        var tar = new byte[2048];
        "ustar"u8.CopyTo(tar.AsSpan(257));
        Write("files.img.gz", Gzip(tar));
        Write("files.tar.gz", Gzip(new byte[2048]));
        Write("odd.img.gz", Gzip(new byte[2000]));
        Write("small.img.gz", Gzip(new byte[100]));
        Assert.StartsWith("This is a compressed archive (tar)", Why("files.img.gz"));
        Assert.StartsWith("This is a compressed archive (tar)", Why("files.tar.gz"));
        Assert.Contains("2000 bytes, which is not a whole number of 512-byte sectors", Why("odd.img.gz"));
        Assert.Contains("less than one sector", Why("small.img.gz"));
        var secret = SmallDisk();
        "encrcdsa"u8.CopyTo(secret);
        "koly"u8.CopyTo(secret.AsSpan(secret.Length - 512));
        Write("secret.dmg", secret);
        Assert.StartsWith("This Apple disk image is encrypted", Why("secret.dmg"));
    }

    // ---- without the programs

    [Fact]
    public void Without_the_programs_every_other_kind_says_which_one_is_missing()
    {
        EffigiTools.Folder = Path.Combine(dir, "nothing here");
        Assert.Equal(["vhdx qemu-img.exe", "vhd ", "img ", "qcow2 qemu-img.exe", "vmdk qemu-img.exe", "vdi qemu-img.exe", "hdd qemu-img.exe", "e01 ewfacquire.exe", "ex01 ewfacquire.exe", "aff4 ", "zst zstd.exe", "lz4 ", "clonezilla zstd.exe"], EffigiImages.Made.Select(f => $"{f} {EffigiImages.Needs(f)}"));
        Write("x.vhdx", [.. "vhdxfile"u8, .. new byte[MiB]]);
        Write("x.xz", [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0, .. new byte[MiB]]);
        Assert.Equal("Effigi cannot use this kind of image yet: that needs qemu-img.exe.", EffigiImages.About(Path.Combine(dir, "x.vhdx")).Message);
        Assert.Equal("Effigi cannot use .xz files yet: that needs xz.exe.", EffigiImages.About(Path.Combine(dir, "x.xz")).Message);
        // gzip is .NET's own.
        var disk = SmallDisk();
        Same(disk, Inside(Write("x.img.gz", Gzip(disk))));
        NothingLeft();
    }

    [Theory]
    [InlineData(@"\\.\PhysicalDrive9")]
    [InlineData(@"\\?\PhysicalDrive9")]
    [InlineData(@"\\?\C:\x.img")]
    [InlineData("//./PhysicalDrive9")]
    [InlineData(@"\\.\C:")]
    [InlineData(@"\??\PhysicalDrive9")]
    [InlineData(@"\\?\GLOBALROOT\Device\Harddisk9\Partition0")]
    public void No_program_is_ever_given_a_disk(string name)
    {
        // A program that would fail at once, were it started.
        EffigiTools.Folder = Path.Combine(dir, "tools");
        foreach (var p in new[] { EffigiTools.QemuImg, EffigiTools.Zstd, EffigiTools.Xz })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "not a program");
        }
        var plain = Path.Combine(dir, "x.img");
        Assert.Throws<EffigiException>(() => EffigiTools.Plain(name));
        Assert.Throws<EffigiException>(() => EffigiTools.Image(name, "img", 512));
        Assert.Throws<EffigiException>(() => EffigiTools.Image(name, "vhdx"));
        Assert.Throws<EffigiException>(() => EffigiTools.Convert(EffigiTools.Image(plain, "img", 512), name, "vhdx", _ => { }, default));
        Assert.Throws<EffigiException>(() => EffigiTools.Pack(_ => { }, 0, name, 1, default));
        Assert.Throws<EffigiException>(() => EffigiEwf.Name(name));
        Assert.Throws<EffigiException>(() => EffigiTools.Unpack(name, "zst", _ => true, default));
        Assert.NotEmpty(EffigiImages.TargetWhy(Real(1, 100L << 30), name + ".vhdx", Volume(dir)));
        Assert.False(EffigiImages.About(name).Ok);
    }

    [Fact]
    public void The_room_another_kind_takes_is_the_raw_copy_and_the_file_made_from_it()
    {
        var old = Real(1, 100L << 30);
        long Need(string format) => EffigiImages.Need(old, null, format, "exFAT", true).Bytes;
        Assert.Equal(100L << 30, Need("img"));
        Assert.Equal((100L << 30) + (100L << 30) / 100 * 101 + MiB, Need("zst"));
        Assert.Equal((100L << 30) + (100L << 30) / 100 * 101 + 40 * MiB, Need("qcow2"));
        Assert.Equal((200L << 30) + 2 * MiB, Need("hdd"));
        // An image file becomes another without a raw copy on that volume.
        EffigiTools.Folder = Path.Combine(dir, "nothing here");
        Assert.Equal(4L * MiB / 100 * 101 + MiB, EffigiImages.Need(EffigiImages.Source(Write("x.img", SmallDisk())).Disk!, null, "zst", "NTFS", true).Bytes);
    }

    [Fact]
    public void With_the_programs_streaming_zstd_skips_working_file_for_disk_and_gz_convert()
    {
        if (!WithTools()) return;
        var s = Two();
        var zst = Path.Combine(dir, "streamed.img.zst");
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = zst, EveryByte = true, StreamZstd = true, Volumes = () => Volume(dir) });
        Assert.StartsWith("done: ", Run(job));
        Assert.Contains(job.Steps, x => x.Step == "Packed into zstd" && x.Message.Contains("streamed directly"));
        Same(Image("old.img"), Inside(zst));
        NothingLeft();

        // Direct .img.gz -> .img.zst convert streams without unpacking to a working file.
        var disk = SmallDisk();
        var gz = Path.Combine(dir, "small.img.gz");
        using (var fs = File.Create(gz))
        using (var gzs = new GZipStream(fs, CompressionLevel.Fastest)) gzs.Write(disk);
        var zst2 = Path.Combine(dir, "from-gz.img.zst");
        var conv = new EffigiJob(Storage(), From(gz, "from-gz.img.zst"));
        Assert.StartsWith("done: ", Run(conv));
        Assert.Contains(conv.Steps, x => x.Step == "Packed into zstd" && x.Message.Contains("streamed directly"));
        Same(disk, Inside(zst2));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_an_ova_archive_converts_to_raw_image()
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        var raw = Write("ova-src.img", disk);
        var vmdk = Path.Combine(dir, "ova-src.vmdk");
        EffigiTools.Convert(EffigiTools.Image(raw, "img", disk.Length), vmdk, "vmdk", _ => { }, default, "subformat=streamOptimized");
        var ova = Path.Combine(dir, "sample.ova");
        using (var fs = File.Create(ova))
        using (var tar = new System.Formats.Tar.TarWriter(fs, System.Formats.Tar.TarEntryFormat.Ustar))
        {
            tar.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "sample.ovf") { DataStream = new MemoryStream("<Envelope/>"u8.ToArray()) });
            using var vf = File.OpenRead(vmdk);
            tar.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "sample-disk1.vmdk") { DataStream = vf });
        }
        var (d, why) = EffigiImages.Source(ova);
        Assert.Equal("", why);
        Assert.Equal(("ova", disk.Length, "MBR"), (d!.ImageFormat, d.Size, d.Style));
        var conv = new EffigiJob(Storage(), From(ova, "from-ova.img"));
        Assert.StartsWith("done: ", Run(conv));
        Same(disk, File.ReadAllBytes(Path.Combine(dir, "from-ova.img")));
        NothingLeft();
    }
}
