using System.Buffers.Binary;
using System.Text;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>Every test works on pretend disks or on image files it makes itself. None opens a real disk.</summary>
public sealed class EngineTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("generalmajor-test").FullName;
    private readonly FakeStorage fake = new(Path.Combine(AppContext.BaseDirectory, "data", "disks.json"));

    public EngineTests()
    {
        Environment.SetEnvironmentVariable("GENERALMAJOR_LOGS", Path.Combine(AppContext.BaseDirectory, "test-logs"));
        Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    /// <summary>Counts what would have been changed, and changes nothing.</summary>
    private sealed class Recorder(Disk disk) : IStorage
    {
        public Disk Now = disk;
        public readonly List<string> Did = [];
        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => [Now];
        public string Signature() => "";
        public Disk? Again(int number) => Now.Number == number ? Now : null;
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long, long)? SupportedSize(int disk, int partition) => null;
        public void Rescan() { }
        public void SetOffline(int disk, bool offline) => Did.Add("offline");
        public void SetReadOnly(int disk, bool readOnly) => Did.Add("readonly");
        public void Initialise(int disk, bool gpt) => Did.Add("init");
        public void NewPartition(int disk, string label = "") => Did.Add("newpart");
        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => Did.Add("letter");
        public void Format(int disk, int partition, string fileSystem, string label) => Did.Add("format");
        public void Resize(int disk, int partition, long size) => Did.Add("resize");
        public void SetActive(int disk, int partition) => Did.Add("active");
        public void Delete(int disk, int partition) => Did.Add("delete");
    }

    private static Disk Sample => new()
    {
        Number = 7, Name = "Pretend", Size = 64L << 30, Style = "GPT", BusType = "USB", UniqueId = "U7", Serial = "ABC12345",
        Partitions = [new() { Number = 1, Letter = "Q", Offset = 1 << 20, Size = 32L << 30, FileSystem = "NTFS", Type = "Basic" }],
    };

    // ---- sizes, refusals

    [Theory]
    [InlineData(1024209543168, "953.9 GB")]
    [InlineData(4000787030016, "3.6 TB")]
    [InlineData(104857600, "100 MB")]
    [InlineData(2048, "2 KB")]
    public void Sizes(long bytes, string said) => Assert.Equal(said, Words.Size(bytes));

    [Theory]
    [InlineData("0000000000", false)]
    [InlineData("To be filled by O.E.M.", false)]
    [InlineData("AB12", false)]
    [InlineData("S5PNNG0R123456", true)]
    public void Placeholder_serials_do_not_identify_a_disk(string serial, bool ok) => Assert.Equal(ok, Words.SerialOk(serial));

    [Fact]
    public void A_refusal_is_one_sentence_outside_the_card()
    {
        Assert.Equal("Disk 1 cannot be wiped. It is the IanitorPE stick.", Words.Refusal(1, "wipe", Words.Why("stick")));
        Assert.Equal("Disk 2 cannot be changed now: Effigi is copying it.", Words.Refusal(2, "change", "In use: Effigi is copying this disk. Wait until it has finished."));
    }

    // ---- the fake disks refuse everything

    [Fact]
    public void Fake_disks_are_read_and_refuse_every_change()
    {
        var disks = fake.Read();
        Assert.Equal(5, disks.Count);
        Action[] all = [() => fake.Delete(1, 1), () => fake.Format(1, 1, "NTFS", ""), () => fake.Resize(1, 1, 5), () => fake.SetOffline(1, true), () => fake.SetReadOnly(1, true), () => fake.Initialise(3, true), () => fake.NewPartition(3), () => fake.SetActive(2, 1), () => fake.SetLetter(1, 1, "D", "E")];
        Assert.All(all, a => Assert.Equal("Test disks: nothing was changed.", Assert.Throws<StorageException>(a).Message));
    }

    [Fact]
    public void Segments_cover_free_space_between_and_after()
    {
        var d = Sample with { Partitions = [Sample.Partitions[0] with { Offset = 8L << 30, Size = 8L << 30 }] };
        var s = d.Segments();
        Assert.Equal(3, s.Count);
        Assert.Null(s[0].Part);
        Assert.Equal(1, s[1].Part!.Number);
        Assert.Equal(48L << 30, s[2].Size);
    }

    // ---- changes: the guards

    [Fact]
    public void A_change_goes_through_only_when_the_disk_is_still_the_same()
    {
        var r = new Recorder(Sample);
        var c = new Changes(r, (_, _) => (true, "saved."));
        Assert.True(c.Run(Sample, Sample.Partitions[0], "format", "ok", () => r.Format(7, 1, "NTFS", "")).Ok);
        Assert.Equal(["format"], r.Did);

        r.Did.Clear();
        Disk[] others =
        [
            Sample with { UniqueId = "other" }, Sample with { Size = 1 }, Sample with { Name = "other" }, Sample with { Serial = "OTHER99" }, Sample with { Number = 8 }, Sample with { Partitions = [] },
            Sample with { Partitions = [Sample.Partitions[0] with { Offset = 5 }] }, Sample with { Partitions = [Sample.Partitions[0] with { Size = 5 }] },
            Sample with { Partitions = [Sample.Partitions[0] with { Letter = "R" }] },
        ];
        foreach (var other in others)
        {
            r.Now = other;
            var (ok, text) = c.Run(Sample, Sample.Partitions[0], "delete", "ok", () => r.Delete(7, 1));
            Assert.False(ok);
            Assert.Contains("Nothing was done", text);
            Assert.False(c.RunTable(Sample, Sample.Partitions[0], "delete", "x", "ok", () => r.Delete(7, 1)).Ok);
        }
        Assert.Empty(r.Did);
    }

    [Fact]
    public void No_saved_table_no_change()
    {
        var r = new Recorder(Sample);
        var (ok, text) = new Changes(r, (_, _) => (false, "")).RunTable(Sample, Sample.Partitions[0], "delete", "Delete partition 1", "ok", () => r.Delete(7, 1));
        Assert.False(ok);
        Assert.Equal("Cancelled: nothing was changed.", text);
        Assert.Empty(r.Did);
    }

    [Fact]
    public void The_table_is_saved_before_the_change()
    {
        var r = new Recorder(Sample);
        var (ok, text) = new Changes(r, (_, _) => { r.Did.Add("save"); return (true, "Saved."); }).RunTable(Sample, null, "delete", "x", "Done.", () => r.Delete(7, 1));
        Assert.True(ok);
        Assert.Equal(["save", "delete"], r.Did);
        Assert.Equal("Saved. Done.", text);
    }

    [Fact]
    public void A_disk_another_program_works_on_is_not_changed()
    {
        var r = new Recorder(Sample);
        using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            InUse.Set("effigi", Sample, "copying this disk", false, other.Id);
            var (ok, text) = new Changes(r, (_, _) => (true, "")).Run(Sample, null, "delete", "ok", () => r.Delete(7, 1));
            Assert.False(ok);
            Assert.StartsWith("Disk 7 cannot be changed now: Effigi is copying it", text);
            Assert.Empty(r.Did);
            Assert.Empty(InUse.Notes(Sample with { UniqueId = "another disk" }));
        }
        finally { other.Kill(); other.WaitForExit(); }
        Assert.Empty(InUse.Notes(Sample));
    }

    [Fact]
    public void A_failed_change_says_so_and_leaves_no_note()
    {
        var (ok, text) = new Changes(new Recorder(Sample), (_, _) => (true, "")).Run(Sample, null, "delete", "ok", () => throw new StorageException("no"));
        Assert.False(ok);
        Assert.Equal("Failed: no", text);
        Assert.Empty(InUse.Notes(Sample, own: true));
    }

    // ---- which disk may be opened in which tool

    [Fact]
    public void Wipe_is_refused_on_the_system_disk_and_on_real_disks_outside_the_stick()
    {
        var disks = fake.Read();
        var stick = Stick.Find(fake, disks);
        Assert.Equal("This is the disk the running Windows started from.", Hub.Why(disks[0], "footgun", stick, true));
        Assert.StartsWith("Outside IanitorPE", Hub.Why(disks[1], "footgun", stick, false));
        Assert.Equal("", Hub.Why(disks[3], "footgun", stick, false));
        Assert.Equal("There is no card or disk in this drive.", Hub.Why(disks[4], "fakecheck", stick, true));
    }

    [Fact]
    public void A_disk_handed_over_must_still_be_the_same_disk()
    {
        var disks = fake.Read();
        Assert.Equal("chosen", HandOff.Resolve(disks, 1, disks[1].KeyArg, "effigi", "wipe", _ => "").State);
        Assert.Equal("changed", HandOff.Resolve(disks, 1, disks[2].KeyArg, "effigi", "wipe", _ => "").State);
        Assert.Equal("missing", HandOff.Resolve(disks, 99, "", "", "wipe", _ => "").State);
        Assert.Equal("refused", HandOff.Resolve(disks, 0, "", "", "wipe", _ => Words.Why("system")).State);
    }

    [Fact]
    public void A_disk_is_followed_to_its_new_number()
    {
        var before = fake.Read();
        var after = before.Where(d => d.Number != 2).Select(d => d.Number == 1 ? d with { Number = 2 } : d).ToList();
        Assert.Equal(2, Difference.Follow(before, after, 1));
        Assert.Equal(-1, Difference.Follow(before, after, 2));
        var lines = Difference.Lines(before, after);
        Assert.Contains("was disk 1", lines[0]);
        Assert.EndsWith("was removed", lines[1]);
    }

    // ---- the probe

    private static byte[] With(int size, params (int At, byte[] Bytes)[] put)
    {
        var b = new byte[size];
        foreach (var (at, x) in put) x.CopyTo(b, at);
        return b;
    }

    private static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    public static TheoryData<string, byte[]> Images => new()
    {
        { "NTFS", With(1 << 20, (3, A("NTFS    "))) },
        { "BitLocker", With(1 << 20, (3, A("-FVE-FS-"))) },
        { "exFAT", With(1 << 20, (3, A("EXFAT   "))) },
        { "ext4", With(1 << 20, (1024 + 56, [0x53, 0xEF]), (1024 + 92, [4]), (1024 + 96, [0x40])) },
        { "ext3", With(1 << 20, (1024 + 56, [0x53, 0xEF]), (1024 + 92, [4])) },
        { "ext2", With(1 << 20, (1024 + 56, [0x53, 0xEF])) },
        { "XFS", With(1 << 20, (0, A("XFSB"))) },
        { "Btrfs", With(1 << 20, (65536 + 64, A("_BHRfS_M"))) },
        { "LUKS2", With(1 << 20, (0, [0x4C, 0x55, 0x4B, 0x53, 0xBA, 0xBE, 0, 2])) },
        { "LVM2", With(1 << 20, (512, A("LABELONE")), (512 + 24, A("LVM2 001"))) },
        { "Linux swap", With(1 << 20, (4086, A("SWAPSPACE2"))) },
        { "APFS", With(1 << 20, (32, A("NXSB"))) },
        { "ISO 9660", With(1 << 20, (32769, A("CD001"))) },
        { "GELI", With(1 << 20, ((1 << 20) - 512, A("GEOM::ELI"))) },
    };

    [Theory]
    [MemberData(nameof(Images))]
    public void The_probe_names_what_is_there(string name, byte[] image)
    {
        var f = Path.Combine(dir, "probe.img");
        File.WriteAllBytes(f, image);
        using var s = ByteSource.Open(f)!;
        Assert.Equal(name, Probe.Signature(s, 0, s.Size)?.Name);
    }

    [Fact]
    public void An_empty_or_unreadable_source_names_nothing()
    {
        var f = Path.Combine(dir, "empty.img");
        File.WriteAllBytes(f, new byte[1 << 20]);
        using var s = ByteSource.Open(f)!;
        Assert.Null(Probe.Signature(s, 0, s.Size));
        Assert.Null(Probe.Signature(null, 0, 1 << 30));
        Assert.Null(ByteSource.Open(Path.Combine(dir, "not there")));
        Assert.Equal("fs", Probe.Resolve(null, 0, 0, "{0FC63DAF-8483-4772-8E79-3D69D8477DE4}", null)!.Role);
    }

    // ---- saved partition tables

    private static byte[] Gpt(int size)
    {
        var b = new byte[size];
        (b[510], b[511], b[450]) = (0x55, 0xAA, 0xEE);
        var entries = new byte[128 * 128];
        new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7").ToByteArray().CopyTo(entries, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(entries.AsSpan(32), 2048);
        BinaryPrimitives.WriteUInt64LittleEndian(entries.AsSpan(40), 4095);
        var last = size / 512 - 1;
        void Header(int lba, int other, int at)
        {
            entries.CopyTo(b, at * 512);
            var h = b.AsSpan(lba * 512, 92);
            "EFI PART"u8.CopyTo(h);
            BinaryPrimitives.WriteUInt32LittleEndian(h[8..], 0x10000);
            BinaryPrimitives.WriteUInt32LittleEndian(h[12..], 92);
            BinaryPrimitives.WriteUInt64LittleEndian(h[24..], (ulong)lba);
            BinaryPrimitives.WriteUInt64LittleEndian(h[32..], (ulong)other);
            BinaryPrimitives.WriteUInt64LittleEndian(h[72..], (ulong)at);
            BinaryPrimitives.WriteUInt32LittleEndian(h[80..], 128);
            BinaryPrimitives.WriteUInt32LittleEndian(h[84..], 128);
            BinaryPrimitives.WriteUInt32LittleEndian(h[88..], PartBackup.Crc(entries));
            BinaryPrimitives.WriteUInt32LittleEndian(h[16..], PartBackup.Crc(h));
        }
        Header(1, last, 2);
        Header(last, 1, last - 32);
        return b;
    }

    private string Image(byte[] bytes)
    {
        var f = Path.Combine(dir, "disk.img");
        File.WriteAllBytes(f, bytes);
        return f;
    }

    [Fact]
    public void A_table_backup_never_goes_onto_the_disk_that_is_changed()
    {
        var d = new Disk { Number = 2, Partitions = [new() { Number = 1, Letter = "E" }, new() { Number = 2, Letter = "F" }] };
        Assert.Equal(@"G:\b", PartBackup.FolderFor(d, [@"E:\ianitorpe\partbackups", @"f:\b", @"G:\b"]));
        Assert.Equal("", PartBackup.FolderFor(d, [@"E:\backups"]));
    }

    [Fact]
    public void A_saved_GPT_comes_back_byte_for_byte()
    {
        var bytes = Gpt(4 << 20);
        var f = Image(bytes);
        var t = PartBackup.Target.Image(f);
        var saved = PartBackup.Save(t, Path.Combine(dir, "b"), "Disks: Delete partition 1");
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal("GPT", saved.Style);
        Assert.True(PartBackup.Verify(saved.Folder).Ok);

        var hurt = bytes.ToArray();
        hurt.AsSpan(0, 20000).Clear();
        hurt.AsSpan(hurt.Length - 20000).Clear();
        hurt[2 << 20] = 77;
        File.WriteAllBytes(f, hurt);
        var r = PartBackup.Restore(saved.Folder, t);
        Assert.True(r.Ok, r.Message);
        bytes[2 << 20] = 77;
        Assert.Equal(bytes, File.ReadAllBytes(f));
        Assert.Contains("before \"Delete partition 1\"  GPT", PartBackup.List(Path.Combine(dir, "b"))[0].Text);
    }

    [Fact]
    public void A_damaged_first_table_is_rebuilt_from_the_last()
    {
        var bytes = Gpt(4 << 20);
        var hurt = bytes.ToArray();
        hurt[600] ^= 1;
        hurt[1100] ^= 1;
        hurt[512 + 20] ^= 1;
        var f = Image(hurt);
        var t = PartBackup.Target.Image(f);
        var saved = PartBackup.Save(t, Path.Combine(dir, "b"));
        Assert.Equal("GPT", saved.Style);
        Assert.True(PartBackup.Restore(saved.Folder, t).Ok);
        Assert.Equal("GPT", PartBackup.Save(t, Path.Combine(dir, "c")).Style);
        Assert.DoesNotContain("rebuilt", File.ReadAllText(Path.Combine(dir, "c", Path.GetFileName(Directory.GetDirectories(Path.Combine(dir, "c"))[0]), "info.json")));
    }

    [Fact]
    public void An_MBR_with_logical_partitions_comes_back()
    {
        var b = new byte[4 << 20];
        (b[510], b[511]) = (0x55, 0xAA);
        b[450] = 0x0F;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(454), 4000);
        (b[4000 * 512 + 510], b[4000 * 512 + 511], b[4000 * 512 + 450]) = (0x55, 0xAA, 7);
        var f = Image(b);
        var t = PartBackup.Target.Image(f);
        var saved = PartBackup.Save(t, Path.Combine(dir, "b"));
        Assert.Equal("MBR", saved.Style);
        var hurt = b.ToArray();
        hurt.AsSpan(4000 * 512, 512).Clear();
        hurt.AsSpan(0, 512).Clear();
        File.WriteAllBytes(f, hurt);
        Assert.True(PartBackup.Restore(saved.Folder, t).Ok);
        Assert.Equal(b, File.ReadAllBytes(f));
    }

    [Fact]
    public void An_old_GPT_is_not_taken_for_the_table_of_an_MBR_disk()
    {
        // The disk was GPT once; its MBR now has a partition that reaches over the old GPT at the end.
        var b = Gpt(4 << 20);
        b[450] = 7;
        var f = Image(b);
        var t = PartBackup.Target.Image(f);
        var saved = PartBackup.Save(t, Path.Combine(dir, "b"));
        Assert.Equal("MBR", saved.Style);
        var now = b.ToArray();
        now[446 + 8] = 99;
        now.AsSpan(now.Length - 20000).Fill(5);
        File.WriteAllBytes(f, now);
        Assert.True(PartBackup.Restore(saved.Folder, t).Ok);
        b.AsSpan(0, 512).CopyTo(now);
        Assert.Equal(now, File.ReadAllBytes(f));

        // A backup from before this was known.
        var info = Path.Combine(saved.Folder, "info.json");
        File.WriteAllText(info, File.ReadAllText(info).Replace("\"Style\": \"MBR\"", "\"Style\": \"GPT\""));
        Assert.Contains("Nothing written", PartBackup.Restore(saved.Folder, t).Message);
    }

    [Fact]
    public void The_registry_file_of_another_Windows_is_copied_with_its_logs()
    {
        var config = Directory.CreateDirectory(Path.Combine(dir, "config")).FullName;
        var to = Directory.CreateDirectory(Path.Combine(dir, "to")).FullName;
        Assert.False(OfflineHive.CopyTo(to, config));
        File.WriteAllText(Path.Combine(config, "SYSTEM"), "hive");
        File.WriteAllText(Path.Combine(config, "SYSTEM.LOG1"), "log");
        Assert.True(OfflineHive.CopyTo(to, config));
        Assert.Equal(["SYSTEM", "SYSTEM.LOG1"], Directory.GetFiles(to).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_restore_that_does_not_fit_writes_nothing()
    {
        var f = Image(Gpt(4 << 20));
        var t = PartBackup.Target.Image(f);
        var saved = PartBackup.Save(t, Path.Combine(dir, "b"));

        // Another size of disk.
        File.WriteAllBytes(f, new byte[8 << 20]);
        Assert.Contains("Nothing written", PartBackup.Restore(saved.Folder, PartBackup.Target.Image(f)).Message);
        Assert.All(File.ReadAllBytes(f), x => Assert.Equal(0, x));

        // A real disk is never written with an image's backup.
        var disk = new PartBackup.Target(f, Sample with { Size = 4 << 20 }, 4 << 20, 512);
        Assert.False(PartBackup.Restore(saved.Folder, disk, new Recorder(Sample)).Ok);

        // A changed file, and an info.json that sends an area elsewhere.
        File.WriteAllBytes(f, new byte[4 << 20]);
        var info = Path.Combine(saved.Folder, "info.json");
        var text = File.ReadAllText(info);
        File.WriteAllText(info, text.Replace("\"DiskOffset\": 0", "\"DiskOffset\": 1048576"));
        Assert.False(PartBackup.Restore(saved.Folder, t).Ok);
        File.WriteAllText(info, text);
        File.AppendAllText(Path.Combine(saved.Folder, "head.bin"), "x");
        Assert.Contains("damaged", PartBackup.Restore(saved.Folder, t).Message);
        Assert.All(File.ReadAllBytes(f), x => Assert.Equal(0, x));
    }

    [Theory]
    [InlineData("model")]
    [InlineData("serial")]
    [InlineData("boot")]
    [InlineData("readonly")]
    [InlineData("noserial")]
    [InlineData("offline fails")]
    public void A_restore_to_another_disk_is_refused(string what)
    {
        // The "disk" is an image file: the test never opens a device.
        var bytes = Gpt(4 << 20);
        var f = Image(bytes);
        var d = Sample with { Size = 4 << 20 };
        if (what == "noserial") d = d with { Serial = "" };
        var saved = PartBackup.Save(new(f, d, 4 << 20, 512), Path.Combine(dir, "b"));
        Assert.True(saved.Ok, saved.Message);
        var now = what switch { "model" => d with { Name = "Other" }, "serial" => d with { Serial = "OTHER99" }, "boot" => d with { IsBoot = true }, "readonly" => d with { IsReadOnly = true }, _ => d };
        var zero = new byte[4 << 20];
        File.WriteAllBytes(f, zero);
        IStorage storage = what == "offline fails" ? fake : new Recorder(now);
        // PartBackup would save the present table first; the fake storage then refuses to take the disk offline.
        var r = PartBackup.Restore(saved.Folder, new("\\\\?\\" + f, now, 4 << 20, 512), storage);
        Assert.False(r.Ok);
        Assert.Contains("Nothing written", r.Message);
        Assert.Equal(zero, File.ReadAllBytes(f));
    }

    // ---- chkdsk's words

    [Theory]
    [InlineData(false, "Windows has scanned the file system and found no problems.", 0, "good")]
    [InlineData(false, "Windows has found problems with the file system.\nRun CHKDSK with the /F", 3, "bad")]
    [InlineData(true, "Windows has made corrections to the file system.", 1, "good")]
    [InlineData(true, "Cannot lock current drive.", 3, "bad")]
    [InlineData(false, "", 0, "good")]
    [InlineData(false, "", 5, "info")]
    public void Chkdsk_verdicts(bool repair, string said, int code, string kind) => Assert.Equal(kind, Chkdsk.Verdict("Q", repair, false, said, code).Kind);

    [Fact]
    public void Chkdsk_progress() => Assert.Equal((37, "Checking the folders (stage 2 of 3)"), Chkdsk.State("Stage 1: Examining\nProgress: 5; Total: 12%\nStage 2: x\nTotal:  37%; ETA"));

    // ---- reports

    [Fact]
    public void Reports_name_every_disk()
    {
        var disks = fake.Read();
        var text = Report.Disks(disks);
        Assert.All(disks, d => Assert.Contains($"Disk {d.Number}  {d.Name}", text));
        Assert.Contains("Life used:   72 %", Report.Health(fake.Health()));
    }

    [Fact]
    public void ANoteGoesAwayAlsoWhileAnotherReadsIt()
    {
        var d = new Disk { Number = 93, Name = "Pretend", UniqueId = "NOTE-93" };
        InUse.Set("effigi", d, "copying", true);
        var file = Path.Combine(InUse.Dir, "disk93-effigi.json");
        var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        new Thread(() => { Thread.Sleep(60); reader.Dispose(); }).Start(); // Not on the thread pool: the other tests can keep it full.
        InUse.Clear("effigi", 93);
        Assert.False(File.Exists(file));
    }
}
