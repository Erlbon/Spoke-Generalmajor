using System.Security.Cryptography;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>Litmus on files that act like fake sticks. No real drive is ever opened.</summary>
public sealed class LitmusTests : IDisposable
{
    private const int MB = 1 << 20;
    private readonly string dir = Directory.CreateTempSubdirectory("generalmajor-litmus-test").FullName;
    private readonly FakeStorage fake = new(Path.Combine(AppContext.BaseDirectory, "data", "litmus", "drives.json"));

    public LitmusTests() => Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    /// <summary>A file of random bytes, so that "the files stay" can be told byte for byte.</summary>
    private string Filled(string name, int bytes)
    {
        var p = Path.Combine(dir, name);
        var b = new byte[bytes];
        new Random(7).NextBytes(b);
        File.WriteAllBytes(p, b);
        return p;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static Disk Stick_ => new()
    {
        Number = 43, Name = "Pretend stick", Size = 1L << 30, Style = "MBR", BusType = "USB", UniqueId = "LITMUS-43", Serial = "4C5300012309",
        Partitions = [new() { Number = 1, Letter = "Q", Offset = 1 << 20, Size = (1L << 30) - (1 << 20), FileSystem = "FAT32" }],
    };

    private static LitmusDrive Drive(Disk d) => new(d, Litmus.VolumeLetter(d), -1, -1, []);

    // ---- the quick probe

    [Theory]
    [InlineData(16L * MB, 16, 0, 0, "real", 16, "")]
    [InlineData(2048L * MB, 8, 8, 0, "fake", 8, "wrap")]
    [InlineData(1024L * MB, 12, 0, 0, "fake", 12, "drop")]
    [InlineData(512L * MB, 10, 16, 0, "fake", 10, "wrap")]
    [InlineData(1024L * MB, 6, 0, 64, "fake", 6, "drop")]
    [InlineData(2000398934016L, 8, 8, 0, "fake", 8, "wrap")]
    public void The_probe_finds_the_real_size_and_the_files_stay(long claimed, int real, int module, int cache, string verdict, int want, string kind)
    {
        var f = Filled("probe.bin", real * MB);
        var before = Hash(f);
        var journal = Path.Combine(dir, "probe.journal");
        LitmusProbeResult r;
        using (var d = new LitmusFileDevice(new(f, real * (long)MB, module * (long)MB, cache), claimed)) r = LitmusProbe.Run(d, journal);
        Assert.Equal((verdict, want * (long)MB, kind), (r.Verdict, r.Real, r.Kind));
        Assert.True(r.Restored, r.RestoreNote);
        Assert.False(File.Exists(journal));
        Assert.Equal(before, Hash(f));
        Assert.InRange(r.Tests, 1, 119);
    }

    [Fact]
    public void A_drive_that_keeps_nothing_is_broken()
    {
        using var d = new LitmusFileDevice(new(Filled("broken.bin", 32 << 10), 32 << 10), 64 * MB);
        var r = LitmusProbe.Run(d);
        Assert.Equal("broken", r.Verdict);
        Assert.StartsWith("Put back", r.RestoreNote);
    }

    [Fact]
    public void A_probe_whose_blocks_did_not_go_back_says_so()
    {
        var r = new LitmusProbeResult { Verdict = "real", Restored = false, RestoreNote = "Put back 60 saved blocks; 2 did not read back the same." };
        Assert.Contains("not all put back", LitmusReport.Verdict(r, null));
        r.Restored = true;
        Assert.DoesNotContain("WARNING", LitmusReport.Verdict(r, null));
    }

    [Fact]
    public void A_drive_too_small_to_probe_is_not_written()
    {
        var f = Filled("small.bin", 2 * MB);
        using var d = new Watched(new LitmusFileDevice(new(f, 2 * MB), 2 * MB));
        Assert.Equal("error", LitmusProbe.Run(d).Verdict);
        Assert.Equal(0, d.Writes);
    }

    /// <summary>A drive that is looked at as it is written: it can lose a place, or go away.</summary>
    private sealed class Watched(ILitmusDevice inner, Action<long, int>? onWrite = null) : ILitmusDevice
    {
        public int Writes { get; private set; }
        public int GoneAfter { get; set; } = int.MaxValue;
        public (long From, long To) Dead { get; set; }
        public long Length => inner.Length;

        public void Read(long at, Span<byte> into)
        {
            if (Writes >= GoneAfter) throw new IOException("The device is not ready.");
            inner.Read(at, into);
            if (at >= Dead.From && at < Dead.To) into.Clear();
        }

        public void Write(long at, ReadOnlySpan<byte> data)
        {
            if (Writes >= GoneAfter) throw new IOException("The device is not ready.");
            onWrite?.Invoke(at, data.Length);
            Writes++;
            inner.Write(at, data);
        }

        public void Flush() => inner.Flush();
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void Nothing_is_written_over_before_it_is_in_the_journal()
    {
        var f = Filled("saved.bin", 16 * MB);
        var journal = Path.Combine(dir, "saved.journal");
        var saved = new List<(long At, int Count)>();
        void Look(long at, int count)
        {
            if (!saved.Contains((at, count)))
            {
                using var s = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var copy = Path.Combine(dir, "copy.journal");
                using (var c = File.Create(copy)) s.CopyTo(c);
                saved = LitmusJournal.Read(copy).Items.Select(i => (i.At, i.Data.Length)).ToList();
            }
            Assert.Contains((at, count), saved);
        }
        using var d = new Watched(new LitmusFileDevice(new(f, 16 * MB), 16 * MB), Look);
        Assert.Equal("real", LitmusProbe.Run(d, journal).Verdict);
        Assert.True(d.Writes > 40);
    }

    [Fact]
    public void A_bad_place_in_the_middle_is_damage()
    {
        using var d = new Watched(new LitmusFileDevice(new(Filled("middle.bin", 16 * MB), 16 * MB), 16 * MB)) { Dead = (5 * MB, 7 * MB) };
        var r = LitmusProbe.Run(d);
        Assert.Equal("damaged", r.Verdict);
        Assert.InRange(r.BadAt, 5 * MB, 7 * MB);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(9)]
    [InlineData(30)]
    public void A_drive_pulled_out_leaves_the_journal_that_brings_everything_back(int after)
    {
        var f = Filled("pulled.bin", 16 * MB);
        var before = Hash(f);
        var journal = Path.Combine(dir, "pulled.journal");
        using (var d = new Watched(new LitmusFileDevice(new(f, 16 * MB), 16 * MB)) { GoneAfter = after })
        {
            var r = LitmusProbe.Run(d, journal);
            Assert.Equal("error", r.Verdict);
            Assert.False(r.Restored);
            Assert.StartsWith("Putting the saved blocks back failed", r.RestoreNote);
        }
        Assert.NotEqual(before, Hash(f));
        using (var d = new LitmusFileDevice(new(f, 16 * MB), 16 * MB)) Assert.Equal(0, LitmusJournal.Restore(d, LitmusJournal.Read(journal).Items).Mismatch);
        Assert.Equal(before, Hash(f));
    }

    [Fact]
    public void A_journal_is_never_written_over()
    {
        var path = Path.Combine(dir, "only.journal");
        using (var j = new LitmusJournal(path, 64 * MB)) j.Add(4096, new byte[4096]);
        Assert.ThrowsAny<IOException>(() => new LitmusJournal(path, 64 * MB));
        Assert.Single(LitmusJournal.Read(path).Items);
    }

    [Fact]
    public void A_cut_off_journal_keeps_its_whole_records()
    {
        var path = Path.Combine(dir, "torn.journal");
        using (var j = new LitmusJournal(path, 8 * MB))
            foreach (var at in new[] { 65536, MB, 65536 }) j.Add(at, new byte[4096]);
        var whole = LitmusJournal.Read(path);
        Assert.Equal((8L * MB, 3, false), (whole.Claimed, whole.Items.Count, whole.Torn));
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^100]);
        var torn = LitmusJournal.Read(path);
        Assert.Equal((2, true), (torn.Items.Count, torn.Torn));
        File.WriteAllText(path, "something else altogether");
        Assert.Throws<InvalidDataException>(() => LitmusJournal.Read(path));
    }

