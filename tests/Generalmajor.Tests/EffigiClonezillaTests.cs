using System.Globalization;
using System.Text;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

// Clonezilla image folders. Those named With_the_programs need zstd and xz: see EffigiKindsTests.cs. The folders that are only
// read here are made by these tests themselves, after the published format; no real Clonezilla was at hand.
public sealed partial class EffigiTests
{
    private const int Block = 4096;

    /// <summary>How an image is made: blocks for a checksum (0: no checksums), each from its own start or not, and the last one there or not.</summary>
    private sealed record Make(int Per = 16, bool Fresh = true, bool Last = true, Action<byte[]>? Head = null);

    /// <summary>A partclone image, format 0002, of the blocks that hold something.</summary>
    private static byte[] Partclone(byte[] data, Make how)
    {
        static byte[] Sum(uint crc) => BitConverter.GetBytes(crc);
        var blocks = data.Length / Block;
        var used = Enumerable.Range(0, blocks).Where(i => data.AsSpan(i * Block, Block).IndexOfAnyExcept((byte)0) >= 0).ToList();
        var h = new byte[110];
        "partclone-image"u8.CopyTo(h); "0.3.23"u8.CopyTo(h.AsSpan(16)); "0002"u8.CopyTo(h.AsSpan(30)); "EXTFS"u8.CopyTo(h.AsSpan(36));
        Put16(h, 34, 0xC0DE); Put64(h, 52, data.Length); Put64(h, 60, blocks); Put64(h, 68, used.Count); Put64(h, 76, used.Count); Put32(h, 84, Block);
        Put32(h, 88, 18); Put16(h, 92, 2); Put16(h, 94, 64); Put16(h, 96, how.Per > 0 ? 0x20 : 0); Put16(h, 98, how.Per > 0 ? 4 : 0); Put32(h, 100, how.Per);
        h[104] = (byte)(how.Fresh ? 1 : 0);
        h[105] = 1;
        how.Head?.Invoke(h);
        Put32(h, 106, ~PartBackup.Crc(h.AsSpan(0, 106)));
        var bits = new byte[(blocks + 7) / 8];
        foreach (var i in used) bits[i / 8] |= (byte)(1 << i % 8);
        var all = new List<byte>([.. h, .. bits, .. Sum(~PartBackup.Crc(bits))]);
        var since = new List<byte>();
        foreach (var (i, n) in used.Select((i, n) => (i, n + 1)))
        {
            var b = data.AsSpan(i * Block, Block).ToArray();
            all.AddRange(b);
            since.AddRange(b);
            if (how.Per == 0 || n % how.Per != 0 && (n != used.Count || !how.Last)) continue;
            all.AddRange(Sum(~PartBackup.Crc(since.ToArray())));
            if (how.Fresh) since.Clear();
        }
        return [.. all];
    }

    /// <summary>A disk of 4 MiB with data in its one partition only.</summary>
    private static byte[] OnePartition()
    {
        var b = SmallDisk();
        b.AsSpan(4 * MiB - 700).Clear();
        new Random(7).NextBytes(b.AsSpan(512, 2000));
        return b;
    }

    private static string TableOf(params string[] rows) => "label: dos\nlabel-id: 0x12345678\ndevice: /dev/sdb\nunit: sectors\n\n" + string.Join('\n', rows) + "\n";

    private const string OneRow = "/dev/sdb1 : start=        2048, size=        4096, type=83, bootable";

