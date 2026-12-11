using System.Security.Cryptography;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

// E01 files. Those named With_the_programs need libewf's programs: see EffigiKindsTests.cs.
public sealed partial class EffigiTests
{
    /// <summary>A raw image packed by libewf's own program, in parts of one MiB: no size Effigi offers is so small.</summary>
    private string Split(byte[] disk, string name = "split")
    {
        var raw = Write("split.raw", disk);
        Bundled(Path.Combine(EffigiTools.Folder, "ewf", "ewfacquire.exe"), "-u", "-f", "encase6", "-S", "1048576", "-C", "", "-E", "", "-e", "", "-D", "", "-N", "", "-t", EffigiEwf.Name(Path.Combine(dir, name)), EffigiEwf.Name(raw));
        return Path.Combine(dir, name + ".E01");
    }

    private static byte[] Noise(int size)
    {
        var b = new byte[size];
        new Random(9).NextBytes(b);
        return b;
    }

    // ---- made

    [Theory]
    [InlineData("e01", "E01", 4)]
    [InlineData("ex01", "Ex01", 4)]
    public void With_the_programs_a_disk_becomes_an_E01(string format, string word, int parts)
    {
        if (!WithTools()) return;
        var s = Two();
        var plain = Path.Combine(dir, "plain.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s) with { New = null, NewImage = plain, Volumes = () => Volume(dir) })));
        var file = EffigiImages.PathOn(Volume(dir)[0], EffigiDisk.All(s)[0], format, new(2026, 12, 11));
        Assert.EndsWith("2026-12-11 Old Disk WD10 123456." + word, file);
        var ask = Ask(s) with
        {
            New = null, NewImage = file, Volumes = () => Volume(dir), Notes = "one\r\ntwo \"x\"",
            Ewf = new() { Case = "2026-1", Evidence = "O'Brien {a,b} [1] * ?", Examiner = @"C:\me\", Description = "-x" },
        };
        var job = new EffigiJob(s, ask);
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(["Partition table check", "Image file", "Damaged files", "Packed into " + word, "Checked the " + word, "Raw working copy"], job.Steps.Select(x => x.Step));
        NothingLeft();
        var i = EffigiImages.About(file);
        Assert.Equal((true, format, OldSize), (i.Ok, i.Format, i.DiskSize));
        Assert.Equal(file, Assert.Single(EffigiImages.Find(Volume(dir))).Path);
        Assert.Equal(("GPT", parts), (EffigiImages.Source(file).Disk!.Style, EffigiImages.Source(file).Disk!.Parts.Count));
        var bytes = File.ReadAllBytes(plain);
        var inside = EffigiEwf.Read(file).Inside!;
        Assert.Equal(("2026-1", "O'Brien {a,b} [1] * ?", "C:/me", "-x", "one / two 'x'"), (inside.Case, inside.Evidence, inside.Examiner, inside.Description, inside.Notes));
        Assert.Equal(System.Convert.ToHexString(MD5.HashData(bytes)), inside.Md5);
        var report = File.ReadAllText(job.EwfReportFile);
        foreach (var x in new[] { "Case number:    2026-1", "SHA-256 of the disk inside:  " + System.Convert.ToHexString(SHA256.HashData(bytes)), "MD5, stored inside the E01:  " + inside.Md5, "Disk inside:    33554432 bytes", "Tool:           ewfacquire 20260924, sha256 " }) Assert.Contains(x, report);
        Assert.Equal("", job.ReportFile);
        Same(bytes, Inside(file));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_an_every_byte_copy_into_an_E01_keeps_the_disks_own_hash()
    {
        if (!WithTools()) return;
        var s = Two();
        var job = new EffigiJob(s, Ask(s) with { New = null, NewImage = Path.Combine(dir, "all.E01"), EveryByte = true, Volumes = () => Volume(dir) });
        Assert.StartsWith("done: ", Run(job));
        var hash = System.Convert.ToHexString(SHA256.HashData(Image("old.img")));
        Assert.Contains(hash, job.Steps.First(x => x.Step == "Hashes of the copy").Message);
        Assert.Contains(hash, job.Steps.First(x => x.Step == "Checked the E01").Message);
        Assert.Contains("and the hash of the copy", File.ReadAllText(job.EwfReportFile));
        Assert.True(File.Exists(job.ReportFile));
        Same(Image("old.img"), Inside(Path.Combine(dir, "all.E01")));
    }

    [Theory]
    [InlineData("img", "none")]
    [InlineData("vhd", "fast")]
    [InlineData("qcow2", "best")]
    [InlineData("img.zst", "fast")]
    [InlineData("E01", "best")]
    public void With_the_programs_an_image_becomes_an_E01_and_that_another(string first, string compression)
    {
        if (!WithTools()) return;
        var disk = SmallDisk();
        // Marks that such a program would take as orders, were they not in quotes.
        const string Odd = "Fjern [1] {a,b} o'x, \u00e6\u00f8\u00e5";
        var from = Write("from.img", disk);
        var one = first == "img" ? from : Path.Combine(dir, "one." + first);
        if (first != "img") Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(from, one))));
        var ask = From(one, Odd + ".E01");
        var job = new EffigiJob(Storage(), ask with { Ewf = ask.Ewf with { Compression = compression, Part = "One file" } });
        Assert.StartsWith("done: Converted into E01 and compared", Run(job));
        var made = Path.Combine(dir, Odd + ".E01");
        Assert.Equal([made], EffigiEwf.Parts(made));
        Assert.Equal(disk.Length, EffigiImages.About(made).DiskSize);
        Assert.Equal(compression == "none", new FileInfo(made).Length > disk.Length);
        Same(disk, Inside(made));
        foreach (var next in new[] { "b.vhdx", "c.Ex01", "d.img.zst" })
        {
            Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(made, next))));
            Same(disk, Inside(Path.Combine(dir, next)));
        }
        Same(disk, File.ReadAllBytes(from));
        NothingLeft();
    }

    [Theory]
    [InlineData("Packing into E01")]
    [InlineData("Checking the E01")]
    public void With_the_programs_a_stop_deletes_the_half_E01(string phase)
    {
        if (!WithTools()) return;
        var disk = Noise(64 * MiB);
        var ask = From(Write("from.img", disk), "to.E01");
        using var stop = new CancellationTokenSource();
        var job = new EffigiJob(Storage(), ask);
        using var watch = new System.Threading.Timer(_ => { if (job.Phase == phase) stop.Cancel(); }, null, 0, 1);
        if (Run(job, stop.Token) is var said && said.StartsWith("done: ", StringComparison.Ordinal)) return;
        Assert.StartsWith("stopped: Stopped. The E01 was not finished, so it was deleted.", said);
        Assert.Empty(Directory.GetFiles(dir, "to.*"));
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), ask)));
    }

    [Fact]
    public void With_the_programs_an_E01_never_writes_over_the_parts_of_another()
    {
        if (!WithTools()) return;
        var from = Write("from.img", SmallDisk());
        Write("to.E02", [1, 2, 3]);
        Assert.StartsWith("failed: Parts of an E01 with this name are already there.", Run(new EffigiJob(Storage(), From(from, "to.E01"))));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(dir, "to.E02")));
        Assert.False(File.Exists(Path.Combine(dir, "to.E01")));
        // Not a name that an Ex01 would take.
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), From(from, "to.Ex01"))));
    }

    // ---- read

    [Fact]
    public void With_the_programs_an_E01_in_parts_is_read_and_one_without_all_of_them_is_not()
    {
        if (!WithTools()) return;
        var disk = Noise(5 * MiB);
        var file = Split(disk);
        var parts = EffigiEwf.Parts(file);
        Assert.True(parts.Count is > 4 and < 9, $"{parts.Count}");
        Assert.Equal(parts.Sum(p => new FileInfo(p).Length), EffigiImages.About(file).FileSize);
        Same(disk, Inside(file));
        var ask = From(file, "to.img");
        foreach (var gone in new[] { parts[1], parts[^1] })
        {
            File.Move(gone, gone + ".away");
            Assert.Contains("a part of this E01 is missing", Run(new EffigiJob(Storage(), ask)));
            File.Move(gone + ".away", gone);
        }
        // One bit wrong in the second file. The program itself would call that a success.
        var b = File.ReadAllBytes(parts[1]);
        b[500_000] ^= 4;
        File.WriteAllBytes(parts[1], b);
        Assert.Contains("the E01 is damaged: some of its blocks fail their own checksum", Run(new EffigiJob(Storage(), ask)));
        Assert.False(File.Exists(Path.Combine(dir, "to.img")));
        NothingLeft();
    }

    [Fact]
    public void With_the_programs_an_E01_that_cannot_be_used_says_why()
    {
        if (!WithTools()) return;
        string Why(string file) => EffigiImages.Source(Path.Combine(dir, file)).Why;
        Write("wrong.E01", SmallDisk());
        Write("half.E01", [0x45, 0x56, 0x46, 0x09, 0x0D, 0x0A, 0xFF, 0, .. new byte[300]]);
        File.Copy(Split(SmallDisk()), Path.Combine(dir, "other.bin"));
        Assert.Equal("This file ends in .E01 but does not start as an E01 (Expert Witness) file. Effigi cannot use it.", Why("wrong.E01"));
        Assert.StartsWith("This E01 cannot be read: ", Why("half.E01"));
        Assert.Equal("This E01 cannot be read: its name must end in .E01 or .Ex01.", Why("other.bin"));
    }

    // ---- without the programs

    [Fact]
    public void The_words_stored_in_an_E01_are_one_plain_line()
    {
        Assert.Equal("a / b 'c' d/e", EffigiEwf.Line(" a\r\n\r\nb \"c\" d\\e\\ \r\n"));
        Assert.Equal("", EffigiEwf.Line("\\"));
        Assert.Equal(200, EffigiEwf.Line(new('x', 300)).Length);
        Assert.Equal("/cygdrive/d/a b/x.E01", EffigiEwf.Name(@"D:\a b\x.E01"));
        Assert.Throws<EffigiException>(() => EffigiEwf.Name(@"\\server\share\x.E01"));
        Assert.Throws<EffigiException>(() => EffigiEwf.Name(@"\\.\PhysicalDrive9"));
    }

    [Fact]
    public void The_parts_of_an_E01_are_those_in_a_row()
    {
        foreach (var end in Enumerable.Range(1, 99).Select(i => $"E{i:00}").Concat(["EAA", "EAB", "EAD", "EXE"])) Write("x." + end, [0]);
        var p = EffigiEwf.Parts(Path.Combine(dir, "x.E01"));
        Assert.Equal((101, "x.E01", "x.EAB"), (p.Count, Path.GetFileName(p[0]), Path.GetFileName(p[^1])));
        Write("y.Ex01", [0]);
        Write("y.Ex02", [0]);
        Assert.Equal(2, EffigiEwf.Parts(Path.Combine(dir, "y.Ex01")).Count);
        Assert.Empty(EffigiEwf.Parts(Path.Combine(dir, "z.E01")));
        Assert.Equal((true, true, false, false), (EffigiEwf.Taken(Path.Combine(dir, "x.E01")), EffigiEwf.Taken(Path.Combine(dir, "y.Ex01")), EffigiEwf.Taken(Path.Combine(dir, "y.E01")), EffigiEwf.Taken(Path.Combine(dir, "z.E01"))));
    }

    [Fact]
    public void Where_an_E01_fits_depends_on_how_it_is_made()
    {
        var old = Real(1, 100L << 30);
        EffigiVolume fat = Volume(dir)[0] with { FileSystem = "FAT32", Free = 1L << 50 };
        IReadOnlyList<string> Why(EffigiDisk d, long part) => EffigiImages.TargetWhy(d, Path.Combine(dir, "x.E01"), [fat], part: part);
        // The raw working copy of a disk is one big file, whatever the parts are.
        Assert.Contains("FAT32: a file there can be at most 4 GB.", Why(old, 1L << 31));
        var image = EffigiImages.Source(Write("from.img", SmallDisk())).Disk!;
        Assert.DoesNotContain(Why(image, 1L << 31), x => x.StartsWith("FAT32", StringComparison.Ordinal));
        Assert.Contains("FAT32: a file there can be at most 4 GB. Pick parts of 2 GiB or smaller.", Why(image, 1L << 32));
        Assert.Contains("FAT32: a file there can be at most 4 GB. Pick parts of 2 GiB or smaller.", Why(image, EffigiEwf.OneFile));
        Assert.Equal([681574400, 1L << 31, 1L << 32, 1L << 50], EffigiEvidence.Sizes.Select(s => new EffigiEvidence { Part = s.Name }.PartBytes));
        Assert.Equal((100L << 30) + (100L << 30) / 100 * 101 + 40 * MiB, EffigiImages.Need(old, null, "e01", "exFAT", true).Bytes);
        Assert.Equal((100L << 30) + (100L << 30) / 100 * 101 + 40 * MiB, EffigiImages.Need(old, null, "e01", "exFAT", true, loose: true).Bytes);
    }
}