    [Fact]
    public void The_journal_is_in_Ianitors_own_format()
    {
        var path = Path.Combine(dir, "format.journal");
        using (var j = new LitmusJournal(path, 0x0102)) j.Add(0x1000, [1, 2, 3]);
        Assert.Equal([.. "IANFCJ01"u8, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0x10, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 1, 2, 3], File.ReadAllBytes(path));
    }

    // ---- the fill test

    private LitmusFillResult Fill(int claimed, int real, int module = 0, int chunk = MB, int file = 8 * MB, Action<LitmusFillProgress>? progress = null, CancellationToken stop = default)
    {
        using var store = new LitmusPretendStore(new LitmusFileDevice(new(Filled("fill.bin", real), real, module), claimed));
        return LitmusFill.Run(store, file, chunk, 2 * MB, progress: progress, stop: stop);
    }

    [Fact]
    public void A_good_drive_is_filled_and_read_back()
    {
        var r = Fill(24 * MB, 24 * MB);
        Assert.Equal(("good", true, 21L * MB, 21L * MB, 3), (r.Verdict, r.FullRead, r.Good, r.Total, r.Files));
    }

    [Fact]
    public void A_drive_that_wraps_is_found_while_it_is_filled()
    {
        var said = 0;
        var r = Fill(128 * MB, 16 * MB, 16 * MB, progress: _ => said++);
        Assert.Equal(("bad", false), (r.Verdict, r.FullRead));
        Assert.InRange(r.Written, 1, 32 * MB);
        Assert.True(r.OverFrom >= 0);
        Assert.InRange(r.FirstBad, 0, 16 * MB);
        Assert.True(said > 0);
    }