    /// <summary>That disk as a Clonezilla folder, its partition's image in the files given.</summary>
    private string CloneOf(byte[] disk, params (string Name, byte[] Bytes)[] files)
    {
        var at = Path.Combine(dir, "a.clonezilla");
        Directory.CreateDirectory(at);
        void Put(string name, byte[] b) => File.WriteAllBytes(Path.Combine(at, name), b);
        Put("sdb-pt.sf", Encoding.ASCII.GetBytes(TableOf(OneRow)));
        Put("sdb-pt.parted", Encoding.ASCII.GetBytes($"Model: ATA Some (scsi)\nDisk /dev/sdb: {disk.Length / Ss}s\nSector size (logical/physical): 512B/512B\n"));
        Put("sdb-mbr", disk[..Ss]);
        Put("sdb-hidden-data-after-mbr", disk[Ss..MiB]);
        Put("clonezilla-img", [1]);
        foreach (var (name, b) in files) Put(name, b);
        return at;
    }

    private byte[] Packed(string how, byte[] b) => how switch
    {
        "" => b,
        "gz" => Gzip(b),
        "xz" => Bundled(EffigiTools.Xz, "-c", "-0", Write("pack.tmp", b)),
        _ => Bundled(EffigiTools.Zstd, "-c", "-q", "-1", Write("pack.tmp", b)),
    };

