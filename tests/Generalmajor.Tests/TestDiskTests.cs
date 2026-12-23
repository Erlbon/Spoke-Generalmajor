using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>
/// TestDisk-I, on image files the tests make themselves, with a small script in TestDisk's place that answers with a log written here. No disk is opened.
/// </summary>
public sealed class TestDiskTests : IDisposable
{
    private const int S = 512;
    private const long Sectors = 8192, Start = 2048, Length = 4096;

    private readonly string dir = Directory.CreateTempSubdirectory("generalmajor-testdisk").FullName;

    public TestDiskTests()
    {
        Environment.SetEnvironmentVariable("GENERALMAJOR_LOGS", Path.Combine(AppContext.BaseDirectory, "test-logs"));
        Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    // ---------------------------------------------------------------- what the tests work on

    private static byte[] BootSector(long sectors = Length - 1)
    {
        var b = new byte[S];
        "NTFS    "u8.CopyTo(b.AsSpan(3));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x0B), S);
        b[0x0D] = 8;
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x28), sectors);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x30), 4);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x38), 100);
        b[0x40] = 0xF6;
        (b[510], b[511]) = (0x55, 0xAA);
        return b;
    }

    private static void Put(string file, long at, byte[] bytes)
    {
        using var f = File.Open(file, FileMode.Open, FileAccess.Write);
        f.Position = at;
        f.Write(bytes);
    }

    private static byte[] Get(string file, long at, int count)
    {
        using var f = File.OpenRead(file);
        f.Position = at;
        var b = new byte[count];
        f.ReadExactly(b);
        return b;
    }

    /// <summary>A 4 MiB image with one NTFS partition, and a GPT if asked.</summary>
    private string Image(string name, bool gpt = true, Guid? diskGuid = null)
    {
        var file = Path.Combine(dir, name);
        using (var f = File.Create(file)) f.SetLength(Sectors * S);
        Put(file, Start * S, BootSector());
        Put(file, (Start + Length - 1) * S, BootSector());
        if (!gpt) return file;
        var mbr = new byte[S];
        (mbr[450], mbr[510], mbr[511]) = (0xEE, 0x55, 0xAA);
        Put(file, 0, mbr);
        var entries = new byte[32 * S];
        new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7").ToByteArray().CopyTo(entries, 0);
        Guid.NewGuid().ToByteArray().CopyTo(entries, 16);
        BinaryPrimitives.WriteInt64LittleEndian(entries.AsSpan(32), Start);
        BinaryPrimitives.WriteInt64LittleEndian(entries.AsSpan(40), Start + Length - 1);
        foreach (var (at, other, list) in new[] { (1L, Sectors - 1, 2L), (Sectors - 1, 1L, Sectors - 33) })
        {
            var h = new byte[S];
            "EFI PART"u8.CopyTo(h);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(8), 0x10000);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(12), 92);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(24), at);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(32), other);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(40), 34);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(48), Sectors - 34);
            (diskGuid ?? Guid.Empty).ToByteArray().CopyTo(h, 56);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(72), list);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(80), 128);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(84), 128);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(88), PartBackup.Crc(entries));
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), PartBackup.Crc(h.AsSpan(0, 92)));
            Put(file, at * S, h);
            Put(file, list * S, entries);
        }
        return file;
    }

    /// <summary>A pretend disk whose contents are that image.</summary>
    private FakeStorage Pretend(string image, int number = 71, string more = "")
    {
        var json = Path.Combine(dir, $"disks-{number}.json");
        File.WriteAllText(json, $$"""[{"Number":{{number}},"Name":"Pretend disk","Size":{{Sectors * S}},"Style":"GPT","BusType":"SATA","UniqueId":"TD-{{number}}","DiskImage":{{JsonSerializer.Serialize(Path.GetFileName(image))}}{{more}}}]""");
        return new(json);
    }

    private sealed class Answers : ITdAsk
    {
        public bool Yes = true;
        public string Copies = "";
        public readonly List<string> Asked = [];
        private bool Say(string q) { Asked.Add(q); return Yes; }
        public bool Go(string question) => Say(question);
        public bool WithoutBackup(string question) => Say(question);
        public bool Write(string want) => Say("write " + want);
        public bool Typed(string question, string want) => Say($"{question} [{want}]");
        public string BackupFolder() { Asked.Add("backup folder"); return ""; }
        public string CopyFolder() => Copies;
    }

    private readonly Answers ask = new();

    private string Calls => File.Exists(Path.Combine(dir, "calls.txt")) ? File.ReadAllText(Path.Combine(dir, "calls.txt")) : "";

    /// <summary>Stands in for TestDisk: notes how it was called, and answers with "write" when it may write, else with "read". A write puts "after.img" on the disk.</summary>
    private string TestDisk(string read, string write = "")
    {
        Answer(read, write);
        var cmd = Path.Combine(dir, "testdisk.cmd");
        File.WriteAllText(cmd, $"""
            @echo off
            echo %*>> "{dir}\calls.txt"
            echo TESTDISK-STATUS 1 state=done phase=quick sector=8192 total=8192 found=1 elapsed=1> "%TESTDISK_STATUS_FILE%"
            if defined TESTDISK_COPY_LIST copy /y "%TESTDISK_COPY_LIST%" "{dir}\copylist.txt" >nul
            echo %* | "%SystemRoot%\System32\find.exe" "noconfirm" >nul
            if errorlevel 1 goto read
            copy /y "{dir}\write.txt" testdisk.log >nul
            if exist "{dir}\after.img" copy /y "{dir}\after.img" %3 >nul
            exit /b 0
            :read
            copy /y "{dir}\read.txt" testdisk.log >nul
            """);
        return cmd;
    }

    private void Answer(string read, string? write = null)
    {
        File.WriteAllText(Path.Combine(dir, "read.txt"), read);
        if (write is not null) File.WriteAllText(Path.Combine(dir, "write.txt"), write);
    }

    private TdSession Session(IStorage storage, string exe, bool isPe = false, int disk = 71)
    {
        var s = new TdSession(storage, ask, exe, Path.Combine(dir, "work"), isPe);
        s.Look(disk);
        return s;
    }

    private static void Wait(TdSession s)
    {
        var clock = Stopwatch.StartNew();
        while (s.Busy && clock.Elapsed.TotalSeconds < 30) if (!s.Tick()) Thread.Sleep(20);
        Assert.False(s.Busy);
    }

    private const string Head = "Disk x.img - 4194 KB / 4 MiB - CHS 1 255 63, sector size=512\n";
    private const string End = "\nTestDisk exited normally.\n";
    private const string Line = " MS Data                     2048       6143       4096 [NEWVOL]\n     NTFS, blocksize=4096, 2 MB / 2 MiB\n";

    /// <summary>Nothing in the table, one find.</summary>
    private const string Lost = "Partition table type: EFI GPT\n" + Head + "Current partition structure:\n\nsearch_part()\n" + Head + "    " + Line + "\nask_structure_cli:\nstructure 1 P     MS Data                     2048       6143       4096 [NEWVOL]\n\ninterface_write()\n 1 P" + Line + "No write!" + End;

    /// <summary>The same partition, in the table.</summary>
    private const string Whole = "Partition table type: EFI GPT\n" + Head + "Current partition structure:\n 1 P" + Line + "\nsearch_part()\n" + Head + "    " + Line + "\ninterface_write()\n 1 P" + Line + End;

    private const string Written = "Partition table type: EFI GPT\n" + Head + "interface_write()\n 1 P" + Line + "write!\n" + End;

    // ---------------------------------------------------------------- the commands

    [Theory]
    [InlineData("quick", "gpt", "partition_gpt,analyze")]
    [InlineData("mendmbr", "", "advanced,2,boot,noconfirm,backupntfs")]
    [InlineData("bsdry", "gpt", "partition_gpt,advanced,2,boot,rebuildbs,list")]
    [InlineData("bsfix", "gpt", "partition_gpt,advanced,2,boot,rebuildbs,noconfirm,write")]
    [InlineData("mftdry", "mbr", "partition_i386,advanced,2,boot,repairmft")]
    [InlineData("copypart", "gpt", "partition_gpt,advanced,2,list,fullpathname,copychosen")]
    [InlineData("writedeep", "gpt", "partition_gpt,analyze,search,noconfirm,write")]
    public void Commands(string job, string table, string command) => Assert.Equal(command, TdRun.Command(job, table, 2));

    [Fact]
    public void A_find_that_is_left_out_is_set_to_deleted() => Assert.Equal("partition_gpt,analyze,status,2,D,status,3,D,noconfirm,write", TdRun.Command("write", "gpt", 1, [2, 3]));

    [Fact]
    public void An_untested_command_is_refused() => Assert.Throws<ArgumentException>(() => TdRun.Command("dump"));

    [Theory]
    [InlineData("quick", "deeper", "list", "listdeep", "partlist", "mftdry", "bsdry", "copyfirst", "copydeep", "copypart", "deleted", "deletedls", "copydel")]
    public void Only_the_writing_commands_may_write(params string[] reading)
    {
        Assert.All(reading, j => Assert.DoesNotContain("noconfirm", TdRun.Command(j)));
        Assert.All(reading, j => Assert.DoesNotContain("write", TdRun.Command(j)));
    }

    [Theory]
    [InlineData("deeper", 25, 2, 90, "Searching deeper")]
    [InlineData("rebuild-bs", 25, 2, 90, "Looking for the MFT")]
    public void Progress_from_the_status_line(string phase, int percent, int found, int eta, string what)
    {
        var p = TdRun.Read($"TESTDISK-STATUS 1 state=running phase={phase} sector=250 total=1000 found=2 elapsed=30\n", "");
        Assert.Equal((percent, found, eta, what), (p!.Percent, p.Found, p.Eta, p.What));
    }

    [Fact]
    public void Progress_from_the_screen_when_there_is_no_status_line()
    {
        var p = TdRun.Read("", "\x1b[HAnalyse cylinder    6/65: 09%\x1b[HAnalyse cylinder   12/65: 18%");
        Assert.Equal((18, 12L, 65L, -1, "Searching"), (p!.Percent, p.At, p.Of, p.Found, p.What));
        Assert.Null(TdRun.Read("", "nothing yet"));
    }

    [Theory]
    [InlineData(9, "9 s")]
    [InlineData(72, "1 min 12 s")]
    [InlineData(5000, "1 h 23 min")]
    public void Times_in_plain_words(int seconds, string said) => Assert.Equal(said, TdRun.Span(seconds));

    [Fact]
    public void The_console_has_sixteen_colours()
    {
        Assert.Equal(16, TdConsole.Colours.Count);
        Assert.Equal((0x271C17, 0x3DA3E8), (TdConsole.Colours[0], TdConsole.Colours[6]));
    }

    // ---------------------------------------------------------------- the log

    [Fact]
    public void A_log_with_a_lost_partition()
    {
        var r = TdLog.Parse(Lost.Split('\n'));
        Assert.Equal(("EFI GPT", 512, true, false), (r.Table, r.Sector, r.Exited, r.Wrote));
        Assert.Empty(r.Current);
        Assert.Empty(r.Errors);
        var p = Assert.Single(r.Proposed);
        Assert.Equal((2048L, 4096L, "NEWVOL", "NTFS", "MS Data", 1), (p.Start, p.Size, p.Label, p.Fs, p.Type, p.No));
        Assert.Equal((1, 'P', 2048L, 4096L), Assert.Single(r.Structure));
        Assert.Equal("NTFS  2 MB  \"NEWVOL\"  from 1 MB", p.Text(512));
    }

    [Fact]
    public void A_find_by_its_backup_sector_and_one_past_the_end()
    {
        var r = TdLog.Parse(("search_part()\n     MS Data                     2048       6143       4096\n     NTFS found using backup sector, blocksize=4096, 2 MB / 2 MiB\n"
            + "     MS Data                     6143      10238       4096 [NEWVOL]\n     NTFS, blocksize=4096, 2 MB / 2 MiB\nThis partition ends after the disk limits.\n"
            + "The following partition can't be recovered:\n     MS Data                     6143      10238       4096 [NEWVOL]\ninterface_write()\n 1 P MS Data                     2048       6143       4096\n" + End).Split('\n'));
        Assert.Equal([true, false], r.Found.Select(f => f.BackupBoot));
        Assert.Equal([false, true], r.Found.Select(f => f.CannotRecover));
        Assert.Equal(("NTFS", true), (r.Proposed[0].Fs, r.Proposed[0].BackupBoot));
    }

    [Fact]
    public void An_MBR_line_is_turned_from_cylinders_into_sectors()
    {
        var p = TdLog.ParsePart(" 2 * FAT32 LBA                0  32 33   12 223 19     204800 [SYSTEM]", (255, 63))!;
        Assert.Equal((2, "*", "FAT32 LBA", 2048L, 204800L, "SYSTEM"), (p.No, p.Status, p.Type, p.Start, p.Size, p.Label));
    }

    [Theory]
    [InlineData(" 1 P MS Reserved                   34      32767      32734 [Microsoft reserved partition]", "MS Reserved", 34, 32734, "Microsoft reserved partition")]
    [InlineData(" 2 P MS Data                    32768    1048447    1015680 [Basic data partition] [NEWVOL]", "MS Data", 32768, 1015680, "NEWVOL")]
    public void A_GPT_line(string line, string type, long start, long size, string label)
    {
        var p = TdLog.ParsePart(line, (255, 63))!;
        Assert.Equal((type, start, size, label), (p.Type, p.Start, p.Size, p.Label));
    }

    [Fact]
    public void A_disk_line_is_never_a_partition() => Assert.Empty(TdLog.Parse(("search_part()\n" + Head + "Analyse cylinder     0/65 10 20\nGeometry from i386 MBR: head=255 sector=63 1\n" + End).Split('\n')).Found);

    [Fact]
    public void Files_and_deleted_files_are_told_apart()
    {
        var r = TdLog.Parse((Head + "Directory /\n       5 dr-xr-xr-x     0      0         0  3-Dec-2026 09:56 .\n      40 -rw-r--r--     0      0      1234  3-Dec-2026 09:56 kept.txt\n"
            + "X     41 -rw-r--r--     0      0      5678  3-Dec-2026 09:56 gone one.txt\nX     42 drwxr-xr-x     0      0         0  3-Dec-2026 09:56 gone dir\n      43 -rw-r--r--     0      0        10  3-Dec-2026 09:56 after.txt" + End).Split('\n'));
        Assert.Equal(["kept.txt", "after.txt"], r.Files.Select(f => f.Name));
        Assert.Equal([("gone one.txt", 41L, false), ("gone dir", 42L, true)], r.Deleted.Select(f => (f.Name, f.Inode, f.Folder)));
    }

    [Fact]
    public void A_command_that_was_not_understood_says_where()
    {
        var r = TdLog.Parse(["Syntax error in command line: blurb,write"]);
        Assert.Equal("TestDisk did not understand the command at \"blurb,write\". TestDisk did not finish normally.", string.Join(' ', r.Errors));
        Assert.Equal("TestDisk wrote no log.", TdLog.Read(Path.Combine(dir, "none.log")).Errors[0]);
    }

    [Fact]
    public void What_TestDisk_says_about_the_MFT()
    {
        var m = TdMft.Parse(["repair_MFT: MFT at byte 100, MFT mirror at byte 200, 4096 bytes each", "repair_MFT: would fix MFT mirror using MFT (add noconfirm to do it)", "TestDisk exited normally."]);
        Assert.Equal(("fix-mirror", 100L, 200L, 4096, true), (m.Kind, m.MftByte, m.MirrorByte, m.Size, m.CanFix));
        Assert.Contains("the MFT is trusted: it would be copied over the mirror (4096 bytes)", m.Text);
        Assert.Contains("the mirror is trusted: it would be copied over the MFT", TdMft.Parse(["repair_MFT: would fix MFT using MFT mirror"]).Text);
        foreach (var no in new[] { "MFT and MFT mirror match perfectly.", "Both MFT seems ok but they don't match, use chkdsk.", "MFT and MFT mirror are bad. Failed to repair them.", "Boot sector not valid, can't repair MFT.", "" })
            Assert.False(TdMft.Parse([no]).CanFix);
    }

    [Theory]
    [InlineData("fixed-mirror", false, true, "MFT mended and read back OK")]
    [InlineData("fixed-mirror", true, false, "the two copies still differ")]
    [InlineData("fixed-mirror", null, false, "the two copies still differ")]
    [InlineData("fixed-mft", false, false, "TestDisk made a different repair than the one shown")]
    [InlineData("failed", false, false, "The MFT was not mended")]
    [InlineData("unsure", true, false, "It is not sure whether the MFT was mended")]
    public void The_MFT_is_mended_only_as_it_was_shown(string ran, bool? differs, bool ok, string said)
    {
        var (good, text) = TdSession.MftMended(new("fix-mirror"), new(ran), differs, @"Z:\saved");
        Assert.Equal(ok, good);
        Assert.Contains(said, text);
        Assert.Contains(@"saved in Z:\saved", text);
    }

    private static readonly string[] rebuiltLog =
    [
        "rebuild_NTFS_BS", "New / Current boot sector", "filesystem size           1015679 1", "sectors_per_cluster       8 0", "mft_lcn                   42325 0", "mftmirr_lcn               2 0",
        "Directory /", "      37 dr-xr-xr-x     0      0         0  3-Dec-2026 09:56 System Volume Information", "TestDisk exited normally.",
    ];

    [Fact]
    public void A_rebuilt_boot_sector()
    {
        var b = TdBoot.Parse(rebuiltLog, 512);
        Assert.Equal((true, false), (b.CanWrite, b.Written));
        Assert.Equal("Rebuilt: NTFS, 496 MB, MFT at cluster 42325, files readable (Show files).", b.Text);
        Assert.Equal("System Volume Information", Assert.Single(b.Files).Name);
        Assert.True(TdBoot.Parse([.. rebuiltLog, "Write new boot!"], 512).Written);
    }

    [Theory]
    [InlineData("Failed to rebuild NTFS boot sector.\nTestDisk exited normally.", "found no MFT")]
    [InlineData("Search mft stopped:       1000/2000", "stopped before")]
    [InlineData("rebuild_NTFS_BS", "did not finish as expected")]
    [InlineData("rebuild_NTFS_BS\nTestDisk exited normally.", "found no MFT")]
    public void A_boot_sector_that_could_not_be_rebuilt(string log, string said)
    {
        var b = TdBoot.Parse(log.Split('\n'), 512);
        Assert.False(b.CanWrite);
        Assert.Contains(said, b.Text);
        Assert.Contains("Nothing was written.", b.Text);
    }

    [Fact]
    public void What_became_of_copied_files()
    {
        var c = TdCopied.Parse(["copy_chosen: /a: ok", "copy_chosen: /b: failed", "copy_chosen: /c: not found", "Copy chosen done! 3 ok, 1 failed, 1 not found", "TestDisk exited normally."]);
        Assert.Equal((true, 3, 1, 1, "/b,/c"), (c.Done, c.Ok, c.Failed, c.NotFound, string.Join(',', c.Bad)));
        var u = TdCopied.Parse(["NTFS undelete chosen done (2/3)"]);
        Assert.Equal((true, 2, 1), (u.Done, u.Ok, u.Failed));
    }

    // ---------------------------------------------------------------- which finds are written

    private static TdPart Part(long start, long size, string label = "") => new() { Start = start, Size = size, Label = label, Fs = "NTFS" };

    [Fact]
    public void An_overlapping_find_starts_unticked()
    {
        var r = new TdLog();
        var (a, b, c) = (Part(2048, 1000, "TDTEST"), Part(2500, 1000, "OLDDATA"), Part(9000, 500, "FREE"));
        r.Current.Add(a);
        r.Proposed.AddRange([a, b, c]);
        r.Structure.AddRange([(1, 'P', 2048, 1000), (2, 'P', 2500, 1000), (3, 'P', 9000, 500)]);
        var t = TdTable.Plan(r);
        Assert.Equal([(true, true, 1), (false, false, 2), (false, true, 3)], t.Select(x => (x.InTable, x.On, x.DropNo)));
        Assert.Equal("Left out: it overlaps \"TDTEST\", so both cannot be in the table. Tick it to write it instead.", t[1].Why);
        Assert.Equal("\"TDTEST\" and \"OLDDATA\"", TdTable.Overlap([a, b]));
        Assert.Equal("", TdTable.Overlap([a, c]));
    }

    [Fact]
    public void A_find_TestDisk_itself_would_leave_out_starts_unticked()
    {
        var r = new TdLog();
        r.Proposed.AddRange([Part(2048, 1000), Part(9000, 500)]);
        r.Structure.AddRange([(1, 'D', 2048, 1000), (2, 'P', 9000, 500)]);
        var t = TdTable.Plan(r);
        Assert.Equal([false, true], t.Select(x => x.On));
        Assert.Contains("TestDisk itself", t[0].Why);
    }

    // ---------------------------------------------------------------- what may be touched

    private static Disk Real => new() { Number = 7, Name = "Real", Size = 64L << 30, Style = "GPT", BusType = "SATA", UniqueId = "U7", Serial = "ABC12345", Partitions = [new() { Number = 1, Letter = "Q", Offset = 1 << 20, Size = 1L << 30 }] };

    /// <summary>Counts what would have been changed, and changes nothing.</summary>
    private sealed class Recorder(Disk? now) : IStorage
    {
        public readonly List<string> Did = [];
        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => now is null ? [] : [now];
        public string Signature() => "";
        public Disk? Again(int number) => now;
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long, long)? SupportedSize(int disk, int partition) => null;
        public void Rescan() => Did.Add("rescan");
        public void SetOffline(int disk, bool offline) => Did.Add("offline " + offline);
        public void SetReadOnly(int disk, bool readOnly) => Did.Add("x");
        public void Initialise(int disk, bool gpt) => Did.Add("x");
        public void NewPartition(int disk, string label = "") => Did.Add("x");
        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => Did.Add("x");
        public void Format(int disk, int partition, string fileSystem, string label) => Did.Add("x");
        public void Resize(int disk, int partition, long size) => Did.Add("x");
        public void SetActive(int disk, int partition) => Did.Add("x");
        public void Delete(int disk, int partition) => Did.Add("x");
    }

    [Fact]
    public void Outside_the_stick_no_disk_is_touched()
    {
        var r = new Recorder(Real);
        var door = new TdDisks(r, isPe: false);
        Assert.Equal(TdDisks.Outside, door.Why(Real, Stick.Find(r, [Real])));
        Assert.Equal(TdDisks.Outside, door.MayWrite(Real));
        Assert.Equal(TdDisks.Outside, Assert.Throws<StorageException>(() => door.Enter(Real)).Message);
        door.Leave(Real, true);
        Assert.Empty(r.Did);
        var image = TdDisks.OpenImage(Image("a.img"), 100);
        Assert.Equal(("", "", false), (door.Why(image, Stick.Find(r, [image])), door.MayWrite(image), door.Enter(image)));
        Assert.Empty(r.Did);
    }

    [Fact]
    public void On_the_stick_a_disk_is_taken_offline_before_it_is_written()
    {
        var r = new Recorder(Real);
        Assert.True(new TdDisks(r, isPe: true).Enter(Real));
        Assert.Equal(["offline True"], r.Did);
        var off = new Recorder(Real with { IsOffline = true });
        Assert.False(new TdDisks(off, isPe: true).Enter(Real));
        Assert.Empty(off.Did);
    }

    public static TheoryData<string> NotNow => ["gone", "other id", "other size", "other name", "other serial", "boot", "system", "read-only", "running"];

    [Theory]
    [MemberData(nameof(NotNow))]
    public void A_disk_that_must_not_be_written_is_never_taken_offline(string what)
    {
        var r = new Recorder(what switch
        {
            "gone" => null, "other id" => Real with { UniqueId = "U8" }, "other size" => Real with { Size = 1L << 30 }, "other name" => Real with { Name = "Other" }, "other serial" => Real with { Serial = "ZZZ99999" },
            "boot" => Real with { IsBoot = true }, "system" => Real with { IsSystem = true }, "read-only" => Real with { IsReadOnly = true }, _ => Real with { Partitions = [new() { Number = 1, Letter = "X" }] },
        });
        Assert.Throws<StorageException>(() => new TdDisks(r, isPe: true).Enter(Real));
        Assert.Empty(r.Did);
    }

    [Fact]
    public void A_pretend_disk_never_becomes_the_real_one_with_its_number()
    {
        var fake = new FakeStorage(Path.Combine(AppContext.BaseDirectory, "data", "disks.json"));
        var door = new TdDisks(fake, isPe: true);
        var stick = Stick.Find(fake, fake.Read());
        Assert.All(fake.Read(), d => Assert.Equal("", door.Device(d)));
        Assert.All(fake.Read(), d => Assert.NotEqual("", door.Why(d, stick)));
        Assert.All(fake.Read(), d => Assert.Equal(TdDisks.Outside, door.MayWrite(d)));
    }

    [Theory]
    [InlineData(0, "/dev/sda")]
    [InlineData(25, "/dev/sdz")]
    [InlineData(26, "")]
    public void Device_names(int number, string device) => Assert.Equal(device, new TdDisks(new Recorder(Real), true).Device(Real with { Number = number }));

    [Fact]
    public void The_stick_and_empty_drives_are_refused()
    {
        var json = Path.Combine(dir, "stick.json");
        File.WriteAllText(json, """[{"Number":71,"Name":"Stick","Size":64000000000,"Stick":true,"DiskImage":"a.img"},{"Number":72,"Name":"Reader","Size":0}]""");
        var fake = new FakeStorage(json);
        var disks = fake.Read();
        var door = new TdDisks(fake, false);
        Assert.Equal("This is the IanitorPE stick.", door.Why(disks[0], Stick.Find(fake, disks)));
        Assert.Equal("There is no card or disk in this drive.", door.Why(disks[1], Stick.Find(fake, disks)));
    }

    [Fact]
    public void Health_in_plain_words()
    {
        Assert.Equal("ok", TdDisks.Health(Real, new(7, "", "", "Healthy", 0, true)).Level);
        Assert.Equal("unknown", TdDisks.Health(Real, null).Level);
        Assert.Equal("image", TdDisks.Health(TdDisks.OpenImage(Image("a.img"), 100), null).Level);
        var (level, lines) = TdDisks.Health(Real, new(7, "", "", "Warning", 0, true, Wear: 95, ReadErrors: 3));
        Assert.Equal("warn", level);
        Assert.Equal(["Windows reports this disk's health as \"Warning\".", "3 read errors the disk could not correct (SMART).", "95 % of its life is used (SMART)."], lines);
    }

    [Fact]
    public void Which_disk_a_folder_is_on()
    {
        (int, string[])[] parts = [(0, [@"C:\", @"\\?\Volume{1}\"]), (3, [@"C:\mnt\data\"]), (2, [@"T:\"])];
        Assert.Equal(0, TdDisks.DiskOf(@"C:\mnt\other", parts));
        Assert.Equal(3, TdDisks.DiskOf(@"C:\mnt\data", parts));
        Assert.Equal(2, TdDisks.DiskOf(@"t:\x", parts));
        Assert.Equal(-1, TdDisks.DiskOf(@"Q:\x", parts));
        Assert.Equal(-1, TdDisks.DiskOf(@"relative", parts));
        Assert.Null(TdDisks.DiskOf(@"\\host\share\x", parts));
        Assert.Contains("on the disk being read", TdSession.CopyRefusal(Real with { Number = 2 }, @"T:\x", parts));
        Assert.Contains("could not tell which disk", TdSession.CopyRefusal(Real with { Number = 2 }, @"Q:\x", parts));
        Assert.Equal("", TdSession.CopyRefusal(Real with { Number = 2 }, @"C:\x", parts));
    }

    [Fact]
    public void A_folder_link_is_followed()
    {
        var (target, link) = (Directory.CreateDirectory(Path.Combine(dir, "target")).FullName, Path.Combine(dir, "link"));
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        Assert.Equal(5, TdDisks.DiskOf(Path.Combine(link, "sub"), [(0, [dir[..3]]), (5, [target + @"\"])]));
        Directory.Delete(link);
    }

    // ---------------------------------------------------------------- boot sectors, the MFT, the disk's GUID

    private (TdDisks Door, Disk Disk, PartBackup.Target Target) On(string image)
    {
        var d = TdDisks.OpenImage(image, 100);
        return (new(new Recorder(null), false), d, PartBackup.Target.Of(d));
    }

    [Fact]
    public void A_broken_boot_sector_is_mended_from_its_backup()
    {
        var file = Image("boot.img");
        Put(file, Start * S + 0x28, [0x11, 0x22, 0x33, 0x44]);
        var (door, d, t) = On(file);
        var state = TdSectors.Boot(t, Start, Length);
        Assert.Equal(("bad", "ok"), (state.First, state.Backup));
        Assert.StartsWith("size ", state.Why);
        var save = Path.Combine(dir, "saves");
        var (ok, text) = TdSectors.MendBoot(door, d, Start, Length, save);
        Assert.True(ok, text);
        Assert.Equal(BootSector(), Get(file, Start * S, S));
        Assert.Equal(0x11, File.ReadAllBytes(Assert.Single(Directory.GetFiles(save, "bootsector-2048-before-*.bin")))[0x28]);
        Assert.Single(Directory.GetFiles(save, "bootsector-2048-backup-*.bin"));
        Assert.Equal((false, "The boot sector is sound; nothing was written."), TdSectors.MendBoot(door, d, Start, Length, save));
    }

    [Fact]
    public void With_both_boot_sectors_gone_nothing_is_written()
    {
        var file = Image("both.img");
        Put(file, Start * S, new byte[S]);
        Put(file, (Start + Length - 1) * S, new byte[S]);
        var before = File.ReadAllBytes(file);
        var (door, d, t) = On(file);
        var (ok, text) = TdSectors.MendBoot(door, d, Start, Length, Path.Combine(dir, "saves"));
        Assert.False(ok);
        Assert.Contains("is not sound either (no NTFS mark)", text);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal("unknown", TdSectors.Boot(t, Sectors + 5, Length).First);
    }

    [Theory]
    [InlineData(0x03, 0, "no NTFS mark")]
    [InlineData(0x1FE, 0, "no end mark")]
    [InlineData(0x0C, 8, "sector size 2048, the disk has 512")]
    [InlineData(0x0D, 3, "sectors per cluster 3")]
    [InlineData(0x37, 0x7F, "its MFT lies outside the partition")]
    [InlineData(0x2F, 0x7F, "size ")]
    public void What_makes_a_boot_sector_unsound(int at, byte value, string why)
    {
        var b = BootSector();
        Assert.Equal("", TdSectors.Check(b, Length, S));
        b[at] = value;
        Assert.StartsWith(why, TdSectors.Check(b, Length, S));
    }

    [Fact]
    public void The_MFT_and_its_mirror()
    {
        var file = Image("mft.img");
        var t = PartBackup.Target.Image(file);
        Assert.False(TdSectors.MftDiffers(t, Start, Length));
        var (mft, mirror) = (Start * S + 4 * 4096, Start * S + 100 * 4096);
        Put(file, mft, "FILE"u8.ToArray());
        Assert.True(TdSectors.MftDiffers(t, Start, Length));
        var save = Path.Combine(dir, "mftsaves");
        TdSectors.SaveMft(t, Start, new("fix-mirror", mft, mirror, 4096), save);
        Assert.Equal("FILE"u8, File.ReadAllBytes(Assert.Single(Directory.GetFiles(save, "mft-2048-before-*.bin"))).AsSpan(0, 4));
        Assert.Equal(4096, new FileInfo(Assert.Single(Directory.GetFiles(save, "mftmirror-2048-before-*.bin"))).Length);
        Assert.Throws<InvalidDataException>(() => TdSectors.SaveMft(t, Start, new("fix-mirror"), save));
        Put(file, Start * S, new byte[S]);
        Assert.Null(TdSectors.MftDiffers(t, Start, Length));
    }

    [Fact]
    public void A_disk_GUID_of_zero_gets_a_fresh_one_in_both_headers()
    {
        var file = Image("guid.img");
        var (door, d, _) = On(file);
        var save = Path.Combine(dir, "guidsaves");
        var (ok, changed, text) = TdSectors.FreshGuid(door, d, save);
        Assert.True(ok && changed, text);
        var (one, two) = (Get(file, S, S), Get(file, (Sectors - 1) * S, S));
        Assert.NotEqual(new byte[16], one[56..72]);
        Assert.Equal(one[56..72], two[56..72]);
        foreach (var h in new[] { one, two })
        {
            var said = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(16));
            h.AsSpan(16, 4).Clear();
            Assert.Equal(PartBackup.Crc(h.AsSpan(0, 92)), said);
        }
        Assert.Equal(2, Directory.GetFiles(save, "gpt-header-*-before-guid-*.bin").Length);
        Assert.Equal((true, false), TdSectors.FreshGuid(door, d) is var again ? (again.Ok, again.Changed) : default);
        Assert.Equal(one[56..72], Get(file, S + 56, 16));
    }

    [Fact]
    public void A_GUID_is_not_written_when_the_backup_header_is_gone()
    {
        var file = Image("guid2.img");
        Put(file, (Sectors - 1) * S, new byte[S]);
        var before = File.ReadAllBytes(file);
        var (door, d, _) = On(file);
        var (ok, _, text) = TdSectors.FreshGuid(door, d);
        Assert.False(ok);
        Assert.Contains("no backup GPT header", text);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void The_kind_of_table_a_disk_shows()
    {
        Assert.Equal("gpt", TdSectors.TableKind(PartBackup.Target.Image(Image("g.img"))));
        var file = Image("n.img", gpt: false);
        Assert.Equal("", TdSectors.TableKind(PartBackup.Target.Image(file)));
        var mbr = new byte[S];
        (mbr[450], mbr[510], mbr[511]) = (7, 0x55, 0xAA);
        Put(file, 0, mbr);
        Assert.Equal("mbr", TdSectors.TableKind(PartBackup.Target.Image(file)));
        Put(file, (Sectors - 1) * S, "EFI PART"u8.ToArray());
        Assert.Equal("gpt", TdSectors.TableKind(PartBackup.Target.Image(file)));
    }

    // ---------------------------------------------------------------- a copy of the disk (Effigi's)

    private void Copied(string root, string old, string to, bool done)
    {
        var f = Directory.CreateDirectory(Path.Combine(root, "20261205-1226-a-b")).FullName;
        File.WriteAllText(Path.Combine(f, "pair.json"), $$"""{"Made":"2026-12-05T12:26:00","Mode":"every-byte","Old":{"Identity":"{{old}}","Key":""},"New":{"Key":{{JsonSerializer.Serialize(to)}} } }""");
        File.WriteAllText(Path.Combine(f, "plan.json"), """{"Areas":[{"Name":"all","InPos":0,"Size":1048576,"OutPos":0}]}""");
        File.WriteAllText(Path.Combine(f, "domain.map"), "# Mapfile\n0x00000000  +  1\n0x00000000  0x00100000  +\n");
        File.WriteAllText(Path.Combine(f, "copy.map"), "# Mapfile\n0x00000000  +  1\n" + (done ? "0x00000000  0x00100000  +\n" : "0x00000000  0x00080000  +\n0x00080000  0x00080000  ?\n"));
    }

    [Fact]
    public void A_finished_copy_of_the_disk_is_offered()
    {
        var root = Path.Combine(dir, "copies");
        var copy = Real with { Number = 5, Serial = "NEWSER5678", UniqueId = "U5" };
        Assert.Null(TdCopy.Find(Real, [Real, copy], root));
        Copied(root, "serial:ABC12345", "serial:NEWSER5678", true);
        var c = TdCopy.Find(Real, [Real, copy], root)!;
        Assert.Equal(("Disk 5", false), (c.Where, c.SomeUnread));
        Assert.Equal("today at 12:26", c.MadeText(new(2026, 12, 5)));
        Assert.Equal("yesterday at 12:26", c.MadeText(new(2026, 12, 6)));
        Assert.Equal("on 5 Dec at 12:26", c.MadeText(new(2026, 12, 10)));
        Assert.Null(TdCopy.Find(copy, [Real, copy], root));
        Assert.Null(TdCopy.Find(Real, [Real], root));
        Copied(root, "serial:ABC12345", "serial:NEWSER5678", false);
        Assert.Null(TdCopy.Find(Real, [Real, copy], root));
        // Two disks that look the same: neither is offered.
        var twin = Real with { Number = 6, Serial = "", Name = "Twin" };
        Copied(root, "serial:ABC12345", $"model:Twin|size:{Real.Size}", true);
        Assert.Equal("Disk 6", TdCopy.Find(Real, [Real, twin], root)!.Where);
        Assert.Null(TdCopy.Find(Real, [Real, twin, twin with { Number = 8 }], root));
        var image = Image("copy-target.img");
        Copied(root, "serial:ABC12345", "image:" + image, true);
        Assert.Equal("image file copy-target.img", TdCopy.Find(Real, [Real], root)!.Where);
        File.Delete(image);
        Assert.Null(TdCopy.Find(Real, [Real], root));
    }

    // ---------------------------------------------------------------- the whole way through

    [Fact]
    public void Without_TestDisk_nothing_can_be_searched()
    {
        var s = Session(Pretend(Image("d.img")), "");
        Assert.Equal(71, s.Cur!.Number);
        Assert.Equal("gpt", s.Table);
        Assert.Equal(TdSession.Missing, s.Gate);
        s.Search();
        Assert.Equal((false, TdSession.Missing, true), (s.Busy, s.Note, s.NoteBad));
    }

    [Fact]
    public void A_failing_disk_is_not_searched_before_the_user_has_said_so()
    {
        // The test disks' SMART data says that disk 1 is failing.
        var s = Session(Pretend(Image("d.img"), 1), TestDisk(Whole), disk: 1);
        Assert.StartsWith("Choose \"Copy it first\"", s.Gate);
        s.Search();
        Assert.False(s.Busy);
        s.SmartOk = true;
        Assert.Equal("", s.Gate);
    }

    [Fact]
    public void A_disk_that_changed_since_the_sender_saw_it_is_not_chosen()
    {
        var s = new TdSession(Pretend(Image("d.img")), ask, TestDisk(Whole), dir, false);
        s.Look(71, "u:another", "disk-general");
        Assert.Null(s.Cur);
        Assert.Equal("changed", s.Hand!.State);
        s.Search();
        Assert.False(s.Busy);
    }

    [Fact]
    public void A_search_notes_the_disk_and_finds_the_partition()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Whole));
        s.Search();
        Assert.True(s.Busy && s.Searching && s.CanStop && !s.Writing);
        var note = Assert.Single(InUse.Notes(s.Cur, own: true));
        Assert.Equal((false, "searching this disk for lost partitions"), (note.Writes, note.Doing));
        Assert.Equal("", s.InUseBy(s.Cur!).Text);
        Wait(s);
        Assert.Empty(InUse.Notes(s.Cur, own: true));
        Assert.Equal(("quick", 1, 0), (s.Kind, s.Result!.Current.Count, s.MissingParts.Count));
        Assert.Contains($"/log /cmd {s.Cur!.ImagePath} partition_gpt,analyze", Calls);
        s.SetTable("mbr");
        Assert.Null(s.Result);
    }

    [Fact]
    public void A_lost_partition_is_written_back_and_the_old_table_put_back_again()
    {
        // The disk's own table is whole here, so that there is something to put back.
        var file = Image("d.img", diskGuid: Guid.NewGuid());
        var old = File.ReadAllBytes(file);
        var after = old.ToArray();
        new byte[2 * S].CopyTo(after, 0);
        File.WriteAllBytes(Path.Combine(dir, "after.img"), after);
        var s = Session(Pretend(file), TestDisk(Lost, Written));
        s.Search();
        Wait(s);
        Assert.Equal((1, 1, 0), (s.MissingParts.Count, s.ToWrite.Count, s.Dropped.Count));
        s.WriteTable();
        Assert.True(s.Writing);
        Assert.True(Assert.Single(InUse.Notes(s.Cur, own: true)).Writes);
        Answer(Whole);
        Wait(s);
        Assert.True(s.Done!.Ok, s.Done.Text);
        Assert.StartsWith("Written and read back", s.Done.Text);
        Assert.Equal(["write 71"], ask.Asked);
        Assert.Contains("partition_gpt,analyze,noconfirm,write", Calls);
        Assert.True(s.Backup!.CanRestore);
        Assert.Equal(after, File.ReadAllBytes(file));

        s.PutBack();
        Assert.Matches("(?s)^Put the old partition table back.*Disk 71 .*Type the disk number to confirm. \\[71\\]$", ask.Asked[^1]);
        Assert.True(s.Done.Ok, s.Done.Text);
        Wait(s);
        Assert.Equal(old, File.ReadAllBytes(file));
        Assert.Null(s.Backup);
    }

    [Theory]
    [InlineData(true, true, "Read again, the partition table holds every partition")]
    [InlineData(false, false, "The table was not written, or only in part")]
    public void When_TestDisk_breaks_off_a_write_the_disk_tells_what_became_of_it(bool wrote, bool ok, string said)
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Lost, wrote ? Written.Replace(End, "") : "Partition table type: EFI GPT\n"));
        s.Search();
        Wait(s);
        s.WriteTable();
        if (wrote) Answer(Whole);
        Wait(s);
        Assert.Equal(ok, s.Done!.Ok);
        Assert.StartsWith(said, s.Done.Text);
        Assert.Contains("TestDisk did not finish as expected", s.Done.Text);
        Assert.True(s.Backup!.CanRestore);
    }

    [Fact]
    public void A_table_that_reads_back_differently_is_said_to_be_wrong()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Lost, Written));
        s.Search();
        Wait(s);
        s.WriteTable();
        Wait(s);
        Assert.False(s.Done!.Ok);
        Assert.Contains("it does not hold every partition it was to write (1 missing)", s.Done.Text);
    }

    [Fact]
    public void Nothing_is_written_when_the_user_says_no()
    {
        var file = Image("d.img");
        var before = File.ReadAllBytes(file);
        var s = Session(Pretend(file), TestDisk(Lost, Written));
        s.Search();
        Wait(s);
        ask.Yes = false;
        s.WriteTable();
        Assert.False(s.Busy);
        Assert.DoesNotContain("noconfirm", Calls);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Null(s.Backup);
    }

    [Fact]
    public void Nothing_is_written_when_the_table_cannot_be_saved_and_the_user_stops_there()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Lost, Written));
        s.Search();
        Wait(s);
        // A file where the backups' folder should be.
        File.WriteAllText(Path.Combine(dir, "work", "partbackups"), "");
        var stops = new StopsAtBackup();
        var t = new TdSession(Pretend(Path.Combine(dir, "d.img")), stops, Path.Combine(dir, "testdisk.cmd"), Path.Combine(dir, "work"), false);
        t.Look(71);
        t.Search();
        Wait(t);
        t.WriteTable();
        Assert.Contains("could not be saved first", stops.Asked);
        Assert.Equal((false, "Nothing was written."), (t.Busy, t.Note));
        Assert.DoesNotContain("noconfirm", Calls);
    }

    private sealed class StopsAtBackup : ITdAsk
    {
        public string Asked = "";
        public bool Go(string question) => true;
        public bool WithoutBackup(string question) { Asked = question; return false; }
        public bool Write(string want) => true;
        public bool Typed(string question, string want) => true;
        public string BackupFolder() => "";
        public string CopyFolder() => "";
    }

    [Fact]
    public void A_disk_another_tool_works_on_is_searched_but_not_written()
    {
        var s = Session(Pretend(Image("d.img"), 73), TestDisk(Lost, Written), disk: 73);
        using var other = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            InUse.Set("effigi", s.Cur!, "copying this disk", false, other.Id);
            Assert.StartsWith("In use: Effigi is copying this disk", s.InUseBy(s.Cur!).Text);
            s.Search();
            Wait(s);
            s.WriteTable();
            Assert.False(s.Busy);
            Assert.StartsWith("Nothing was written. Disk 73 cannot be changed now: Effigi is copying it", s.Note);
            s.MendBoot(s.Result!.Proposed[0]);
            Assert.StartsWith("Nothing was written.", s.Note);
            Assert.Empty(ask.Asked);
            Assert.DoesNotContain("noconfirm", Calls);
        }
        finally
        {
            other.Kill();
            other.WaitForExit();
            InUse.Clear("effigi", 73, other.Id);
        }
    }

    private const string TwoLost = "Partition table type: EFI GPT\n" + Head + "search_part()\n    " + Line + "     MS Data                     6144       7167       1024 [TWO]\n     NTFS, blocksize=4096\n";
    private const string TwoTable = "interface_write()\n 1 P" + Line + " 2 P MS Data                     6144       7167       1024 [TWO]\n" + End;

    [Fact]
    public void A_find_that_is_unticked_is_dropped_by_its_number()
    {
        var numbers = "ask_structure_cli:\nstructure 1 P     MS Data                     2048       6143       4096 [NEWVOL]\nstructure 2 P     MS Data                     6144       7167       1024 [TWO]\n";
        var s = Session(Pretend(Image("d.img")), TestDisk(TwoLost + numbers + TwoTable, Written));
        s.Search();
        Wait(s);
        s.Ticks[1].On = false;
        s.WriteTable();
        Wait(s);
        Assert.Contains("partition_gpt,analyze,status,2,D,noconfirm,write", Calls);
    }

    [Fact]
    public void A_search_that_was_stopped_early_is_not_written()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Lost, Written));
        File.WriteAllText(s.Exe, File.ReadAllText(s.Exe).Replace(":read", ":read\r\n\"%SystemRoot%\\System32\\ping.exe\" -n 3 127.0.0.1 >nul"));
        s.Search();
        s.StopRun();
        Wait(s);
        Assert.Equal((1, true), (s.ToWrite.Count, s.Partial));
        s.WriteTable();
        Assert.False(s.Busy);
        Assert.StartsWith("Nothing was written: the search was stopped early", s.Note);
        Assert.Empty(ask.Asked);
        Assert.DoesNotContain("noconfirm", Calls);

        s.Search();
        Wait(s);
        Assert.False(s.Partial);
    }

    [Fact]
    public void A_find_without_a_number_cannot_be_left_out()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(TwoLost + TwoTable, Written));
        s.Search();
        Wait(s);
        s.Ticks[1].On = false;
        s.WriteTable();
        Assert.False(s.Busy);
        Assert.Contains("cannot leave a find out", s.Note);
        Assert.Empty(ask.Asked);
    }

    [Fact]
    public void Two_ticked_finds_that_overlap_are_not_written()
    {
        var log = "Partition table type: EFI GPT\n" + Head + "interface_write()\n 1 P" + Line + " 2 P MS Data                     5000       7047       2048 [TWO]\n" + End;
        var s = Session(Pretend(Image("d.img")), TestDisk(log, Written));
        s.Search();
        Wait(s);
        Assert.Equal([true, false], s.Ticks.Select(t => t.On));
        s.Ticks[1].On = true;
        s.WriteTable();
        Assert.False(s.Busy);
        Assert.Equal("Nothing was written: \"NEWVOL\" and \"TWO\" overlap, so both cannot be in the table. Untick one of them.", s.Note);
    }

    [Fact]
    public void The_boot_sector_is_mended_from_the_window()
    {
        var file = Image("d.img");
        Put(file, Start * S, new byte[S]);
        var s = Session(Pretend(file), TestDisk(Whole));
        s.Search();
        Wait(s);
        var p = s.Result!.Proposed[0];
        Assert.Equal(("bad", "ok"), (s.Boot(p).First, s.Boot(p).Backup));
        s.MendBoot(p);
        Wait(s);
        Assert.True(s.Done!.Ok, s.Done.Text);
        Assert.Matches("(?s)^Mend the boot sector of the NTFS partition \"NEWVOL\".*\\[71\\]$", Assert.Single(ask.Asked));
        Assert.Equal(BootSector(), Get(file, Start * S, S));
        Assert.Equal("ok", s.Boot(p).First);
    }

    [Fact]
    public void A_boot_sector_is_rebuilt_only_after_its_files_were_shown()
    {
        var good = Image("good.img");
        var file = Image("d.img");
        Put(file, Start * S, new byte[S]);
        Put(file, (Start + Length - 1) * S, new byte[S]);
        // The search does not find it any more: it is only in the table.
        var only = "Partition table type: EFI GPT\n" + Head + "Current partition structure:\n 2 P MS Data                     2048       6143       4096\n\nsearch_part()\n\ninterface_write()\n" + End;
        var s = Session(Pretend(file), TestDisk(only));
        s.Search();
        Wait(s);
        var p = Assert.Single(s.Unreadable);
        s.WriteRebuilt(p);
        Assert.False(s.Busy);
        Answer(string.Join('\n', rebuiltLog));
        var before = File.ReadAllBytes(file);
        s.Rebuild(p);
        Assert.Equal("bsdry", s.Step);
        Wait(s);
        Assert.True(s.Rebuilt(p)!.CanWrite);
        Assert.Equal(before, File.ReadAllBytes(file));

        Answer(only, string.Join('\n', [.. rebuiltLog, "Write new boot!"]));
        File.Copy(good, Path.Combine(dir, "after.img"));
        s.WriteRebuilt(p);
        Assert.True(s.Writing);
        Wait(s);
        Assert.True(s.Done!.Ok, s.Done.Text);
        Assert.StartsWith("Boot sector rebuilt and read back", s.Done.Text);
        Assert.Contains("partition_gpt,advanced,2,boot,rebuildbs,noconfirm,write", Calls);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "work", "partbackups", "bootsectors")).Length);
        Assert.NotNull(s.Backup);
    }

    [Fact]
    public void The_MFT_is_mended_after_the_dry_run_and_the_question()
    {
        var good = Image("good.img");
        var file = Image("d.img");
        var (mft, mirror) = (Start * S + 4 * 4096, Start * S + 100 * 4096);
        Put(file, mirror, "BAD!"u8.ToArray());
        var s = Session(Pretend(file), TestDisk(Whole));
        s.Search();
        Wait(s);
        var p = s.Result!.Proposed[0];
        Assert.True(s.MftDiffers(p));
        Answer($"repair_MFT: MFT at byte {mft}, MFT mirror at byte {mirror}, 4096 bytes each\nrepair_MFT: would fix MFT mirror using MFT\n" + End, "MFT mirror fixed.\n" + End);
        File.Copy(good, Path.Combine(dir, "after.img"));
        s.MendMft(p);
        Assert.Equal(("mftdry", false), (s.Step, s.Writing));
        Wait(s);
        Assert.True(s.Done!.Ok, s.Done.Text);
        Assert.Matches("(?s)Mend the MFT of the NTFS partition \"NEWVOL\".*\\[71\\]$", Assert.Single(ask.Asked));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "work", "partbackups", "mft")).Length);
        Assert.False(s.MftDiffers(p));
    }

    [Fact]
    public void The_MFT_is_not_touched_when_the_user_says_no()
    {
        var file = Image("d.img");
        Put(file, Start * S + 100 * 4096, "BAD!"u8.ToArray());
        var s = Session(Pretend(file), TestDisk(Whole));
        s.Search();
        Wait(s);
        Answer("repair_MFT: MFT at byte 1064960, MFT mirror at byte 1458176, 4096 bytes each\nrepair_MFT: would fix MFT mirror using MFT\n" + End, "MFT mirror fixed.\n" + End);
        ask.Yes = false;
        s.MendMft(s.Result!.Proposed[0]);
        Wait(s);
        Assert.Single(ask.Asked);
        Assert.DoesNotContain("noconfirm", Calls);
        Assert.Null(s.Done);
    }

    [Fact]
    public void Ticked_files_are_copied_by_name()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Whole));
        s.Search();
        Wait(s);
        var p = s.Result!.Proposed[0];
        Answer(Head + "Directory /\n      40 -rw-r--r--     0      0      1234  3-Dec-2026 09:56 Bl\u00E5b\u00E6r.txt\n      41 drwxr-xr-x     0      0         0  3-Dec-2026 09:56 Docs" + End);
        s.ShowFiles(p);
        Wait(s);
        Assert.Equal(["Bl\u00E5b\u00E6r.txt", "Docs"], s.Files!.Select(f => f.Name));
        s.FileTicks.UnionWith(s.Files!.Select(f => f.Key));
        ask.Copies = Path.Combine(dir, "out");
        Answer("copy_chosen: /Docs: failed\nCopy chosen done! 4 ok, 1 failed, 0 not found\n" + End);
        s.Copy(p, deleted: false);
        Wait(s);
        Assert.StartsWith($"Copied 4 files to {ask.Copies}. 1 could not be copied (/Docs).", s.Note);
        Assert.True(s.NoteBad);
        Assert.Equal("/Bl\u00E5b\u00E6r.txt\n/Docs\n", File.ReadAllText(Path.Combine(dir, "copylist.txt")));
        Assert.Contains("partition_gpt,advanced,1,list,fullpathname,copychosen", Calls);
    }

    [Fact]
    public void Deleted_files_are_copied_by_their_number()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk(Whole));
        s.Search();
        Wait(s);
        var p = s.Result!.Proposed[0];
        Answer(Head + "Directory /\nX     41 -rw-r--r--     0      0      1234  3-Dec-2026 09:56 gone.txt" + End);
        s.ShowDeleted(p);
        Wait(s);
        s.DeletedTicks.Add(Assert.Single(s.Deleted!).Key);
        ask.Copies = dir;
        Answer("NTFS undelete chosen done (1/1)\n" + End);
        s.Copy(p, deleted: true);
        Wait(s);
        Assert.Equal("41\n", File.ReadAllText(Path.Combine(dir, "copylist.txt")));
        Assert.StartsWith("Copied 1 file to ", s.Note);
        Assert.Contains("comes back damaged", s.Note);
    }

    [Fact]
    public void A_run_that_went_wrong_says_so()
    {
        var s = Session(Pretend(Image("d.img")), TestDisk("Syntax error in command line: x\n"));
        s.Search();
        Wait(s);
        Assert.StartsWith("TestDisk did not finish as expected (TestDisk did not understand the command at \"x\".", s.Note);
        Assert.True(s.NoteBad);
        Assert.Null(s.Result);
    }

    [Fact]
    public void A_TestDisk_that_cannot_start_says_so()
    {
        var s = Session(Pretend(Image("d.img")), Path.Combine(dir, "nothing-here.exe"));
        s.Search();
        Assert.False(s.Busy);
        Assert.StartsWith("TestDisk could not be started", s.Note);
    }

    [Fact]
    public void Virtual_disk_files_are_not_opened_as_images()
    {
        var s = Session(Pretend(Image("d.img")), "");
        s.OpenImage(Path.Combine(dir, "x.VHDX"));
        Assert.StartsWith("A .vhd or .vhdx is not a plain image.", s.Note);
        Assert.Equal(71, s.Cur!.Number);
        s.OpenImage(Image("other.img", gpt: false));
        Assert.Equal((100, "other.img", "", "gpt"), (s.Cur!.Number, s.Cur.Name, s.Guess, s.Table));
        Assert.Equal("", s.InUseBy(s.Cur).Text);
        Assert.Equal("Image other.img  4 MB", TdDisks.Line(s.Cur));
    }
}