    [Theory]
    [InlineData(MB, 11 * MB, 11 * MB)]
    [InlineData(64 << 10, 11 * MB, 11 * MB + 8 * MB / 15 + (64 << 10))]
    public void A_drive_that_loses_data_is_found_while_it_is_filled(int chunk, int from, int to)
    {
        var r = Fill(64 * MB, 12 * MB, chunk: chunk);
        Assert.Equal(("bad", false), (r.Verdict, r.FullRead));
        Assert.InRange(r.FirstBad, from, to);
    }

    [Fact]
    public void A_full_drive_is_not_filled() => Assert.Equal(("nospace", 0L), Fill(3 * MB, 3 * MB) is var r ? (r.Verdict, r.Written) : default);

    [Fact]
    public void Stop_stops_it()
    {
        using var stop = new CancellationTokenSource();
        var r = Fill(32 * MB, 32 * MB, file: 4 * MB, progress: p => { if (p.Done >= 8 * MB) stop.Cancel(); }, stop: stop.Token);
        Assert.Equal(("stopped", 2), (r.Verdict, r.Files));
        using var late = new CancellationTokenSource();
        Assert.Equal("stopped", Fill(16 * MB, 16 * MB, progress: p => { if (!p.Writing) late.Cancel(); }, file: 4 * MB, stop: late.Token).Verdict);
    }