    [Theory]
    [InlineData("", 1, 16, true, true)]
    [InlineData("gz", 1, 256, true, true)]
    [InlineData("gz", 5, 16, false, true)]
    [InlineData("xz", 2, 7, true, false)]
    [InlineData("zst", 1, 7, false, false)]
    [InlineData("zst", 3, 0, true, true)]
    public void With_the_programs_a_Clonezilla_image_of_the_published_format_is_read(string how, int pieces, int per, bool fresh, bool last)
    {
        if (!WithTools()) return;
        var disk = OnePartition();
        var image = Packed(how, Partclone(disk[MiB..(3 * MiB)], new(per, fresh, last)));
        var name = "sdb1.ext4-ptcl-img" + (how.Length > 0 ? "." + how : "");
        var each = image.Length / pieces + 1;
        var folder = CloneOf(disk, pieces == 1 ? [(name, image)] : image.Chunk(each).Select((b, i) => ($"{name}.a{(char)('a' + i)}", b)).ToArray());
        var (d, why) = EffigiImages.Source(folder + "\\");
        Assert.True(d is not null, why);
        Assert.Equal(("clonezilla", folder, "MBR", 1, disk.LongLength), (d.ImageFormat, d.ImageFile, d.Style, d.Parts.Count, d.Size));
        Same(disk, Inside(folder));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_a_damaged_Clonezilla_image_makes_nothing_and_says_where()
    {
        if (!WithTools()) return;
        var disk = OnePartition();
        var part = disk[MiB..(3 * MiB)];
        var good = Partclone(part, new());
        byte[] Changed(int at) { var b = good.ToArray(); b[at] ^= 1; return b; }
        void Not(byte[] image, string why, string packed = "gz")
        {
            var folder = CloneOf(disk, ("sdb1.ext4-ptcl-img" + (packed.Length > 0 ? "." + packed : ""), packed.Length > 0 ? Packed(packed, image) : image));
            var said = Run(new EffigiJob(Storage(), From(folder, "to.img")));
            Assert.StartsWith("failed: The From image cannot be read: the image of sdb1 (sdb1.ext4-ptcl-img", said);
            Assert.Contains(why, said);
            Assert.False(File.Exists(Path.Combine(dir, "to.img")));
            NothingLeft();
            Directory.Delete(folder, true);
        }
        Not(Changed(60), "its header fails its checksum");
        Not(Changed(115), "its bitmap fails its checksum");
        Not(Changed(110 + 64 + 4 + 5), "strip 0 fails its checksum");
        Not(Changed(good.Length - 1), "fails its checksum");
        Not(good[..^1], "fails its checksum");
        Not(good[..(good.Length / 2)], "it ends early");
        Not(good[..(good.Length / 2)], "it ends early", "");
        Not(good[..(good.Length / 2)], "it ends early", "zst");
        Not(new byte[500], "it does not start as a partclone image");
        Not(Partclone(part, new(Head: h => h[33] = (byte)'1')), "it is of another format (0001)");
        Not(Partclone(part, new(Head: h => (h[34], h[35]) = (0xC0, 0xDE))), "big-endian");
        Not(Partclone(part, new(Head: h => h[96] = 0x30)), "checksums of a kind that Effigi does not read");
        Not(Partclone(part, new(Head: h => h[105] = 2)), "its bitmap is stored in a way");
        Not(Partclone(part, new(Head: h => Put64(h, 76, 3))), "do not say the same");
        Not(Partclone(part, new(Head: h => Put32(h, 84, 100))), "numbers that make no sense");
        Not(Partclone([.. part, .. new byte[Block]], new()), "larger than the partition");
        // The packed file's own checksum, after the last of the image's.
        var gz = Gzip(good);
        gz[^6] ^= 1;
        var at = CloneOf(disk, ("sdb1.ext4-ptcl-img.gz", gz));
        Assert.StartsWith("failed: The From image cannot be read: the image of sdb1", Run(new EffigiJob(Storage(), From(at, "to.img"))));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_a_folder_that_is_no_Clonezilla_image_of_a_disk_says_why()
    {
        if (!WithTools()) return;
        var disk = OnePartition();
        var good = Partclone(disk[MiB..(3 * MiB)], new());
        void Why(string starts, string? table, params (string, byte[])[] files)
        {
            var folder = CloneOf(disk, files);
            if (table is not null) File.WriteAllText(Path.Combine(folder, "sdb-pt.sf"), table);
            Assert.StartsWith(starts, EffigiImages.Source(folder).Why);
            Directory.Delete(folder, true);
        }
        var one = ("sdb1.ext4-ptcl-img", good);
        Why("This folder is not a Clonezilla image of a whole disk", null);
        Why("This Clonezilla image holds more than one disk", null, one, ("sdc-pt.sf", []));
        Why("The partition table in this Clonezilla image is of a kind", "label: sgi\n" + OneRow, one);
        Why("The partition table file of this Clonezilla image lists no partitions", TableOf(), one);
        Why("The sector size in the partition table is 520", "sector-size: 520\n" + TableOf(OneRow), one);
        Why("There is an image of vg-root, but", null, one, ("vg-root.ext4-ptcl-img.gz", good));
        Why("The image of sdb1 is in a .lz4 compression", null, ("sdb1.ext4-ptcl-img.lz4", good));
        Why("There is more than one image of sdb1", null, one, ("sdb1.ntfs-ptcl-img", good));
        Why("There is more than one image of sdb1", null, one, ("sdb1.ext4-ptcl-img.aa", good));
        Why("A part of the image of sdb1 is missing", null, ("sdb1.ext4-ptcl-img.gz.aa", good), ("sdb1.ext4-ptcl-img.gz.ac", good));
        Why("A part of the image of sdb1 is missing", null, ("sdb1.ext4-ptcl-img.gz.ab", good));
        Why("The folder holds an image of a kind Effigi does not read (sdb2.ntfs-img.gz.aa)", null, one, ("sdb2.ntfs-img.gz.aa", good));
        Why("sdb-mbr is 100 bytes", null, one, ("sdb-mbr", new byte[100]));
        Why("sdb-hidden-data-after-mbr is ", null, one, ("sdb-hidden-data-after-mbr", new byte[2 * MiB]));
        Why("This Clonezilla image has no sdb-gpt-1st", TableOf(OneRow).Replace("dos", "gpt"), one);
    }

    [Fact]
    public void With_the_programs_the_logical_partitions_of_a_Clonezilla_image_are_chained_again()
    {
        if (!WithTools()) return;
        var disk = OnePartition();
        var folder = CloneOf(disk, ("sdb5.ext4-ptcl-img", Partclone(disk[MiB..(2 * MiB)], new())), ("sdb6.ext4-ptcl-img", Partclone(disk[(2 * MiB)..(2 * MiB + 64 * 1024)], new())));
        // The first partition, swap, has no image.
        File.WriteAllText(Path.Combine(folder, "sdb-pt.sf"), TableOf("/dev/sdb1 : start= 34, size= 100, type=82", "/dev/sdb2 : start= 1024, size= 7168, type=5", "/dev/sdb5 : start= 2048, size= 2048, type=83", "/dev/sdb6 : start= 4608, size= 128, type=7"));
        File.Delete(Path.Combine(folder, "sdb-hidden-data-after-mbr"));
        var (image, why) = EffigiClonezilla.Read(folder);
        Assert.Equal(("", "sdb1"), (why, string.Join(' ', image!.Empty)));
        var b = Inside(folder);
        Same(disk.AsSpan(MiB, MiB), b.AsSpan(2048 * Ss, MiB));
        Same(disk.AsSpan(2 * MiB, 64 * 1024), b.AsSpan(4608 * Ss, 64 * 1024));
        static string Entry(byte[] b, int at) => string.Create(CultureInfo.InvariantCulture, $"{b[at + 4]:x} {BitConverter.ToUInt32(b, at + 8)} {BitConverter.ToUInt32(b, at + 12)}");
        Assert.Equal(("83 1024 2048", "5 3072 640", 0xAA55), (Entry(b, 1024 * Ss + 446), Entry(b, 1024 * Ss + 462), BitConverter.ToUInt16(b, 1024 * Ss + 510)));
        Assert.Equal(("7 512 128", "0 0 0"), (Entry(b, 4096 * Ss + 446), Entry(b, 4096 * Ss + 462)));
    }

    // ---- made

    [Fact]
    public void With_the_programs_a_disk_becomes_a_Clonezilla_image_and_comes_back_the_same()
    {
        if (!WithTools()) return;
        var s = Two();
        var plain = Path.Combine(dir, "plain.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s) with { New = null, NewImage = plain, Volumes = () => Volume(dir) })));
        var folder = EffigiImages.PathOn(Volume(dir)[0], EffigiDisk.All(s)[0], "clonezilla", new(2026, 12, 11));
        Assert.EndsWith("2026-12-11 Old Disk WD10 123456.clonezilla", folder);
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = folder, Level = "fast", Volumes = () => Volume(dir) });
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(["Partition table check", "Image file", "Damaged files", "Written as a Clonezilla image", "Checked the Clonezilla image", "Raw working copy"], job.Steps.Select(x => x.Step));
        Assert.All(job.Steps, x => Assert.True(x.Ok, x.Message));
        NothingLeft();
        Assert.Equal(["sda-gpt-1st", "sda-gpt-2nd", "sda-pt.parted", "sda-pt.sf", "sda1.dd-ptcl-img.zst", "sda2.dd-ptcl-img.zst", "sda3.ntfs-ptcl-img.zst", "sda4.dd-ptcl-img.zst"],
            Directory.GetFiles(folder, "sda*").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Assert.Contains($"/dev/sda3 : start={WinAt / Ss,12}, size={WinSize / Ss,12}, type={EffigiTable.Data}, uuid=", File.ReadAllText(Path.Combine(folder, "sda-pt.sf")));
        var found = Assert.Single(EffigiImages.Find(Volume(dir)));
        Assert.Equal((folder, "", "clonezilla", OldSize), (found.Path, found.Why, found.Format, found.DiskSize));
        Assert.Equal(("GPT", 4), (EffigiImages.Source(folder).Disk!.Style, EffigiImages.Source(folder).Disk!.Parts.Count));
        Same(File.ReadAllBytes(plain), Inside(folder));
        NothingLeft();
        // A folder with that name is never written into.
        s = Two();
        Assert.StartsWith("failed: ", Run(new EffigiJob(s, Ask(s) with { New = null, NewImage = folder, Volumes = () => Volume(dir) })));
        Assert.True(EffigiImages.About(folder).Ok);
    }

    [Theory]
    [InlineData("img")]
    [InlineData("vhd")]
    [InlineData("qcow2")]
    public void With_the_programs_an_image_becomes_a_Clonezilla_image_and_goes_onto_a_disk(string kind)
    {
        if (!WithTools()) return;
        var disk = MbrDisk();
        new Random(8).NextBytes(disk.AsSpan(Ss, 5000));
        var from = Write("from.img", disk);
        if (kind != "img") Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(from, "from." + kind))));
        var folder = Path.Combine(dir, "x.clonezilla");
        var job = new EffigiJob(Storage(), From(Path.Combine(dir, "from." + kind), "x.clonezilla"));
        Assert.StartsWith("done: Converted into clonezilla and compared", Run(job));
        Assert.True(File.Exists(Path.Combine(folder, "sda1.ntfs-ptcl-img.zst")));
        Assert.Contains("size=       24576, type=7, bootable", File.ReadAllText(Path.Combine(folder, "sda-pt.sf")));
        NothingLeft();
        var s = Two();
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s) with { Old = EffigiImages.Source(folder).Disk! })));
        // The copy's table gets a signature of its own.
        Same(disk.AsSpan(Ss, MiB - Ss), Image("new.img").AsSpan(Ss, MiB - Ss));
        Same(disk.AsSpan(MiB + 1000 * Cluster, 100 * Cluster), Image("new.img").AsSpan(MiB + 1000 * Cluster, 100 * Cluster));
        NothingLeft();
        // One bit of the packed NTFS.
        var file = Path.Combine(folder, "sda1.ntfs-ptcl-img.zst");
        var b = File.ReadAllBytes(file);
        b[b.Length / 2] ^= 1;
        File.WriteAllBytes(file, b);
        Assert.StartsWith("failed: The From image cannot be read: the image of sda1", Run(new EffigiJob(Storage(), From(folder, "back.img"))));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_a_Clonezilla_image_that_is_not_the_disk_is_never_called_done()
    {
        if (!WithTools()) return;
        var s = Two();
        var folder = Path.Combine(dir, "x.clonezilla");
        EffigiJob? job = null;
        // The raw copy changes between the writing and the checking.
        job = new(s, Ask(s) with { New = null, NewImage = folder, Volumes = () => Volume(dir) });
        using var watch = new System.Threading.Timer(_ =>
        {
            if (job.Phase != "Checking the Clonezilla image" || !File.Exists(folder + EffigiImages.Working)) return;
            try
            {
                using var f = new FileStream(folder + EffigiImages.Working, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                f.Position = RecAt;
                f.Write(new byte[(int)RecSize]);
            }
            catch (IOException) { }
        }, null, 0, 1);
        // The check may be over before the change: then there was nothing wrong yet.
        if (Run(job) is var said && said.StartsWith("done: ", StringComparison.Ordinal)) return;
        Assert.StartsWith("failed: The Clonezilla image is not right: the image of sda4 (sda4.dd-ptcl-img.zst): it differs from the disk it was made of. Do not use it. It was kept at", said);
        Assert.True(Directory.Exists(folder) && File.Exists(folder + EffigiImages.Working));
    }

    [Fact]
    public void What_cannot_become_a_Clonezilla_image_says_why()
    {
        var disk = Real(1, parts: [new(1, MiB, 100 * MiB, "extended") { MbrType = 5 }]);
        Assert.Contains("extended partition", EffigiClonezilla.Why(disk));
        Assert.Contains("no partition table", EffigiClonezilla.Why(Real(1, parts: [])));
        Assert.Equal("", EffigiClonezilla.Why(Real(1, parts: [new(1, MiB, 100 * MiB, "data") { MbrType = 7 }])));
        Assert.Contains(EffigiImages.TargetWhy(disk, Path.Combine(dir, "x.clonezilla"), Volume(dir)), w => w.Contains("extended partition", StringComparison.Ordinal));
    }
}
