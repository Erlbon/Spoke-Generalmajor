using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>Pretend disks, files in a temp folder, and a stand-in for the worker. Nothing opens a real disk, and PhotoRec is never run.</summary>
public sealed class SalvageTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("generalmajor-salvage").FullName;

    public SalvageTests() => Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", "salvage", name);

    private string Write(string name, string text = "")
    {
        var f = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
        return f;
    }

    private static Disk Drive(int number = 91, string letter = "Q", string serial = "ABC12345") => new()
    {
        Number = number, Name = "Pretend", Size = 64L << 30, Style = "GPT", DiskGuid = "{11111111-2222-3333-4444-555555555555}", BusType = "USB", Serial = serial,
        Partitions = [new() { Number = 1, Letter = letter, Offset = 1 << 20, Size = 32L << 30, FileSystem = "NTFS" }],
    };

    private static SalvagePatient Real(Disk? disk = null) => new(disk ?? Drive(), $@"\\.\PhysicalDrive{(disk ?? Drive()).Number}");

    private static IReadOnlyList<SalvagePatient> Pretend => SalvagePatient.Read(new FakeStorage(Data("disks.json")), false);

    /// <summary>A real PC's disks, without reading any.</summary>
    private sealed class Pc_(params Disk[] disks) : IStorage
    {
        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => disks;
        public string Signature() => "";
        public Disk? Again(int number) => null;
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long, long)? SupportedSize(int disk, int partition) => null;
        public void Rescan() { }
        public void SetOffline(int disk, bool offline) => throw new InvalidOperationException();
        public void SetReadOnly(int disk, bool readOnly) => throw new InvalidOperationException();
        public void Initialise(int disk, bool gpt) => throw new InvalidOperationException();
        public void NewPartition(int disk, string label = "") => throw new InvalidOperationException();
        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => throw new InvalidOperationException();
        public void Format(int disk, int partition, string fileSystem, string label) => throw new InvalidOperationException();
        public void Resize(int disk, int partition, long size) => throw new InvalidOperationException();
        public void SetActive(int disk, int partition) => throw new InvalidOperationException();
        public void Delete(int disk, int partition) => throw new InvalidOperationException();
    }

    // ---- never onto the formatted disk

    [Theory]
    [InlineData(@"Q:\")]
    [InlineData(@"Q:\Recovered\here")]
    [InlineData(@"q:\recovered")]
    public void Nothing_is_saved_on_the_formatted_disk(string path) => Assert.Equal(SalvageTarget.OnPatient, SalvageTarget.Why(path, Real(), [Drive()]));

    [Fact]
    public void Any_partition_of_the_formatted_disk_is_refused()
    {
        var d = Drive() with { Partitions = [new() { Number = 1, Letter = "" }, new() { Number = 2, Letter = "R" }] };
        Assert.Equal(SalvageTarget.OnPatient, SalvageTarget.Why(@"R:\x", Real(d), [d]));
    }

    [Theory]
    [InlineData(@"X:\")]
    [InlineData(@"x:\files")]
    public void Nothing_is_saved_in_the_running_PE(string path)
    {
        Assert.Equal(SalvageTarget.OnPe, SalvageTarget.Why(path, Real(), [Drive()]));
        Assert.Equal(SalvageTarget.OnPe, SalvageTarget.Why(path, SalvagePatient.OfFile(Write("a.img", "x"), 100), []));
    }

    [Theory]
    [InlineData(@"Z:\x", DriveType.Fixed)]
    [InlineData(@"Z:\x", DriveType.Unknown)]
    [InlineData(@"\\?\Volume{1}\x", null)]
    [InlineData("", null)]
    public void A_disk_that_cannot_be_told_is_refused(string path, DriveType? kind) =>
        Assert.Equal(SalvageTarget.Untold, SalvageTarget.Why(path.Length == 0 ? "nowhere" : path, Real(), [Drive()], kind));

    [Fact]
    public void Another_disk_and_a_network_drive_are_allowed()
    {
        Assert.Equal("", SalvageTarget.Why(@"R:\x", Real(), [Drive(), Drive(92, "R", "OTHER123")]));
        Assert.Equal("", SalvageTarget.Why(@"Z:\x", Real(), [Drive()], DriveType.Network));
        Assert.Equal("", SalvageTarget.Why(@"Q:\x", SalvagePatient.OfFile(Write("a.img", "x"), 100), [Drive()]));
    }

    [Fact]
    public void A_disk_another_tool_works_on_is_refused()
    {
        var other = Drive(93, "R", "BUSYDISK1");
        // Process 4 is Windows itself: always there.
        InUse.Set("effigi", other, "copying to this disk", true, 4);
        try { Assert.StartsWith("Disk 93 cannot be used", SalvageTarget.Why(@"R:\x", Real(), [Drive(), other])); }
        finally { InUse.Clear("effigi", 93, 4); }
    }

    [Fact]
    public void The_ticked_files_must_fit()
    {
        Assert.Equal("", SalvageTarget.RoomWhy(200L << 20, 100L << 20));
        Assert.Equal("The stick has 100 MB free; the ticked files need 100 MB. Press Change and pick another disk (not the formatted disk).", SalvageTarget.RoomWhy(100L << 20, 100L << 20));
    }

    // ---- which disk may be the formatted one

    [Fact]
    public void Outside_PE_no_real_disk_may_be_scanned()
    {
        var p = Assert.Single(SalvagePatient.Read(new Pc_(Drive()), false));
        Assert.Equal((SalvagePatient.OutsidePe, @"\\.\PhysicalDrive91"), (p.Why, p.Source));
        Assert.Equal("", Assert.Single(SalvagePatient.Read(new Pc_(Drive()), true)).Why);
    }

    [Fact]
    public void An_empty_card_reader_and_the_running_PE_are_refused()
    {
        Assert.Equal(Words.Why("nomedia"), Assert.Single(SalvagePatient.Read(new Pc_(Drive() with { Size = 0 }), true)).Why);
        Assert.Equal(Words.Why("running"), Assert.Single(SalvagePatient.Read(new Pc_(Drive(letter: "X")), true)).Why);
    }

    [Fact]
    public void The_stick_is_refused_and_a_test_disk_without_a_file_too()
    {
        Assert.Equal(Words.Why("stick"), Pretend.Single(p => p.Disk.Number == 6).Why);
        var f = Write("d.json", """[{"Number":1,"Name":"x","Size":9000000},{"Number":2,"Name":"y","Size":9000000,"Stick":true,"DiskImage":"a.img"}]""");
        var read = SalvagePatient.Read(new FakeStorage(f), true);
        Assert.Equal("Test disks: this one has no image file to scan.", read[0].Why);
        Assert.Equal(Words.Why("stick"), read[1].Why);
    }

    [Theory]
    [InlineData("disk-d", "ok", "Health (SMART): no warning signs.")]
    [InlineData("smart", "warn", "Windows reports this disk's health as \"Warning\".|37 read errors the disk could not correct (SMART).")]
    [InlineData("ssd", "ok", "Health (SMART): no warning signs.")]
    [InlineData("exfat", "image", "An image file: reading it cannot harm a disk.")]
    public void Health(string serial, string level, string lines)
    {
        var (l, said) = Pretend.Single(p => p.Disk.Serial == serial).HealthSaid;
        Assert.Equal((level, lines), (l, string.Join('|', said)));
    }

    [Fact]
    public void A_worn_disk_warns_and_one_not_read_says_so()
    {
        Assert.Equal("90 % of its life is used (SMART).", Assert.Single((Real() with { Health = "Healthy", Wear = 90 }).HealthSaid.Lines));
        Assert.Equal("ok", (Real() with { Health = "Healthy", Wear = 89 }).HealthSaid.Level);
        Assert.Equal("unknown", Real().HealthSaid.Level);
    }

    [Fact]
    public void The_scan_waits_for_what_is_missing()
    {
        var ok = Pretend.Single(p => p.Disk.Number == 1);
        var (ntfs, smart, exfat) = (SalvageProbe.Parse(ok.Probe), Pretend.Single(p => p.Disk.Number == 3), Pretend.Single(p => p.Disk.Number == 5));
        Assert.Equal("", ok.Gate(true, ntfs, false, false));
        Assert.Equal(SalvageTools.NoEngine, ok.Gate(false, ntfs, true, true));
        Assert.Equal("Choose \"Copy it first\" or \"Scan it anyway\" above.", smart.Gate(true, ntfs, false, true));
        Assert.Equal("", smart.Gate(true, ntfs, true, false));
        Assert.StartsWith("No NTFS on this disk", exfat.Gate(true, SalvageProbe.Parse(exfat.Probe), true, false));
        Assert.Equal("", exfat.Gate(true, SalvageProbe.Parse(exfat.Probe), false, true));
        Assert.Equal("This disk cannot be the formatted disk.", Pretend.Single(p => p.Disk.Number == 6).Gate(true, ntfs, true, true));
    }

    // ---- a saved scan is never taken for another disk's

    [Fact]
    public void Two_disks_of_one_model_and_size_never_share_a_scan()
    {
        Assert.NotEqual(Real(Drive(serial: "AAAA1111")).Id, Real(Drive(serial: "BBBB2222")).Id);
        var (a, b) = (Drive(serial: "0000000000"), Drive(serial: "0000000000") with { DiskGuid = "{99999999-2222-3333-4444-555555555555}" });
        Assert.NotEqual(Real(a).Id, Real(b).Id);
        Assert.NotEqual(Real(a).Id, Real(a with { Partitions = [] }).Id);
        Assert.Equal("disk-ABC12345-68719476736", Real().Id);
        // The disk's number is not who it is.
        Assert.Equal(Real().Id, Real(Drive(95)).Id);
    }

    private void Scan(SalvagePatient p, bool done = false, long? size = null)
    {
        File.WriteAllText(p.StateFile(dir), "");
        File.WriteAllText(p.StateFile(dir) + ".json", $$"""{"source":"x","size":{{size ?? p.Disk.Size}},"next_sector":5,"done":{{(done ? "true" : "false")}},"saved":"2026-12-03 10:12:44","pct":42.3}""");
    }

    [Fact]
    public void A_saved_scan_is_found_again_and_forgotten()
    {
        var p = Real();
        Assert.Null(p.Saved(dir));
        Scan(p);
        p.SaveOwner(dir);
        Assert.Equal(new SavedScan(false, 42.3, "2026-12-03 10:12:44", false), p.Saved(dir));
        // The same serial with a new partition table is the same disk.
        Assert.NotNull(Real(Drive() with { Style = "MBR", Signature = 5 }).Saved(dir));
        File.WriteAllText(p.TreeFile(dir), "");
        Assert.True(p.Saved(dir)!.HasTree);
        p.Forget(dir);
        Assert.Null(p.Saved(dir));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public void A_saved_scan_of_a_disk_without_a_serial_needs_its_owner()
    {
        var p = Real(Drive(serial: ""));
        Scan(p);
        Assert.Equal("it was saved without the disk's ID", p.OwnerWhy(dir));
        Assert.Null(p.Saved(dir));
        p.SaveOwner(dir);
        Assert.Equal("", p.OwnerWhy(dir));
        Assert.NotNull(p.Saved(dir));
        var f = Directory.GetFiles(dir, "*.owner.json").Single();
        var was = File.ReadAllText(f);
        File.WriteAllText(f, was.Replace("gpt-11111111", "gpt-99999999"));
        Assert.Equal("the disk's ID or layout is not the same", p.OwnerWhy(dir));
        File.WriteAllText(f, was.Replace("68719476736,", "5,"));
        Assert.Equal("it belongs to a disk of another size", p.OwnerWhy(dir));
        File.WriteAllText(f, was.Replace(p.Id, "disk-other"));
        Assert.Equal("it belongs to another disk", p.OwnerWhy(dir));
        File.WriteAllText(f, "{");
        Assert.Equal("its owner file could not be read", p.OwnerWhy(dir));
        Assert.Null(p.Saved(dir));
    }

    [Fact]
    public void A_disk_nothing_tells_apart_never_gets_a_saved_scan()
    {
        var p = Real(Drive(serial: "") with { Style = "RAW", DiskGuid = "", Partitions = [] });
        Scan(p);
        p.SaveOwner(dir);
        Assert.Equal("it was saved without the disk's ID", p.OwnerWhy(dir));
        Assert.Null(p.Saved(dir));
    }

    [Fact]
    public void A_scan_of_another_size_is_not_shown()
    {
        Scan(Real(), size: 5);
        Assert.Null(Real().Saved(dir));
    }

    [Fact]
    public void The_question_before_a_new_scan_says_what_is_lost()
    {
        var stopped = SavedScan.Loss(new(false, 42.3, "2026-12-03 10:12:44", false));
        Assert.Contains("stopped at 42.3 %, saved 2026-12-03 10:12:44) is deleted", stopped[0]);
        Assert.Contains("Go on from there", stopped[^1]);
        var finished = SavedScan.Loss(new(true, 100, "2026-12-03 10:12:44", true));
        Assert.Contains("finished, saved 2026-12-03 10:12:44) is deleted", finished[0]);
        Assert.DoesNotContain("Go on from there", finished[^1]);
        Assert.All([stopped, finished, SavedScan.Loss(null)], q => Assert.Contains("You cannot get it back.", q[0]));
    }

    // ---- what was found

    private static SalvageTree Tree => SalvageTree.Load(Data("found.tree"));

    private static SalvageNode Find(SalvageTree t, string name) => t.ShownFiles().First(f => f.Name == name);

    [Fact]
    public void The_list_is_read_all_ticked()
    {
        var t = Tree;
        Assert.Equal((30L, 18L, 8L, 2L, 2L), (t.Count(null), t.Count(FileKind.Pictures), t.Count(FileKind.Documents), t.Count(FileKind.Video), t.Count(FileKind.Other)));
        Assert.Equal((30L, 3), (t.Ticked, t.LostFolders));
        Assert.Equal(30, t.Selection.Count);
        Assert.Equal(["Documents", "Photos", "Lost folder 1", "Lost folder 2", "Lost folder 10", "gone.txt", "readme.txt", "setup.exe"], t.ShownKids(t.Root).Select(n => n.Name));
        Assert.True(Find(t, "gone.txt").NameOnly);
        Assert.Equal("30 of 30 files ticked, 158 MB", t.TickedLine);
    }

    [Fact]
    public void Ticks_go_up_and_down_the_tree()
    {
        var t = Tree;
        var photos = t.Root.Kids.Single(k => k.Name == "Photos");
        t.Tick(photos, false);
        Assert.False(t.Checked(photos));
        Assert.Equal(16, t.Ticked);
        t.Tick(Find(t, "clip.mp4"), true);
        Assert.False(t.Checked(photos));
        Assert.Equal(17, t.Ticked);
        t.Tick(photos, true);
        Assert.True(t.Checked(photos) && t.Checked(t.Root));
        t.Tick(t.Root, false);
        Assert.Equal((0L, 0L, 0), (t.Ticked, t.TickedBytes, t.Selection.Count));
    }

    [Fact]
    public void A_filter_restores_only_what_is_shown()
    {
        var t = Tree;
        t.Filter = FileKind.Pictures;
        Assert.Equal(18, t.Selection.Count);
        Assert.Equal("18 of 18 files ticked, 52 MB  (pictures only; Restore in 4 takes only what is shown)", t.TickedLine);
        Assert.DoesNotContain(t.ShownKids(t.Root), n => n.Name is "Documents" or "Lost folder 2");
        t.Tick(t.Root, false);
        t.Filter = null;
        // What was hidden kept its ticks.
        Assert.Equal(12, t.Ticked);
    }

    [Fact]
    public void The_selection_names_the_partition_and_the_file()
    {
        var f = Write("two.tree", "P\t100\tFirst\t0\t1\t1\t1\t5\nP\t200\tSecond\t0\t1\t1\t1\t5\nN\t100\t7\t\tf\t5\t\tother\t\t\ta\\b.x\nN\t200\t7\t\tf\t5\t\tother\t\t\tc.y\nN\t200\thalf\nN\t200\t7\t\tf\t5\t\tother\t\t\tagain\n");
        var t = SalvageTree.Load(f);
        Assert.Equal(["100\t7", "200\t7"], t.Selection);
        Assert.Equal(["First  (1 files)", "Second  (1 files)"], t.ShownKids(t.Root).Select(t.Text));
    }

    // ---- the worker

    [Fact]
    public void A_disks_size_is_told_and_a_files_is_not()
    {
        Assert.Equal(["-I", "w.py", "scan", @"\\.\PhysicalDrive91", "--size", "68719476736", "--sector", "512", "--state", "s"], SalvageJob.Arguments("w.py", "scan", Real(), ["--state", "s"]));
        var p = SalvagePatient.OfFile(Write("my image.img", "x"), 100);
        Assert.Equal(["-I", "w.py", "probe", p.Source], SalvageJob.Arguments("w.py", "probe", p, []));
        Assert.Equal(("my_image", "image-my_image.img-1"), (p.ShortName, p.Id));
    }

    [Fact]
    public void A_probe_says_where_to_look()
    {
        var p = SalvageProbe.Parse(WorkerStatus.Parse(File.ReadAllText(Data("probe.json")))!.Result!.Value.GetRawText());
        Assert.True(p.HasNtfs);
        Assert.Equal(3, p.Main!.Number);
        Assert.Equal(["Partition 1: FAT32, 100 MB (EFI system)", "Partition 2: no file system this tool knows, 16 MB (Microsoft reserved)", "Partition 3: NTFS, 931.4 GB"], p.Parts.Select(x => x.Line));
        var stick = SalvageProbe.Parse(Pretend.Single(x => x.Disk.Number == 5).Probe);
        Assert.False(stick.HasNtfs);
        Assert.Equal("exFAT", stick.Main!.Fs);
        Assert.Null(SalvageProbe.Parse("""{"partitions":[{"number":1,"size":5,"type":"Microsoft reserved","fs":""},{"number":2,"size":5,"type":"","fs":"empty"}]}""").Main);
        Assert.NotEqual("", SalvageProbe.Parse("{}").Error);
    }

    [Fact]
    public void What_the_worker_says_is_read()
    {
        var s = WorkerStatus.Read(Data("running.json"))!;
        Assert.Equal(("running", "scan", 41.99, 2110.4, "215 000 of 512 000 MB read"), (s.State, s.Phase, s.Pct, s.Left, s.Message));
        Assert.Null(s.Scan);
        Assert.Equal((2, new ScanResult(559, 1, 2.1)), (WorkerStatus.Read(Data("scan.json"))!.BadBlocks, WorkerStatus.Read(Data("scan.json"))!.Scan));
        var r = WorkerStatus.Read(Data("restore.json"))!.Restore!;
        Assert.Equal((559, 93068918.0, false, 1, @"E:\recovered\Disk1\recovery-report.txt"), (r.Restored, r.Bytes, r.Stopped, r.Damaged, r.Report));
        Assert.Equal((@"Lost folder 7\compressed-notes.txt", "NTFS-compressed (Ianitor cannot unpack these files yet)"), Assert.Single(r.Failed));
        Assert.Null(WorkerStatus.Parse("{\"state\": \"run"));
        Assert.Null(WorkerStatus.Parse("{}"));
        Assert.Null(WorkerStatus.Read(Path.Combine(dir, "none")));
    }

    /// <summary>In Python's place: gives a recorded answer (the "worker") as its status.</summary>
    private SalvageTools Stub(string answer) => new(Write("stub.cmd", "@echo off\r\nset A=%~2\r\n:next\r\nif \"%~1\"==\"\" exit /b 0\r\nif \"%~1\"==\"--status\" (\r\n if exist \"%A%\" copy /y \"%A%\" \"%~2\" >nul\r\n exit /b 0\r\n)\r\nshift\r\ngoto next\r\n"), answer);

    private WorkerStatus Run(string answer)
    {
        var job = new SalvageJob(Stub(answer), "scan", SalvagePatient.OfFile(Write("a.img", "x"), 100), ["--state", "s"], Path.Combine(dir, "work"));
        for (var i = 0; i < 100; i++)
        {
            if (job.Ended() is { } s) return s;
            Thread.Sleep(100);
        }
        throw new TimeoutException();
    }

    [Fact]
    public void A_run_gives_its_answer()
    {
        Assert.Equal(559, Run(Data("scan.json")).Scan!.Files);
        Assert.Equal("Cannot open the disk", Run(Data("failed.json")).Message);
    }

    [Theory]
    [InlineData("none.json")]
    [InlineData("running.json")]
    public void A_worker_that_dies_has_failed(string answer)
    {
        var s = Run(Data(answer));
        Assert.Equal("failed", s.State);
        Assert.StartsWith("The worker stopped without an answer. Its log: ", s.Message);
    }

    [Fact]
    public void A_probe_gives_its_answer_or_why_not()
    {
        SalvageProbe Probe(string answer) => SalvageJob.Probe(Stub(answer), SalvagePatient.OfFile(Write("a.img", "x"), 100), Path.Combine(dir, "work"));
        Assert.Equal(3, Probe(Data("probe.json")).Parts.Count);
        Assert.Equal("The disk could not be read: Cannot open the disk", Probe(Data("failed.json")).Error);
        Assert.Equal("The disk could not be read: unknown", Probe(Data("none.json")).Error);
        Assert.StartsWith("The disk could not be read: ", SalvageJob.Probe(new(Path.Combine(dir, "no.exe"), "w"), Real(), dir).Error);
    }

    [Theory]
    [InlineData(null, "working out the time left")]
    [InlineData(59.0, "less than a minute left")]
    [InlineData(2110.0, "about 36 min left")]
    [InlineData(7500.0, "about 2 h 5 min left")]
    public void Time_left(double? seconds, string said) => Assert.Equal(said, SalvageJob.LeftText(seconds));

    [Theory]
    [InlineData(42.4, "0:42")]
    [InlineData(3849, "1:04:09")]
    [InlineData(-3, "0:00")]
    public void Durations(double seconds, string said) => Assert.Equal(said, SalvageJob.Duration(seconds));

    // ---- the programs it drives

    [Fact]
    public void A_missing_program_is_missing()
    {
        var t = new SalvageTools(root: dir, stick: dir, path: "");
        Assert.Equal(("", "", false), (t.Python, t.Worker, t.Engine));
        Assert.Contains(@"tools\recuperabit", SalvageTools.NoEngine);
        Write(@"tools\recuperabit\ianitor_unformat.py");
        Assert.False(t.Engine);
        Write(@"store\Microsoft\WindowsApps\python.exe");
        Assert.Equal("", new SalvageTools(root: dir, stick: "", path: Path.Combine(dir, @"store\Microsoft\WindowsApps")).Python);
        var p = Write(@"py\python.exe");
        Assert.Equal(p, new SalvageTools(root: dir, stick: "", path: $"\"{Path.Combine(dir, "py")}\"").Python);
        var own = Write(@"tools\python\python.exe");
        Assert.Equal(own, new SalvageTools(root: dir, stick: "", path: Path.Combine(dir, "py")).Python);
        Assert.True(t.Engine);
        var photo = Write(@"tools\photorec\photorec_win.exe");
        Assert.Equal(photo, t.PhotoRec);
    }

    [Fact]
    public void The_stick_has_them_too()
    {
        var py = Write(@"s\ianitorpe\peroxide\engine\python.exe");
        var worker = Write(@"s\ianitorpe\recuperabit\ianitor_unformat.py");
        var t = new SalvageTools(root: Path.Combine(dir, "none"), stick: Path.Combine(dir, "s"), path: "");
        Assert.Equal((py, worker), (t.Python, t.Worker));
    }

    // ---- PhotoRec

    [Fact]
    public void PhotoRecs_command_is_the_originals()
    {
        Assert.Equal("2,options,keep_corrupted_file_no,fileopt,everything,disable,jpg,enable,png,enable,gif,enable,bmp,enable,tif,enable,psd,enable,pdf,enable,doc,enable,zip,enable,txt,enable,mov,enable,mkv,enable,riff,enable,asf,enable,mpg,enable,wholespace,search", SalvagePhotoRec.Command(2));
        Assert.StartsWith("255,options,", SalvagePhotoRec.Command(0));
    }

    [Fact]
    public void PhotoRecs_status_line_is_read_whole_or_not_at_all()
    {
        Assert.Equal(new PhotoRecStatus("running", "main", 1, 500, 1000, 7), PhotoRecStatus.Parse("PHOTOREC-STATUS 1 state=running phase=main pass=1 sector=500 total=1000 files=7 elapsed=12 dest=/c/x y/rec\n"));
        Assert.Null(PhotoRecStatus.Parse("PHOTOREC-STATUS 1 state=running phase=main pass=1 sector=500 total=1000 files=7 elapsed=12 dest=/c/x"));
        Assert.Null(PhotoRecStatus.Parse("PHOTOREC-STATUS 1 state=running phase=ma"));
        Assert.Null(PhotoRecStatus.Parse(""));
    }

    [Theory]
    [InlineData("JPG", FileKind.Pictures)]
    [InlineData(".cr2", FileKind.Pictures)]
    [InlineData(".docx", FileKind.Documents)]
    [InlineData(".txt", FileKind.Documents)]
    [InlineData(".mp4", FileKind.Video)]
    [InlineData(".exe", FileKind.Other)]
    [InlineData(".zip", FileKind.Other)]
    public void Kinds_by_extension(string extension, FileKind kind) => Assert.Equal(kind, SalvagePhotoRec.KindOf(extension));

    private SalvagePhotoRec Dig(params string[] files)
    {
        foreach (var f in files) Write(Path.Combine("out", f), "12345");
        Directory.CreateDirectory(Path.Combine(dir, "out"));
        return new(Path.Combine(dir, "out"), dir);
    }

    [Fact]
    public void PhotoRecs_own_files_are_not_counted()
    {
        Dig(@"rec.1\f1.jpg", @"rec.2\f2.docx", @"rec.2\report.xml", @"rec.1\photorec.ses", "photorec.log", @"other\f3.jpg");
        Assert.Equal(["f1.jpg", "f2.docx"], SalvagePhotoRec.FilesIn(Path.Combine(dir, "out")).Select(f => f.Name).Order());
        Assert.Empty(SalvagePhotoRec.FilesIn(Path.Combine(dir, "none")));
    }

    [Fact]
    public void Without_its_status_the_folder_must_stay_still_for_three_looks()
    {
        var j = Dig(@"rec.1\f1.jpg");
        Assert.False(j.Update());
        Assert.False(j.Update());
        Write(@"out\rec.1\f2.jpg", "1");
        Assert.False(j.Update());
        Assert.False(j.Update() || j.Update());
        Assert.True(j.Waiting && j.Update());
        Assert.Equal((2, false), (j.Found, j.Patched));
        Assert.Equal((2, 6.0, 2), (j.Result().Total, j.Result().Bytes, j.Result().Kinds[FileKind.Pictures]));
    }

    [Theory]
    [InlineData("done", false, false, "")]
    [InlineData("stopped", true, false, "")]
    [InlineData("nospace", false, true, "")]
    [InlineData("noaccess", false, false, "PhotoRec could not write in")]
    [InlineData("running", false, false, "PhotoRec ended before it was finished")]
    public void Its_last_word_ends_the_run(string state, bool stopped, bool full, string error)
    {
        Write("photorec-status.txt", $"PHOTOREC-STATUS 1 state={state} phase=end pass=1 sector=250 total=1000 files=3 elapsed=5 dest=x\n");
        var j = Dig();
        // One that dies has no last word: its folder must stay still.
        for (var i = 0; i < 3 && state == "running"; i++) Assert.False(j.Update());
        Assert.True(j.Update());
        var r = j.Result();
        Assert.Equal((3, true, stopped, full), (j.Found, j.Patched, r.Stopped, r.Full));
        Assert.StartsWith(error, r.Error);
        Assert.Equal(25, j.Progress()!.Value.Pct);
    }

    [Theory]
    [InlineData("Syntax error in command line", "PhotoRec did not accept its settings")]
    [InlineData("Unable to open file or device x", "PhotoRec could not open the disk")]
    [InlineData("No harddisk found", "PhotoRec could not open the disk")]
    [InlineData("Pass 1", "PhotoRec ended before it was finished")]
    public void Its_log_tells_what_went_wrong(string log, string error)
    {
        var j = Dig();
        Write(@"out\photorec.log", log);
        Assert.StartsWith(error, j.Result().Error);
    }

    [Fact]
    public void Another_build_says_full_in_its_log()
    {
        var j = Dig();
        Write(@"out\photorec.log", "Cannot create file x: No space left on device");
        Assert.True(j.Result().Full);
        Write(@"out\photorec.log", "PhotoRec exited normally.");
        Assert.Equal("", j.Result().Error);
    }

    /// <summary>The real worker on the real Python, where the tools are (see EffigiKindsTests.cs).</summary>
    private string Python(string script, params string[] args)
    {
        var exe = Path.Combine(EffigiTests.tools, @"python\python.exe");
        if (!File.Exists(exe)) { Assert.Null(EffigiTests.named); return ""; }
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, ["-I", "-B", Write("test.py", script), Path.Combine(EffigiTests.tools, "recuperabit"), .. args]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var err = p.StandardError.ReadToEndAsync();
        var said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err.Result);
        return said;
    }

    [Fact]
    public void With_the_programs_a_restored_file_with_unreadable_parts_is_called_damaged()
    {
        File.WriteAllBytes(Path.Combine(dir, "disk.img"), Enumerable.Repeat((byte)7, 32768).ToArray());
        Write("select.txt", "0\t1\n0\t2\n");
        // Two files of 12 KB, one after the other; the second one's middle block cannot be read.
        var said = Python("""
            import json, os, sys
            from types import SimpleNamespace as Any
            sys.path.insert(0, sys.argv[1])
            import ianitor_unformat as w
            os.chdir(sys.argv[2])
            class Raw:
                def __init__(self, f): self.f = f
                def seek(self, *a): return self.f.seek(*a)
                def read(self, n):
                    if self.f.tell() <= 16384 < self.f.tell() + n: raise OSError("CRC")
                    return self.f.read(n)
                def close(self): self.f.close()
            src = w.AlignedSource("disk.img")
            src.raw = Raw(src.raw)
            class File:
                parent, size, is_directory = None, 12288, False
                def __init__(self, index, name): self.index, self.name = index, name
                def get_mac(self): return None, None, None
                def get_content(self, part):
                    for i in range(3):
                        src.seek(12288 * (self.index - 1) + 4096 * i)
                        yield src.read(4096)
            files = {1: File(1, "good.txt"), 2: File(2, "bad.txt")}
            part = Any(offset=0, root_id=5, lost=Any(index=-1, children=[]), get=files.get)
            w.load_state = lambda path: {"done": True}
            w.new_scanner = lambda *a: None
            w.get_parts = lambda *a: {0: part}
            out = w.Out("status.json")
            w.cmd_restore(src, out, "", "select.txt", "out", "report.txt")
            """, dir);
        if (said.Length == 0) return;
        var s = WorkerStatus.Read(Path.Combine(dir, "status.json"))!;
        Assert.Equal(("done", 2, 1), (s.State, s.Restore!.Restored, s.Restore.Damaged));
        Assert.Contains("RESTORED BUT MAY BE DAMAGED (1):\r\n  bad.txt: parts could not be read", File.ReadAllText(Path.Combine(dir, "report.txt")));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "4096")]
    public void With_the_programs_a_disk_with_4096_byte_sectors_shows_its_partitions_and_is_not_scanned(bool gpt, string told)
    {
        var b = new byte[1 << 20];
        (b[510], b[511], b[450]) = (0x55, 0xAA, (byte)(gpt ? 0xEE : 7));
        (b[454], b[458]) = (64, 100);
        "EFI PART"u8.CopyTo(b.AsSpan(4096));
        (b[4096 + 72], b[4096 + 80], b[4096 + 84]) = (2, 4, 128);
        (b[8192], b[8192 + 32], b[8192 + 40]) = (1, 64, 163);
        if (!gpt) b.AsSpan(4096, 8192).Clear();
        "NTFS    "u8.CopyTo(b.AsSpan(64 * 4096 + 3));
        File.WriteAllBytes(Path.Combine(dir, "disk.img"), b);
        var said = Python("""
            import json, sys
            sys.path.insert(0, sys.argv[1])
            import ianitor_unformat as w
            print(json.dumps(w.probe(w.AlignedSource(sys.argv[2]), int(sys.argv[3] or 512))))
            """, Path.Combine(dir, "disk.img"), told);
        if (said.Length == 0) return;
        var probe = SalvageProbe.Parse(said);
        Assert.Equal((64L * 4096, 100L * 4096, "NTFS"), Assert.Single(probe.Parts) is var p ? (p.Offset, p.Size, p.Fs) : default);
        Assert.StartsWith("This disk has 4096-byte sectors", Real().Gate(true, probe, true, true));
    }

    [Fact]
    public void A_picture_never_runs_anything() => Assert.Equal((2, 37, false), (SalvagePhotoRec.Sample(2, 37).Part, SalvagePhotoRec.Sample(2, 37).Found, SalvagePhotoRec.Sample(2, 37).Stopped));

    [Fact]
    public void Files_of_nothing_but_zeros_are_counted()
    {
        Write(@"zeros\a\empty.txt");
        Write(@"zeros\a\words.txt", "words");
        Write(@"zeros\one.bin", "\0");
        Write(@"zeros\a\long.bin", new string('\0', 200_000));
        Write(@"zeros\a\ends.bin", new string('\0', 200_000) + "x");
        Assert.Equal(2, RestoreResult.Zeros(Path.Combine(dir, "zeros")));
        Assert.Equal(0, RestoreResult.Zeros(Path.Combine(dir, "not here")));
    }
}