    [Fact]
    public void Real_test_files_are_written_read_and_taken_away()
    {
        var folder = Path.Combine(dir, "IanitorFakeCheck");
        using (var store = new LitmusFolderStore(dir))
        {
            Assert.Equal(folder, store.Folder);
            var r = LitmusFill.Run(store, 2 * MB, MB, 0, 5 * MB);
            Assert.Equal(("good", 5L * MB, 3, 3), (r.Verdict, r.Good, r.Files, r.Removed));
            Assert.True(r is { WriteMBs: > 0, ReadMBs: > 0 });
        }
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_fill_test_that_breaks_off_says_why()
    {
        using var store = new LitmusPretendStore(new Watched(new LitmusFileDevice(new(Filled("gone.bin", 24 * MB), 24 * MB), 24 * MB)) { GoneAfter = 3 });
        var r = LitmusFill.Run(store, 8 * MB, MB, 2 * MB);
        Assert.Equal("error", r.Verdict);
        Assert.Contains("stopped on an error (The device is not ready)", LitmusReport.Verdict(Probed("real", Stick_), r));
    }

    [Fact]
    public void Test_files_that_stay_are_told()
    {
        using var store = new LitmusFolderStore(dir);
        FileStream? held = null;
        var r = LitmusFill.Run(store, MB, MB, 0, MB, p => held ??= p.Writing ? null : new(Path.Combine(store.Folder, "0001.fc"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        held!.Dispose();
        Assert.Equal("good", r.Verdict);
        Assert.Contains("test files are still in " + store.Folder, r.NotRemoved);
        Assert.Equal(1, store.Remove());
    }

    [Fact]
    public void Only_its_own_files_are_taken_away()
    {
        var folder = Path.Combine(dir, "IanitorFakeCheck");
        Directory.CreateDirectory(folder);
        var mine = Path.Combine(folder, "holiday.jpg");
        File.WriteAllText(mine, "a picture");
        using (var store = new LitmusFolderStore(dir)) LitmusFill.Run(store, MB, MB, 0, MB);
        Assert.Equal([mine], Directory.GetFiles(folder));
    }

    // ---- the test data

    [Fact]
    public void Every_block_names_its_own_place()
    {
        using var p = new LitmusPattern();
        var (a, b) = (p.Bytes(8192, 8192), p.Bytes(16384, 8192));
        Assert.Equal(a, p.Bytes(8192, 8192));
        Assert.NotEqual(a, b);
        Assert.Equal((8192, 12288), (p.Stamp(a), p.Stamp(a.AsSpan(4096))));
        Assert.Equal(new(0, 8192, 0, 8192, 16384), p.Measure(b, a, 8192));
        Assert.Equal(new(0, 0, 8192, 8192, -1), p.Measure(new byte[8192], a, 8192));
        Assert.Equal(new(4096, 0, 4096, 12288, -1), p.Measure([.. a[..4096], .. new byte[4096]], a, 8192));
        using var other = new LitmusPattern();
        Assert.Equal(-1, other.Stamp(a));
    }

    // ---- which drives

    [Theory]
    [InlineData("USB", true, "", true)]
    [InlineData("SD", true, "", true)]
    [InlineData("MMC", true, "", true)]
    [InlineData("File Backed Virtual", false, "", true)]
    [InlineData("USB", false, "", false)]
    [InlineData("SD", false, "", false)]
    [InlineData("SATA", true, "", false)]
    [InlineData("NVMe", true, "", false)]
    [InlineData("Unknown", true, "", false)]
    [InlineData("", true, "", false)]
    [InlineData("Virtual", true, "", false)]
    [InlineData("USB", true, "stick", false)]
    [InlineData("USB", true, "source", false)]
    [InlineData("USB", true, "running", false)]
    public void Only_USB_and_SD_drives_that_nothing_needs_may_be_tested(string bus, bool pe, string where, bool may) => Assert.Equal(may, Litmus.Refusals(Stick_ with { BusType = bus }, where, pe).Count == 0);

    [Fact]
    public void Every_refusal_has_its_words_and_the_strongest_is_first()
    {
        static string One(Disk d, string where = "", bool pe = true, string unread = "") => Assert.Single(Litmus.Refusals(d, where, pe, unread));
        Assert.Equal("This is the IanitorPE stick.", One(Stick_, "stick"));
        Assert.Equal("IanitorPE was started from this disk.", One(Stick_, "source"));
        Assert.Equal("This disk holds the running IanitorPE (X:).", One(Stick_, "running"));
        Assert.Equal("This is the disk the running Windows started from.", One(Stick_ with { IsBoot = true }));
        Assert.Equal("This is the disk the running Windows started from.", One(Stick_ with { IsSystem = true }));
        Assert.Equal("Outside IanitorPE only virtual test disks (VHD/VHDX) can be tested.", One(Stick_, pe: false));
        Assert.Equal("No media in this drive.", One(Stick_ with { Size = 0 }));
        Assert.StartsWith("This is an internal disk (SATA).", One(Stick_ with { BusType = "SATA" }));
        Assert.StartsWith("This drive is write-protected", One(Stick_ with { IsReadOnly = true }));
        Assert.StartsWith("Its partitions could not be read (oops), so Litmus cannot tell", One(Stick_, unread: "oops."));
        var all = Litmus.Refusals(Stick_ with { BusType = "NVMe", IsSystem = true, IsReadOnly = true, Size = 0 }, "stick", false, "oops");
        Assert.Equal(7, all.Count);
        Assert.Equal("This is the IanitorPE stick.", all[0]);
    }

    [Fact]
    public void Pretend_drives_internal_disks_are_not_in_the_list_and_the_stick_is_refused()
    {
        var all = Litmus.Drives(fake, true);
        Assert.Equal([1, 3, 4, 5, 6], all.Select(d => d.Number));
        Assert.Equal("This is the IanitorPE stick.", Assert.Single(all[0].Refuse));
        Assert.All(all.Skip(1), d => Assert.Empty(d.Refuse));
        Assert.Equal(("F", 1998800000000, 1500000000), (all[1].Letter, all[1].Free, all[1].Used));
        Assert.Null(all[2].Pretend);
        Assert.Equal((50331648, 0, 32), all[4].Pretend is { } p ? (p.Real, p.Module, p.CacheBlocks) : default);
        Assert.All(Litmus.Drives(fake, false).Skip(1), d => Assert.StartsWith("Outside IanitorPE", Assert.Single(d.Refuse)));
    }

    [Fact]
    public void Two_looks_that_disagree_refuse()
    {
        LitmusDiskMap Map(int parts, string error = "") => new(error, new Dictionary<int, int> { [43] = parts }, new Dictionary<string, int>());
        Assert.Equal("", Map(1).Unread(Stick_));
        Assert.Equal("", Map(0).Unread(Stick_ with { Partitions = [] }));
        Assert.NotEqual("", Map(1).Unread(Stick_ with { Partitions = [] }));
        Assert.NotEqual("", Map(2).Unread(Stick_));
        Assert.NotEqual("", Map(1).Unread(Stick_ with { Number = 44 }));
        Assert.Equal("no answer", Map(1, "no answer").Unread(Stick_));
    }

    [Fact]
    public void The_fill_test_waits_for_a_probe_that_found_it_real()
    {
        static LitmusProbeResult P(string v) => new() { Verdict = v };
        var d = Drive(Stick_);
        Assert.Equal("", Litmus.FillGate(d, P("real")));
        Assert.StartsWith("Run the quick probe first", Litmus.FillGate(d, null));
        foreach (var v in new[] { "fake", "damaged", "broken", "error", "" }) Assert.StartsWith("Not on this drive", Litmus.FillGate(d, P(v)));
        Assert.StartsWith("This drive has no volume", Litmus.FillGate(d with { Letter = "" }, P("real")));
        Assert.Equal("This drive cannot be tested.", Litmus.FillGate(d with { Refuse = ["no"] }, P("real")));
        Assert.Equal("This drive cannot be tested.", Litmus.FillGate(null, P("real")));
    }

    [Fact]
    public void The_fill_test_uses_the_largest_volume_with_a_letter() =>
        Assert.Equal("G", Litmus.VolumeLetter(Stick_ with { Partitions = [new() { Letter = "F", Size = 100 }, new() { Letter = "G", Size = 3000 }, new() { Size = 9000 }] }));

    // ---- the job: every check again, right before anything is written

    /// <summary>Counts what reaches a drive. A drive it opens is a file.</summary>
    private sealed class Hands(string file, long real) : ILitmusHands
    {
        public readonly List<string> Did = [];
        public string Script = "", LockRefusal = "", Said = "DiskPart successfully formatted the volume.";
        public int Code;
        public Func<ILitmusDevice, ILitmusDevice> Wrap = d => d;
        public Action? OnOpen;
        public bool Pretend => false;

        private sealed class Held(Hands h) : IDisposable { public void Dispose() => h.Did.Add("unlock"); }

        public IDisposable Lock(Disk disk)
        {
            if (LockRefusal.Length > 0) throw new LitmusRefusal(LockRefusal);
            Did.Add("lock");
            return new Held(this);
        }

        public ILitmusDevice Open(Disk disk)
        {
            Did.Add("open");
            OnOpen?.Invoke();
            return Wrap(new LitmusFileDevice(new(file, real), disk.Size));
        }

        public ILitmusStore Store(Disk disk, string letter)
        {
            Did.Add("store");
            return new LitmusPretendStore(new LitmusFileDevice(new(file, real), disk.Size));
        }

        public (int Code, string Said) Diskpart(string script)
        {
            Did.Add("diskpart");
            Script = script;
            return (Code, Said);
        }
    }

    /// <summary>One real-looking disk. Nothing of it is real, and it refuses every change.</summary>
    private sealed class OneDisk(Disk? now) : IStorage
    {
        public Disk? Now = now;
        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => Now is null ? [] : [Now];
        public string Signature() => "";
        public Disk? Again(int number) => Now?.Number == number ? Now : null;
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long, long)? SupportedSize(int disk, int partition) => null;
        public void Rescan() { }
        public void SetOffline(int disk, bool offline) => throw new NotSupportedException();
        public void SetReadOnly(int disk, bool readOnly) => throw new NotSupportedException();
        public void Initialise(int disk, bool gpt) => throw new NotSupportedException();
        public void NewPartition(int disk, string label = "") => throw new NotSupportedException();
        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => throw new NotSupportedException();
        public void Format(int disk, int partition, string fileSystem, string label) => throw new NotSupportedException();
        public void Resize(int disk, int partition, long size) => throw new NotSupportedException();
        public void SetActive(int disk, int partition) => throw new NotSupportedException();
        public void Delete(int disk, int partition) => throw new NotSupportedException();
    }

    private static LitmusDiskMap Seen(Disk d) => new("", new Dictionary<int, int> { [d.Number] = d.Partitions.Count }, d.Letters.ToDictionary(l => l, _ => d.Number));

    private static LitmusProbeResult Probed(string verdict, Disk d, long real = 64L * MB) => new() { Verdict = verdict, Claimed = d.Size, Real = real };

    private LitmusJob Job(LitmusWork work, LitmusDrive drive, IStorage storage, ILitmusHands hands, bool pe = true, LitmusProbeResult? probe = null, string typed = "012309", LitmusDiskMap? look = null, string journal = "") =>
        new(work, drive, storage, pe, hands)
        {
            Probe = probe ?? Probed(work == LitmusWork.Fix ? "fake" : "real", drive.Disk), JournalPath = journal.Length > 0 ? journal : Path.Combine(dir, "job.journal"), ReportDir = Path.Combine(dir, "reports"),
            LogPath = Path.Combine(dir, "job.log"), Code = "012309", Typed = typed, FileBytes = 4 * MB, Look = look ?? Seen(drive.Disk), RunOn = "Test PC",
        };

    /// <summary>The job is refused, and no drive was touched.</summary>
    private void Refused(string why, LitmusJob job, Hands hands)
    {
        var s = job.Run();
        Assert.Equal("failed", s.State);
        Assert.StartsWith("Nothing was written", s.Message);
        Assert.Contains(why, s.Message);
        Assert.Empty(hands.Did);
        Assert.DoesNotContain(InUse.Notes(Stick_, own: true), n => n.Tool == "fakecheck");
    }

    public static TheoryData<LitmusWork> EveryWork => [LitmusWork.Probe, LitmusWork.Fill, LitmusWork.Fix, LitmusWork.Restore];

    [Theory]
    [MemberData(nameof(EveryWork))]
    public void No_work_is_done_on_a_disk_that_is_refused_or_not_the_same(LitmusWork work)
    {
        var d = Stick_;
        var drive = Drive(d);
        Hands hands = new("", 0);
        void No(string why, Disk? now, bool pe = true, LitmusDiskMap? look = null) => Refused(why, Job(work, drive, new OneDisk(now), hands, pe, look: look), hands);
        No("Disk 43 is no longer there.", null);
        No("is not the drive that was chosen any more", d with { Serial = "ANOTHERSERIAL" });
        No("is not the drive that was chosen any more", d with { Size = d.Size - 512 });
        No("is not the drive that was chosen any more", d with { UniqueId = "another" });
        No("is not the drive that was chosen any more", d with { UniqueId = "" });
        No("the disk the running Windows started from", d with { IsBoot = true });
        No("the disk the running Windows started from", d with { IsSystem = true });
        No("write-protected", d with { IsReadOnly = true });
        No("This is an internal disk (NVMe)", d with { BusType = "NVMe" });
        No("This is an internal disk (SATA)", d with { BusType = "SATA" });
        No("This is an internal disk ()", d with { BusType = "" });
        No("the running IanitorPE (X:)", d with { Partitions = [new() { Number = 1, Letter = "X" }] });
        No("Outside IanitorPE only virtual test disks", d, pe: false);
        No("Its partitions could not be read", d with { Partitions = [] });
        No("Its partitions could not be read (no answer)", d, look: Seen(d) with { Error = "no answer" });
        No("Its partitions could not be read", d, look: new("", new Dictionary<int, int>(), new Dictionary<string, int>()));
        Refused("This is the IanitorPE stick.", Job(work, drive with { Refuse = ["This is the IanitorPE stick."] }, new OneDisk(d), hands), hands);
    }

    [Theory]
    [MemberData(nameof(EveryWork))]
    public void A_test_job_without_a_test_file_never_goes_to_a_real_disk(LitmusWork work)
    {
        Hands hands = new("", 0);
        Refused("a test job without a test file never goes to a real disk", Job(work, Drive(Stick_), fake, hands), hands);
    }

    [Theory]
    [MemberData(nameof(EveryWork))]
    public void No_work_is_done_on_a_disk_another_tool_uses(LitmusWork work)
    {
        var d = Stick_ with { Number = 50 + (int)work, UniqueId = "LITMUS-BUSY-" + work };
        Hands hands = new("", 0);
        // The System process: always there, and never this one.
        InUse.Set("effigi", d, "copying from this disk", false, 4);
        try
        {
            Refused("In use: Effigi is copying from this disk", Job(work, Drive(d), new OneDisk(d), hands), hands);
            Assert.DoesNotContain(InUse.Notes(d, own: true), n => n.Tool == "fakecheck");
        }
        finally { InUse.Clear("effigi", d.Number, 4); }
    }

    [Fact]
    public void A_note_about_another_drive_under_that_number_does_not_stop_it()
    {
        var d = Stick_ with { Number = 55, Size = 16 * MB, UniqueId = "LITMUS-55" };
        InUse.Set("effigi", d with { UniqueId = "another drive" }, "copying from this disk", false, 4);
        try { Assert.Equal("done", Job(LitmusWork.Probe, Drive(d), new OneDisk(d), new Hands(Filled("note.bin", 16 * MB), 16 * MB)).Run().State); }
        finally { InUse.Clear("effigi", d.Number, 4); }
    }

    [Fact]
    public void A_probe_holds_the_volumes_has_its_note_and_saves_its_report()
    {
        var d = Stick_ with { Number = 56, Size = 16 * MB, UniqueId = "LITMUS-56" };
        var f = Filled("whole.bin", 16 * MB);
        var before = Hash(f);
        var seen = new List<InUse.Note>();
        var hands = new Hands(f, 16 * MB) { OnOpen = () => seen.AddRange(InUse.Notes(d, own: true)) };
        var s = Job(LitmusWork.Probe, Drive(d), new OneDisk(d), hands).Run();
        Assert.Equal(("done", "real"), (s.State, s.Probe!.Verdict));
        Assert.Equal(["lock", "open", "unlock"], hands.Did);
        Assert.Equal(before, Hash(f));
        Assert.Equal(("fakecheck", true), Assert.Single(seen) is var n ? (n.Tool, n.Writes) : default);
        Assert.Empty(InUse.Notes(d, own: true));
        var report = File.ReadAllText(s.Report);
        Assert.Contains("VERDICT:    REAL SIZE", report);
        Assert.Contains("Run on:     Test PC", report);
        Assert.False(File.Exists(Path.Combine(dir, "job.journal")));
        Assert.True(s is { Done: > 0 } && s.Of >= s.Done);
        Assert.Contains("end: done", File.ReadAllText(Path.Combine(dir, "job.log")));
    }

    [Fact]
    public void A_probe_that_was_interrupted_must_be_put_back_first()
    {
        var d = Stick_ with { Number = 57, Size = 16 * MB, UniqueId = "LITMUS-57" };
        var f = Filled("twice.bin", 16 * MB);
        var before = Hash(f);
        var journal = Path.Combine(dir, "twice.journal");
        var s = Job(LitmusWork.Probe, Drive(d), new OneDisk(d), new Hands(f, 16 * MB) { Wrap = x => new Watched(x) { GoneAfter = 12 } }, journal: journal).Run();
        Assert.Equal("failed", s.State);
        Assert.NotEqual(before, Hash(f));
        var kept = Hash(journal);

        var hands = new Hands(f, 16 * MB);
        Refused("Put them back before anything else.", Job(LitmusWork.Probe, Drive(d), new OneDisk(d), hands, journal: journal), hands);
        Assert.Equal(kept, Hash(journal));

        // Never on a drive of another size.
        var other = d with { Size = 32 * MB };
        Refused("this journal belongs to a drive of another size", Job(LitmusWork.Restore, Drive(other), new OneDisk(other), hands, journal: journal), hands);

        Refused("The code was not typed.", Job(LitmusWork.Restore, Drive(d), new OneDisk(d), hands, typed: "", journal: journal), hands);

        // A drive that does not keep them: said, and nothing of what was saved is lost.
        var spare = Path.Combine(dir, "spare.journal");
        File.Copy(journal, spare);
        var losing = new Hands(f, 16 * MB) { Wrap = x => new Watched(x) { Dead = (0, 16 * MB) } };
        s = Job(LitmusWork.Restore, Drive(d), new OneDisk(d), losing, journal: spare).Run();
        Assert.Equal("failed", s.State);
        Assert.Contains("saved blocks did not read back as they were saved", s.Message);
        Assert.False(File.Exists(spare));
        Assert.Equal(kept, Hash(Assert.Single(Directory.GetFiles(dir, "spare.journal.not-back-*"))));

        s = Job(LitmusWork.Restore, Drive(d), new OneDisk(d), hands, journal: journal).Run();
        Assert.Equal("done", s.State);
        Assert.Equal(["lock", "open", "unlock"], hands.Did);
        Assert.Equal(before, Hash(f));
        Assert.True(File.Exists(journal + ".done") && !File.Exists(journal));
    }

    [Fact]
    public void A_missing_journal_fails_and_never_hangs()
    {
        var hands = new Hands("", 0);
        var s = Job(LitmusWork.Restore, Drive(Stick_), new OneDisk(Stick_), hands, journal: Path.Combine(dir, "none.journal")).Run();
        Assert.Equal("failed", s.State);
        Assert.StartsWith("The check stopped on an error", s.Message);
        Assert.Empty(hands.Did);
    }

    [Theory]
    [InlineData(LitmusWork.Probe)]
    [InlineData(LitmusWork.Restore)]
    public void A_volume_that_cannot_be_locked_stops_it(LitmusWork work)
    {
        var d = Stick_;
        var journal = Path.Combine(dir, $"locked-{work}.journal");
        if (work == LitmusWork.Restore) using (var j = new LitmusJournal(journal, d.Size)) j.Add(65536, new byte[4096]);
        var hands = new Hands("", 0) { LockRefusal = "Q: could not be locked." };
        Refused("Q: could not be locked.", Job(work, Drive(d), new OneDisk(d), hands, journal: journal), hands);
    }

    [Fact]
    public void The_journal_is_never_on_the_drive_itself()
    {
        var letter = Path.GetFullPath(dir)[..1];
        var d = Stick_ with { Partitions = [new() { Number = 1, Letter = letter, Size = 1 << 20 }] };
        var hands = new Hands("", 0);
        Refused("would be on the drive itself", Job(LitmusWork.Probe, Drive(d), new OneDisk(d), hands), hands);
    }

    [Fact]
    public void The_fill_test_asks_its_gate_and_its_letter_again()
    {
        var d = Stick_;
        var hands = new Hands("", 0);
        Refused("Not on this drive", Job(LitmusWork.Fill, Drive(d), new OneDisk(d), hands, probe: Probed("fake", d)), hands);
        Refused("Not on this drive", Job(LitmusWork.Fill, Drive(d), new OneDisk(d), hands, probe: Probed("error", d)), hands);
        // The letter went to another disk meanwhile: that disk must not be filled.
        var moved = d with { Partitions = [d.Partitions[0] with { Letter = "R" }] };
        Refused("Q: is not on disk 43 any more", Job(LitmusWork.Fill, Drive(d), new OneDisk(moved), hands), hands);
    }

    [Fact]
    public void A_drive_is_erased_only_when_it_is_a_fake_and_its_code_is_typed()
    {
        var d = Stick_;
        var hands = new Hands("", 0);
        foreach (var typed in new[] { "", "01230", "0123099", "012308" }) Refused("The code was not typed.", Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands, typed: typed), hands);
        foreach (var v in new[] { "real", "damaged", "broken", "error", "" }) Refused("not found this drive to be a fake", Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands, probe: Probed(v, d)), hands);
        Refused("not found this drive to be a fake", Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands, probe: Probed("fake", d with { Size = 1 })), hands);
        Refused("too small", Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands, probe: Probed("fake", d, 5 * MB)), hands);

        var s = Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands).Run();
        Assert.Equal("done", s.State);
        Assert.Equal(["diskpart"], hands.Did);
        Assert.Equal("select disk 43\r\nclean\r\nconvert mbr\r\ncreate partition primary size=62\r\nformat fs=fat32 quick label=REAL67MB\r\nassign", hands.Script);
        Assert.StartsWith("One FAT32 partition of 62 MB, label REAL67MB.", s.Fix);

        hands = new("", 0) { Code = 5, Said = "Access is denied." };
        s = Job(LitmusWork.Fix, Drive(d), new OneDisk(d), hands).Run();
        Assert.Equal(("failed", "diskpart did not finish (exit 5): Access is denied."), (s.State, s.Fix));
    }

    // ---- the job on pretend drives, as the window runs it

    private LitmusJob PretendJob(LitmusWork work, int number, LitmusPretend pretend, LitmusProbeResult? probe = null)
    {
        var drive = Litmus.Drives(fake, true).First(d => d.Number == number) with { Pretend = pretend };
        drive = drive with { Disk = drive.Disk with { UniqueId = $"LITMUS-PRETEND-{Guid.NewGuid():N}" } };
        return Job(work, drive, fake, new LitmusPretendHands(pretend), probe: probe);
    }

    [Fact]
    public void A_pretend_fake_is_found_and_diskpart_is_not_run()
    {
        var p = new LitmusPretend(Filled("wrap.bin", 8 * MB), 8 * MB, 8 * MB);
        var before = Hash(p.File);
        var job = PretendJob(LitmusWork.Probe, 3, p);
        var s = job.Run();
        Assert.Equal(("done", "fake", 8L * MB), (s.State, s.Probe!.Verdict, s.Probe.Real));
        Assert.Equal(before, Hash(p.File));
        Assert.Contains("Wraps at:   8 MB", File.ReadAllText(s.Report));

        s = PretendJob(LitmusWork.Fix, 3, p, new() { Verdict = "fake", Claimed = 2000398934016, Real = 64L * MB }).Run();
        Assert.Equal("done", s.State);
        Assert.StartsWith("Test drive: diskpart was not run. It would run: select disk 3; clean; convert mbr; create partition primary size=62;", s.Fix);
        Assert.Equal(before, Hash(p.File));
    }

    [Fact]
    public void A_pretend_real_stick_is_filled_and_stopped()
    {
        var p = new LitmusPretend(Filled("real.bin", 100663296), 100663296);
        var job = PretendJob(LitmusWork.Fill, 5, p);
        job.Stop();
        Assert.Equal(("stopped", "stopped"), job.Run() is var s ? (s.State, s.Fill!.Verdict) : default);
    }

    // ---- making it usable, the words

    [Fact]
    public void The_fix_is_one_MBR_partition_of_the_real_size()
    {
        var p = Litmus.Fix(3, 31900000000);
        Assert.Equal(("FAT32", "REAL31GB", 31900000000 / MB - 2), (p.FileSystem, p.Label, p.SizeMB));
        Assert.Contains("select disk 3\r\nclean\r\nconvert mbr\r\n", p.Script);
        Assert.Equal("EXFAT", Litmus.Fix(2, 64000000000).FileSystem);
        Assert.Throws<LitmusRefusal>(() => Litmus.Fix(2, 9 * MB));
    }

    [Theory]
    [InlineData("4C53-0001 2309", "012309")]
    [InlineData("small0000096", "000096")]
    public void The_code_is_the_end_of_a_real_serial(string serial, string code) => Assert.Equal(code, Litmus.Code(serial));

    [Theory]
    [InlineData("")]
    [InlineData("000000000000")]
    [InlineData("123456789012")]
    [InlineData("AB12")]
    public void Without_one_the_code_is_made_up(string serial) => Assert.Matches("^[ACDEFGHJKMNPQRTUVWXY234679]{5}$", Litmus.Code(serial));

    [Theory]
    [InlineData(0.4, "0 s")]
    [InlineData(59, "59 s")]
    [InlineData(1712, "28 min 32 s")]
    [InlineData(285930, "79 h 25 min")]
    public void Durations(double seconds, string said) => Assert.Equal(said, LitmusReport.Duration(seconds));

    [Fact]
    public void The_report_says_both_sizes()
    {
        var d = Stick_ with { Size = 1L << 41 };
        var p = new LitmusProbeResult { Verdict = "fake", Claimed = d.Size, Real = 32 * MB, Kind = "wrap", Module = 32 * MB, Tests = 40, Seconds = 3.2, RestoreNote = "Put back 42 saved blocks; all read back the same.", Log = ["x"] };
        var t = LitmusReport.Text(d, p, null);
        Assert.Contains("VERDICT:    FAKE: it says 2.2 TB but only holds about 34 MB.", t);
        Assert.Contains("  Your files on the drive: 42 saved blocks were put back; all of them read back the same.", t);
        Assert.EndsWith("\r\nThought internalised: The stick lied about its size. You will never trust a 2 TB stick for 9 euros again.", t);
        Assert.DoesNotContain(t, c => c is > '~' or < ' ' and not ('\r' or '\n'));
        Assert.DoesNotContain("Thought internalised", LitmusReport.Text(d, new() { Verdict = "real" }, new() { Verdict = "good" }));
        Assert.Matches(@"^fakecheck-4C5300012309-\d{8}-\d{6}\.txt$", Litmus.ReportName(d));
        Assert.StartsWith("fakecheck-disk43-", Litmus.ReportName(d with { Serial = "" }));
        Assert.Equal("fakecheck-journal-4C5300012309.bin", Litmus.JournalName(d));
    }

    [Theory]
    [InlineData("")]
    [InlineData("123456789")]
    public void Saved_blocks_are_not_offered_to_another_drive_without_a_real_serial(string serial)
    {
        var d = Stick_ with { Serial = serial, Signature = 0x1234 };
        Assert.NotEqual(Litmus.JournalName(d), Litmus.JournalName(d with { Signature = 0x5678 }));
        Assert.NotEqual(Litmus.JournalName(d), Litmus.JournalName(d with { Partitions = [] }));
        // The same drive under another number is still found.
        Assert.Equal(Litmus.JournalName(d), Litmus.JournalName(d with { Number = 9 }));
    }
}
