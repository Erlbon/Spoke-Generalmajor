using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Generalmajor.Engine;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Tests;

/// <summary>Viper wipes nothing here but files it made itself: "disks" are pretend ones whose handle is a temp file.</summary>
public sealed class ViperTests : IDisposable
{
    private const int MiB = 1 << 20;
    private const string Mark = "OLD DATA - must be gone";

    private readonly string dir = Directory.CreateTempSubdirectory("viper-test").FullName;

    public ViperTests() => Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // ---------------------------------------------------------------- pretend things

    private sealed class Clock : TimeProvider
    {
        public double Seconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => (long)(Seconds * 1000);
    }

    /// <summary>A drive that answers as told, and keeps what it was sent.</summary>
    private sealed class Drive : IDrive
    {
        public int? Bus = 15;
        public long Length = 0;
        public int FailCode;
        public readonly List<(uint Code, byte[] In)> Sent = [];
        public Action<uint, byte[]>? Answer;

        public (bool Ok, int Error) Io(uint code, byte[] buffer, int inLength, int outLength)
        {
            Sent.Add((code, buffer[..inLength]));
            switch (code)
            {
                case DriveIo.StorageQuery when inLength == 12:
                    if (Bus is null) return (false, 1);
                    BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28), Bus.Value);
                    return (true, 0);
                case DriveIo.DiskLength:
                    BinaryPrimitives.WriteInt64LittleEndian(buffer, Length);
                    return (true, 0);
            }
            if (FailCode != 0) return (false, FailCode);
            if (Answer is not null) Answer(code, buffer);
            // The status comes back where the command was.
            else if (code == DriveIo.AtaPassThrough) buffer[46] = 0x50;
            return (true, 0);
        }
    }

    /// <summary>A PC whose one disk is a file. It keeps what was done to it, in order.</summary>
    private sealed class World(Disk disk, string file) : IWipeWorld, IStorage
    {
        public Surroundings Around = new(false);
        public Disk? Now = disk;
        public string PartsFailed = "", OfflineFails = "";
        public bool StaysOnline, ReadOnlyHandle;
        public Action<World>? WhenOffline;
        public readonly Drive Drive = new();
        public readonly List<string> Did = [];
        public int Extra;

        public (Surroundings Around, IReadOnlyList<(Disk Disk, string PartsFailed)> Disks) Look() => (Around, Now is null ? [] : Enumerable.Repeat((Now, PartsFailed), 1 + Extra).ToList());
        public IStorage Storage => this;

        public SafeFileHandle Open(int number, bool write)
        {
            Did.Add(write ? "OPEN FOR WRITING" : "open for reading");
            return File.OpenHandle(file, FileMode.Open, write && !ReadOnlyHandle ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
        }

        IDrive IWipeWorld.Drive(SafeFileHandle handle) => Drive;

        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => throw new InvalidOperationException();
        public string Signature() => "";
        public Disk? Again(int number) => Now;
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long Min, long Max)? SupportedSize(int disk, int partition) => null;
        public void Rescan() => Did.Add("rescan");

        public void SetOffline(int disk, bool offline)
        {
            if (offline && OfflineFails.Length > 0) throw new StorageException(OfflineFails);
            Did.Add(offline ? "offline" : "online");
            if (!StaysOnline) Now = Now! with { IsOffline = offline };
            if (offline) WhenOffline?.Invoke(this);
        }

        public void SetReadOnly(int disk, bool readOnly)
        {
            Did.Add("readonly " + readOnly);
            Now = Now! with { IsReadOnly = readOnly };
        }

        public void Initialise(int disk, bool gpt) => Did.Add("initialise");

        public void NewPartition(int disk, string label = "")
        {
            Did.Add($"new partition {label}");
            Now = Now! with { Partitions = [new() { Number = 1, Size = 1 }, new() { Number = 2, Size = 9 }] };
        }

        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => throw new InvalidOperationException();
        public void Format(int disk, int partition, string fileSystem, string label) => Did.Add($"format {partition} {fileSystem} {label}");
        public void Resize(int disk, int partition, long size) => throw new InvalidOperationException();
        public void SetActive(int disk, int partition) => throw new InvalidOperationException();
        public void Delete(int disk, int partition) => throw new InvalidOperationException();

        public bool Touched => Did.Contains("OPEN FOR WRITING");
    }

    /// <summary>A virtual test disk, as Windows lists one.</summary>
    private static Disk Virtual(int number = 61, long size = 4 * MiB) => new()
    {
        Number = number, Name = "Msft Virtual Disk", Size = size, Style = "GPT", BusType = "File Backed Virtual", UniqueId = "U" + number, Serial = "",
        Partitions = [new() { Number = 1, Letter = "Q", Offset = MiB, Size = MiB, FileSystem = "NTFS", Type = "Basic", Label = "Old" }],
    };

    private string ImageOf(long size)
    {
        var f = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".img");
        var b = new byte[size];
        var mark = Encoding.ASCII.GetBytes(Mark);
        for (var at = 0L; at + mark.Length < size; at += MiB / 2) mark.CopyTo(b, at);
        File.WriteAllBytes(f, b);
        return f;
    }

    private static bool Marked(string file) => File.ReadAllText(file, Encoding.Latin1).Contains(Mark);

    /// <summary>The code typed right, and the countdown gone by.</summary>
    private static WipeConsent Yes(WipeDisk d)
    {
        var clock = new Clock();
        var c = new WipeConsent(d, clock);
        Assert.True(c.Type(c.Code));
        Assert.True(c.StartCountdown());
        clock.Seconds = 10;
        return c;
    }

    private WipeJob Job(WipeDisk d, string method = "random", WipeConsent? consent = null) => new(d, method, consent ?? Yes(d), Path.Combine(dir, "cert.txt"));

    private (World World, WipeDisk Disk, string File) Pretend(Disk? disk = null)
    {
        var d = disk ?? Virtual();
        var f = ImageOf(Math.Min(d.Size, 4 * MiB));
        return (new World(d, f), new() { Disk = d }, f);
    }

    /// <summary>Refused: nothing was opened for writing, and the disk is not left offline.</summary>
    private string Refused(World w, WipeDisk d, string file, WipeJob? job = null)
    {
        var before = SHA256.HashData(File.ReadAllBytes(file));
        var (target, why) = WipeTarget.Open(job ?? Job(d), _ => { }, w);
        Assert.Null(target);
        Assert.EndsWith("NOT WIPED, nothing written.", why);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(file)));
        if (w.Did.Contains("offline")) Assert.Equal("online", w.Did[^1]);
        return why;
    }

    private WipeDisk Fake(string target, long size = 4 * MiB, string bus = "SATA", string media = "HDD", int number = 62, IReadOnlyList<string>? methods = null, bool refuse = false, bool lie = false) => new()
    {
        Disk = new() { Number = number, Name = "Pretend " + media, Size = size, BusType = bus, Media = media, Serial = "PRETEND-123456", UniqueId = "FAKE-" + number }, Fake = true, Target = target, FakeMethods = methods ?? [], FakeRefuse = refuse, FakeLie = lie,
    };

    // ---------------------------------------------------------------- the way in: what passes

    [Fact]
    public void AVirtualDiskIsTakenOfflineThenOpened()
    {
        var (w, d, f) = Pretend();
        var (target, why) = WipeTarget.Open(Job(d), _ => { }, w);
        Assert.Equal("", why);
        Assert.Equal(["offline", "OPEN FOR WRITING"], w.Did);
        target!.Write(new byte[] { 1, 2, 3 }, 5);
        target.Release(_ => { });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(f)[5..8]);
        Assert.Equal("online", w.Did[^1]);
    }

    [Fact]
    public void AReadOnlyFlagIsClearedFirst()
    {
        var (w, d, _) = Pretend(Virtual() with { IsReadOnly = true });
        using var target = WipeTarget.Open(Job(d), _ => { }, w).Target;
        Assert.NotNull(target);
        Assert.Equal(["readonly False", "offline", "OPEN FOR WRITING"], w.Did);
    }

    [Fact]
    public void NothingIsWrittenPastTheEnd()
    {
        var (w, d, _) = Pretend();
        using var target = WipeTarget.Open(Job(d), _ => { }, w).Target!;
        Assert.Throws<ArgumentOutOfRangeException>(() => target.Write(new byte[2], d.Disk.Size - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => target.Write(new byte[2], -1));
    }

    [Fact]
    public void ARealDiskMayBeWipedOnTheRescueStickOnly()
    {
        var (w, d, _) = Pretend(Virtual() with { BusType = "SATA" });
        w.Drive.Bus = 11;
        Assert.StartsWith(Words.Why("outside", "wipe"), Refused(w, d, ImageOf(16)));
        Assert.Empty(w.Did);
        w.Around = new(true);
        using var target = WipeTarget.Open(Job(d), _ => { }, w).Target;
        Assert.NotNull(target);
    }

    // ---------------------------------------------------------------- the way in: each refusal

    [Theory]
    [InlineData("")]
    [InlineData("NVMe")]
    [InlineData("SATA")]
    [InlineData("ATA")]
    [InlineData("RAID")]
    [InlineData("USB")]
    [InlineData("SAS")]
    [InlineData("SD")]
    [InlineData("MMC")]
    [InlineData("Virtual")]
    [InlineData("Storage Spaces")]
    [InlineData("Spaces")]
    [InlineData("iSCSI")]
    [InlineData("file backed virtual")]
    [InlineData("File Backed Virtual ")]
    public void OutsideTheStickEveryDiskButAVirtualOneIsRefused(string bus)
    {
        var (w, d, f) = Pretend(Virtual() with { BusType = bus });
        Assert.StartsWith(Words.Why("outside", "wipe"), Refused(w, d, f, Job(d, d.IsFlash ? "random-ssd" : "random")));
        Assert.Empty(w.Did);
    }

    public static TheoryData<string> Reasons => ["stick letter", "stick number", "source letter", "source number", "running", "boot", "system", "unreadable", "no media"];

    [Theory]
    [MemberData(nameof(Reasons))]
    public void TheseAreRefusedOnTheStickToo(string reason)
    {
        foreach (var live in new[] { false, true })
        {
            var disk = Virtual() with { IsBoot = reason == "boot", IsSystem = reason == "system", Size = reason == "no media" ? 0 : 4 * MiB };
            if (reason == "running") disk = disk with { Partitions = [disk.Partitions[0] with { Letter = "X" }] };
            var f = ImageOf(16);
            var w = new World(disk, f)
            {
                PartsFailed = reason == "unreadable" ? "access denied" : "",
                Around = new(live)
                {
                    StickLetters = reason == "stick letter" ? ["Q"] : [], StickDisks = reason == "stick number" ? [61] : [], SourceLetter = reason.StartsWith("source", StringComparison.Ordinal) ? reason == "source letter" ? "Q" : "Z" : "",
                    SourceDisks = reason == "source number" ? [61] : [],
                },
            };
            var why = Refused(w, new() { Disk = disk }, f);
            Assert.Empty(w.Did);
            var expect = reason.Split(' ')[0] switch
            {
                "stick" => Words.Why("stick"), "source" => Words.Why("source"), "running" => Words.Why("running"), "boot" or "system" => Words.Why("system"), "no" => "No media in this drive.", _ => "Disk 61 is not the disk you confirmed any more (partitions (could not be read)",
            };
            Assert.StartsWith(expect, why);
        }
    }

    [Fact]
    public void TheDiskThisProgramRunsFromIsRefused()
    {
        var (w, d, f) = Pretend();
        w.Around = new(true) { OwnLetter = "Q" };
        Assert.StartsWith("This program was started from this disk.", Refused(w, d, f));
        Assert.Empty(w.Did);
    }

    [Fact]
    public void TheStrongestReasonComesFirst()
    {
        var no = WipeTarget.Refusals(Virtual() with { BusType = "USB", IsSystem = true }, "access denied", new(false) { StickLetters = ["Q"], SourceLetter = "Q" });
        Assert.Equal([Words.Why("stick"), no[1], Words.Why("system"), Words.Why("outside", "wipe")], no);
        Assert.Equal("Its partitions could not be read (access denied), so Viper cannot tell whether this is the IanitorPE stick. Press \"Look again\".", no[1]);
        Assert.Empty(WipeTarget.Refusals(Virtual(), "", new(false)));
    }

    [Fact]
    public void PartitionsThatCouldNotBeReadAreKnown()
    {
        var (full, none) = (Virtual(), Virtual() with { Partitions = [] });
        Assert.Equal("", WipeTarget.PartsWhy(full, 1, 1, ""));
        Assert.Equal("boom", WipeTarget.PartsWhy(full, 0, 1, "boom"));
        Assert.NotEqual("", WipeTarget.PartsWhy(full, 2, 2, ""));
        Assert.NotEqual("", WipeTarget.PartsWhy(none, 0, 3, ""));
        Assert.NotEqual("", WipeTarget.PartsWhy(none, 0, -1, ""));
        Assert.NotEqual("", WipeTarget.PartsWhy(none, 3, 0, ""));
        // Blank disks have none to read.
        Assert.Equal("", WipeTarget.PartsWhy(none with { Style = "RAW" }, 0, -1, "boom"));
        Assert.Equal("", WipeTarget.PartsWhy(none, 0, 0, "boom"));
    }

    public static TheoryData<string> Changes => ["unique id", "serial", "size", "model", "connection", "partition layout", "partitions (could not be read)", "gone", "number"];

    private static void Change(World w, string what)
    {
        var d = w.Now!;
        w.Now = what switch
        {
            "unique id" => d with { UniqueId = "other" }, "serial" => d with { Serial = "other" }, "size" => d with { Size = d.Size + 512 }, "model" => d with { Name = "Other" }, "connection" => d with { BusType = "USB" },
            "partition layout" => d with { Partitions = [.. d.Partitions, new() { Number = 2, Offset = 3 * MiB, Size = 512 }] }, "gone" => null, _ => d,
        };
        if (what == "number") w.Extra = 1;
        if (what.StartsWith("partitions", StringComparison.Ordinal)) w.PartsFailed = "denied";
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void AnotherDiskUnderTheNumberIsRefused(string what)
    {
        var (w, d, f) = Pretend();
        Change(w, what);
        var why = Refused(w, d, f);
        Assert.Empty(w.Did);
        Assert.Contains(what == "gone" ? "Disk 61 is gone." : $"Disk 61 is not the disk you confirmed any more ({what}", why);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void ItIsCheckedAgainOnceItIsOffline(string what)
    {
        if (what.StartsWith("partitions", StringComparison.Ordinal)) return;
        var (w, d, f) = Pretend();
        w.WhenOffline = x => Change(x, what);
        // Gone: nothing is left to bring online either.
        if (what == "gone") { Assert.Null(WipeTarget.Open(Job(d), _ => { }, w).Target); Assert.False(w.Touched); return; }
        Refused(w, d, f);
        Assert.Equal(["offline", "online"], w.Did);
    }

    [Fact]
    public void AnOfflineDiskMayHideItsPartitionsAndNothingElse()
    {
        var (w, d, _) = Pretend();
        var log = new List<string>();
        w.WhenOffline = x => (x.Now, x.PartsFailed) = (x.Now! with { Partitions = [] }, "Windows listed none of them");
        using var target = WipeTarget.Open(Job(d), log.Add, w).Target;
        Assert.NotNull(target);
        Assert.Contains("The partition layout could not be read again while the disk is offline; it matched just before.", log);
    }

    [Fact]
    public void ADiskThatBecomesTheSystemsIsRefusedAtTheLastMoment()
    {
        var (w, d, f) = Pretend();
        w.WhenOffline = x => x.Now = x.Now! with { IsSystem = true };
        Assert.StartsWith(Words.Why("system"), Refused(w, d, f));
        Assert.False(w.Touched);
    }

    [Fact]
    public void ADiskThatStaysOnlineIsNotWiped()
    {
        var (w, d, f) = Pretend();
        w.OfflineFails = "Windows refused it.";
        Assert.Equal("The disk could not be taken offline (Windows refused it.), so other programs could still write to it. NOT WIPED, nothing written.", Refused(w, d, f));
        Assert.False(w.Touched);
        (w, d, f) = Pretend();
        w.StaysOnline = true;
        Assert.Contains("could not be taken offline", Refused(w, d, f));
        Assert.False(w.Touched);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(0)]
    [InlineData(null)]
    public void TheOpenHandleItselfMustBeAVirtualDisk(int? bus)
    {
        var (w, d, f) = Pretend();
        w.Drive.Bus = bus;
        Assert.StartsWith(Words.Why("outside", "wipe"), Refused(w, d, f));
        Assert.Equal(["offline", "OPEN FOR WRITING", "online"], w.Did);
        // Nothing holds the file any more.
        File.OpenHandle(f, access: FileAccess.ReadWrite, share: FileShare.None).Dispose();
    }

    [Fact]
    public void ADiskInUseIsRefused()
    {
        var (w, d, f) = Pretend();
        InUse.Set("effigi", d.Disk, "copying from this disk", false, 4);
        try { Assert.StartsWith("Disk 61: In use: Effigi is copying from this disk", Refused(w, d, f)); }
        finally { InUse.Clear("effigi", 61, 4); }
        Assert.Empty(w.Did);
    }

    [Fact]
    public void ARefusedCardStaysRefused()
    {
        var (w, d, f) = Pretend();
        d = d with { Refuse = ["No."] };
        Assert.StartsWith("No.", Refused(w, d, f));
        Assert.Empty(w.Did);
    }

    [Fact]
    public void OnlyAMethodTheDiskHasIsUsed()
    {
        var (w, d, f) = Pretend();
        foreach (var m in new[] { "", "nothing", "nvme-sanitize-crypto", "random-ssd" }) Assert.Contains("cannot be wiped with this method", Refused(w, d, f, Job(d, m)));
        var frozen = d with { Ata = new() { SecuritySupported = true, SecurityFrozen = true } };
        Assert.Contains("cannot be wiped with this method", Refused(w, frozen, f, Job(frozen, "ata-secure")));
        Assert.Empty(w.Did);
    }

    // ---------------------------------------------------------------- the code and the countdown

    [Fact]
    public void WithoutTheCodeAndTheWholeCountdownNothingIsOpened()
    {
        var (w, d, f) = Pretend();
        void No(WipeConsent c, WipeDisk? other = null) => Assert.StartsWith("The code was not typed", Refused(w, other ?? d, f, Job(other ?? d, consent: c)));

        var clock = new Clock();
        No(new(d, clock));
        var wrong = new WipeConsent(d, clock);
        Assert.False(wrong.Type("WRONG1"));
        Assert.False(wrong.StartCountdown());
        clock.Seconds += 60;
        No(wrong);

        var early = new WipeConsent(d, clock);
        early.Type(early.Code);
        early.StartCountdown();
        clock.Seconds += 9.9;
        Assert.Equal(1, early.Left);
        No(early);

        var stopped = Yes(d);
        stopped.Stop();
        No(stopped);

        // For another disk, even one that looks the same.
        No(Yes(d), d with { });

        // Good once.
        var used = Yes(d);
        Assert.Empty(w.Did);
        using (var t = WipeTarget.Open(Job(d, consent: used), _ => { }, w).Target) Assert.NotNull(t);
        w.Now = d.Disk;
        Assert.StartsWith("The code was not typed", WipeTarget.Open(Job(d, consent: used), _ => { }, w).Why);
    }

    [Fact]
    public void TheCodeIsTheSerialsEndOrMadeUp()
    {
        static WipeConsent Of(string serial) => new(new WipeDisk { Disk = new() { Serial = serial } });
        Assert.Equal(("123456", true), (Of("s64-ans0r 123456").Code, Of("s64-ans0r 123456").FromSerial));
        Assert.Equal("1KPL2NE"[1..], Of("wd-wcc6y1kpl2ne").Code);
        foreach (var junk in new[] { "", "12345", "0000000000", "Default string", "None" })
        {
            var c = Of(junk);
            Assert.False(c.FromSerial);
            Assert.Matches("^[ACDEFGHJKMNPQRTUVWXY234679]{5}$", c.Code);
        }
        var s = Of("ABCDEF123456");
        Assert.True(s.Type("  123456 "));
        Assert.False(Of("xxxxxxabcdef").Type("abcdef"));
    }

    [Fact]
    public void TheCountdownIsTenSeconds()
    {
        var clock = new Clock { Seconds = 100 };
        var c = new WipeConsent(new() { Disk = Virtual() }, clock);
        c.Type(c.Code);
        c.StartCountdown();
        Assert.Equal(10, c.Left);
        clock.Seconds = 109.2;
        Assert.Equal(1, c.Left);
        clock.Seconds = 110;
        Assert.Equal(0, c.Left);
        c.Stop();
        Assert.False(c.Counting);
        Assert.False(c.StartCountdown());
    }

    // ---------------------------------------------------------------- the rescue stick's system

    [Theory]
    [InlineData(true, "", @"X:\Windows\system32", true)]
    [InlineData(false, " MININT RDPATH=X", @"X:\Windows\system32", true)]
    [InlineData(false, "NOEXECUTE=OPTIN /MININT", @"X:\Windows\system32", true)]
    [InlineData(true, "MININT", @"C:\Windows\system32", false)]
    [InlineData(false, "", @"X:\Windows\system32", false)]
    [InlineData(false, "NOTMININTEITHER", @"X:\Windows\system32", false)]
    [InlineData(false, "", @"C:\Windows\system32", false)]
    [InlineData(true, "", "", false)]
    public void OnlyTheStickIsLive(bool miniNt, string options, string folder, bool live) => Assert.Equal(live, WipeTarget.IsLive(miniNt, options, folder));

    // ---------------------------------------------------------------- test disks write to files only

    [Theory]
    [InlineData("")]
    [InlineData(@"\\.\PhysicalDrive99")]
    [InlineData(@"\\?\PhysicalDrive99")]
    [InlineData("//./PhysicalDrive99")]
    [InlineData(@"\\?\GLOBALROOT\Device\Harddisk99\DR99")]
    [InlineData(@"\\.\Q:")]
    [InlineData(@"\\server\share\file.img")]
    [InlineData(@"C:\PhysicalDrive99")]
    public void ATestDiskNeverNamesADevice(string target)
    {
        var (t, why) = WipeTarget.Open(Job(Fake(target)), _ => { });
        Assert.Null(t);
        Assert.EndsWith("NOT WIPED, nothing written.", why);
        Assert.False(File.Exists(@"C:\PhysicalDrive99"));
    }

    [Fact]
    public void ATestDiskTakesNoFileOfAnotherSize()
    {
        var f = ImageOf(MiB);
        Assert.Null(WipeTarget.Open(Job(Fake(f)), _ => { }).Target);
        Assert.True(Marked(f));
    }

    // ---------------------------------------------------------------- whole wipes, of files

    private (Wipe Wipe, string File, string Certificate) Run(string method, string bus = "SATA", string media = "HDD", bool full = false, bool refuse = false, bool lie = false, Action<Wipe>? before = null)
    {
        const long size = 20 * MiB + 512;
        var f = ImageOf(size);
        var d = Fake(f, size, bus, media, methods: WipeMethods.IsFirmware(method) ? [method] : null, refuse: refuse, lie: lie);
        var job = Job(d, method) with { FullCheck = full };
        var w = new Wipe(job) { FakeStep = 0 };
        before?.Invoke(w);
        w.Run();
        Assert.True(w.Ended);
        Assert.Equal(size, new FileInfo(f).Length);
        Assert.DoesNotContain(InUse.Notes(d.Disk, own: true), n => n.Tool == "footgun");
        var cert = File.ReadAllText(job.CertPath);
        Assert.Contains("Result:          " + w.Status.Result, cert);
        var at = cert.IndexOf("\r\nFingerprint (SHA-256) of everything above this line: ", StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(cert[..at]))), cert[at..]);
        return (w, f, cert);
    }

    [Theory]
    [InlineData("random", false)]
    [InlineData("random", true)]
    [InlineData("dod3", false)]
    public void AnOverwriteLeavesNothing(string method, bool full)
    {
        var (w, f, cert) = Run(method, full: full);
        Assert.Equal(("done", "WIPED", 100), (w.Status.State, w.Status.Result, w.Status.Pct));
        Assert.False(Marked(f));
        var b = File.ReadAllBytes(f);
        // Random to the last sector: every byte value in it, and no two blocks alike.
        Assert.True(b[^512..].Distinct().Count() > 100);
        Assert.NotEqual(b[..MiB], b[(16 * MiB)..(17 * MiB)]);
        Assert.Contains("Sample: 20 places of 1 MB spread over the whole disk read back exactly as written. PASSED.", cert);
        Assert.Equal(full, cert.Contains("Full: every sector read back exactly as written. PASSED."));
        Assert.Contains($"[{method}]", cert);
        Assert.Contains("TEST RUN:        the target was a test file, not a disk", cert);
        Assert.Contains("  Serial:        PRETEND-123456\r\n", cert);
    }

    [Theory]
    [InlineData("nvme-sanitize-crypto", true)]
    [InlineData("nvme-sanitize-block", false)]
    public void ADrivesOwnEraseIsCheckedAfter(string method, bool noise)
    {
        var (w, f, cert) = Run(method, "NVMe", "SSD");
        Assert.Equal("WIPED", w.Status.Result);
        Assert.False(Marked(f));
        Assert.Equal(noise, File.ReadAllBytes(f).AsSpan(0, 4096).ContainsAnyExcept((byte)0));
        Assert.Contains("Sample: 20 of 20 places held data before the erase; none of them came back unchanged. PASSED.", cert);
    }

    [Fact]
    public void ADriveThatRefusesIsNotCalledWiped()
    {
        var (w, f, cert) = Run("nvme-sanitize-crypto", "NVMe", "SSD", refuse: true);
        Assert.Equal(("failed", "NOT WIPED (the drive refused its own erase)", true), (w.Status.State, w.Status.Result, w.Status.Refused));
        Assert.True(Marked(f));
        Assert.Contains("Not run: the erase did not happen.", cert);
        Assert.Equal((false, "Disk 62 is not wiped. Nothing was done."), w.MakeUsable());
    }

    [Fact]
    public void ADriveThatLiesIsCaught()
    {
        var (w, f, _) = Run("nvme-sanitize-crypto", "NVMe", "SSD", lie: true);
        Assert.Equal(("failed", "NOT WIPED (the check found old data)"), (w.Status.State, w.Status.Result));
        Assert.True(Marked(f));
    }

    [Fact]
    public void AnSsdsOverwriteSaysWhatItDoesNotReach()
    {
        var (w, _, cert) = Run("random-ssd", "USB", "SSD");
        Assert.Equal("WIPED", w.Status.Result);
        Assert.Contains("Spare cells:   NOT reached.", cert);
    }

    [Theory]
    [InlineData("random", "STOPPED - NOT WIPED")]
    [InlineData("nvme-sanitize-crypto", "STOPPED BEFORE ANYTHING WAS WRITTEN")]
    public void Stopped(string method, string result)
    {
        var ssd = WipeMethods.IsFirmware(method);
        var (w, f, _) = Run(method, ssd ? "NVMe" : "SATA", ssd ? "SSD" : "HDD", before: x => x.Stop());
        Assert.Equal(("stopped", result), (w.Status.State, w.Status.Result));
        Assert.True(Marked(f));
    }

    [Fact]
    public void AWipeOfADiskInUseWritesNothing()
    {
        var f = ImageOf(4 * MiB);
        var d = Fake(f);
        void One(Disk noted, bool refused)
        {
            InUse.Set("effigi", noted, "copying from this disk", false, 4);
            try
            {
                var w = new Wipe(Job(d));
                w.Run();
                Assert.Equal(refused ? "NOT WIPED" : "WIPED", w.Status.Result);
                Assert.Equal(refused, Marked(f));
            }
            finally { InUse.Clear("effigi", 62, 4); }
        }
        One(d.Disk, true);
        // A note about another disk that had this number does not count.
        One(d.Disk with { UniqueId = "another" }, false);
    }

    [Fact]
    public void AWipeOfAPretendVirtualDisk()
    {
        var (w, d, f) = Pretend();
        var wipe = new Wipe(Job(d), w);
        wipe.Run();
        Assert.Equal("WIPED", wipe.Status.Result);
        Assert.False(Marked(f));
        Assert.Equal(["offline", "OPEN FOR WRITING", "online"], w.Did);
        var cert = File.ReadAllText(Path.Combine(dir, "cert.txt"));
        Assert.Contains("  Before:        1 partition: Q: 1 MB NTFS \"Old\"", cert);
        Assert.DoesNotContain("TEST RUN", cert);

        w.Now = w.Now! with { Style = "RAW", Partitions = [] };
        Assert.Equal((true, "Made usable: one empty NTFS partition (GPT)."), wipe.MakeUsable());
        Assert.Equal(["offline", "OPEN FOR WRITING", "online", "initialise", $"new partition Wiped {DateTime.Now:yyyy-MM-dd}"], w.Did);
    }

    [Fact]
    public void AnErrorBringsTheDiskBackAndSaysNotWiped()
    {
        var (w, d, f) = Pretend();
        w.ReadOnlyHandle = true;
        var wipe = new Wipe(Job(d), w);
        wipe.Run();
        Assert.Equal(("failed", "NOT WIPED (an error stopped it)"), (wipe.Status.State, wipe.Status.Result));
        Assert.Equal("online", w.Did[^1]);
        Assert.True(Marked(f));
    }

    [Fact]
    public void ARefusedWipeSaysSoInItsCertificate()
    {
        var (w, d, f) = Pretend(Virtual() with { BusType = "NVMe", Media = "HDD" });
        var wipe = new Wipe(Job(d, "random-ssd"), w);
        wipe.Run();
        Assert.Equal(("failed", "NOT WIPED"), (wipe.Status.State, wipe.Status.Result));
        Assert.Empty(w.Did);
        Assert.True(Marked(f));
        Assert.Contains("  Not run: nothing was written.", File.ReadAllText(Path.Combine(dir, "cert.txt")));
    }

    // ---------------------------------------------------------------- the small changes

    private static WipeDisk Wiped => new() { Disk = Virtual() with { Style = "RAW", Partitions = [] } };

    [Theory]
    [InlineData("outside")]
    [InlineData("stick")]
    [InlineData("system")]
    [InlineData("unique id")]
    [InlineData("serial")]
    [InlineData("model")]
    [InlineData("connection")]
    [InlineData("gone")]
    [InlineData("partitions again")]
    public void MakeUsableRefuses(string what)
    {
        var d = Wiped;
        if (what == "outside") d = d with { Disk = d.Disk with { BusType = "SATA" } };
        var w = new World(d.Disk, "");
        if (what == "stick") w.Around = new(true) { StickDisks = [61] };
        else if (what == "system") w.Now = w.Now! with { IsSystem = true };
        else if (what == "partitions again") w.Now = w.Now! with { Partitions = [new() { Letter = "Q" }] };
        else if (what != "outside") Change(w, what);
        var (ok, text) = WipeTarget.MakeUsable(d, w);
        Assert.False(ok);
        Assert.EndsWith("Nothing was done.", text);
        Assert.Empty(w.Did);
    }

    [Fact]
    public void UnhideIsRefusedLikeAWipe()
    {
        var (w, d, f) = Pretend();
        Assert.Equal("Disk 61 has no hidden area.", WipeTarget.Unhide(d, w).Text);
        d = d with { Ata = new() { HpaSupported = true, UserSectors = 1000, NativeSectors = 0x0123456789AB } };
        w.Now = w.Now! with { IsSystem = true };
        Assert.StartsWith(Words.Why("system"), WipeTarget.Unhide(d, w).Text);
        w.Now = d.Disk with { Serial = "other" };
        Assert.False(WipeTarget.Unhide(d, w).Ok);
        Assert.Empty(w.Did);
        w.Now = d.Disk;
        w.Drive.Bus = 11;
        Assert.False(WipeTarget.Unhide(d, w).Ok);
        Assert.DoesNotContain(w.Drive.Sent, x => x.Code == DriveIo.AtaPassThrough);
        w.Drive.Bus = 15;
        Assert.True(WipeTarget.Unhide(d, w).Ok);
        var sent = Assert.Single(w.Drive.Sent, x => x.Code == DriveIo.AtaPassThrough).In;
        // SET MAX ADDRESS EXT to the last sector, count 0: until the power goes.
        Assert.Equal((0x37, 0, 0), (sent[46], sent[41], sent[33]));
        Assert.Equal([0xAA, 0x89, 0x67, 0x45, 0x23, 0x01], new[] { sent[42], sent[43], sent[44], sent[34], sent[35], sent[36] }.Select(x => (int)x));
        Assert.True(Marked(f));
    }

    // ---------------------------------------------------------------- the methods

    [Fact]
    public void TheMethods()
    {
        static WipeMethods M(string bus, string media, AtaInfo? ata = null, NvmeInfo? nvme = null) => WipeMethods.For(new() { Disk = new() { BusType = bus, Media = media }, Ata = ata, Nvme = nvme });

        Assert.Equal(("random", ""), (M("SATA", "HDD").Default, M("SATA", "HDD").Note));
        Assert.Equal(["random", "dod3"], M("SATA", "HDD").Overwrite);
        Assert.Equal(("", "usb"), (M("USB", "SSD").Default, M("USB", "SSD").Note));
        Assert.Equal(["random-ssd"], M("USB", "SSD").Overwrite);
        Assert.Equal(("", "no-firmware"), (M("SATA", "SSD").Default, M("SATA", "SSD").Note));

        var all = M("NVMe", "", nvme: new(true, true, true, true, 0));
        Assert.Equal(["nvme-sanitize-crypto", "nvme-sanitize-block", "nvme-format-crypto", "nvme-format-erase", "nvme-reinit"], all.Firmware);
        Assert.Equal("nvme-sanitize-crypto", all.Default);
        // Without its sector format, Format is not offered.
        Assert.Equal(["nvme-reinit"], M("NVMe", "", nvme: new(false, false, true, true, -1)).Firmware);

        var ssd = new AtaInfo { SanitizeSupported = true, SanitizeBlock = true, SecuritySupported = true, EnhancedEraseSupported = true };
        Assert.Equal(["ata-sanitize-block", "ata-secure-enhanced", "ata-secure"], M("SATA", "SSD", ssd).Firmware);
        Assert.Equal("ata-sanitize-block", M("SATA", "SSD", ssd).Default);
        // A hard disk is overwritten, whatever it can do itself.
        Assert.Equal("random", M("SATA", "HDD", ssd).Default);

        var frozen = M("SATA", "SSD", new() { SecuritySupported = true, SecurityFrozen = true, SecurityEnabled = true });
        Assert.Equal(("", "all-blocked", "frozen"), (frozen.Default, frozen.Note, frozen.Blocked["ata-secure"]));
        Assert.False(frozen.Allows("ata-secure"));
        Assert.Equal("password", M("SATA", "SSD", new() { SecuritySupported = true, SecurityEnabled = true }).Blocked["ata-secure"]);
    }

    [Fact]
    public void TheTestDisks()
    {
        var all = WipeDisks.Read(new FakeStorage(Path.Combine(AppContext.BaseDirectory, "data", "viper", "disks.json")));
        Assert.Equal([0, 1, 2, 3, 4, 5], all.Select(d => d.Number));
        Assert.Equal([1], all.Where(d => WipeDisks.Why(d).Length > 0).Select(d => d.Number));
        Assert.Equal(["nvme-sanitize-crypto", "", "random", "", "", "nvme-sanitize-crypto"], all.Select(d => d.Number == 1 ? "" : WipeMethods.For(d).Default));
        Assert.Equal((12L * MiB, 0L), all[2].Hidden);
        Assert.Equal("Windows found on C:, computer name SHOP-PC-07", all[0].WindowsLine);
        Assert.Equal("3 partitions:  4 MB FAT32,  C: 50 MB NTFS \"Windows\",  7 MB NTFS", all[0].PartsLine);
        Assert.Equal("Disk 0: Samsung SSD 980 1TB (test), 64 MB, NVMe, with Windows \"SHOP-PC-07\"", all[0].Line);
        Assert.True(all[4].IdWeak);
        Assert.Equal("512-byte sectors, serial: the disk reports none", all[4].IdLine);
        // The other tools' test disks can be shown too.
        Assert.NotEmpty(WipeDisks.Read(new FakeStorage(Path.Combine(AppContext.BaseDirectory, "data", "disks.json"))));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(MiB - 1, 0)]
    [InlineData(MiB, 1)]
    [InlineData(20L * MiB, 20)]
    [InlineData(1L << 40, 256)]
    public void TheSampleReachesBothEnds(long size, int places)
    {
        var plan = WipeStream.Sample(size);
        Assert.Equal(places, plan.Count);
        if (places == 0) return;
        Assert.Equal((0, (size >> 20) - 1 << 20), (plan[0], plan[^1]));
        Assert.Equal(plan.Distinct().Order(), plan);
    }

    [Fact]
    public void TheStreamCanBeMadeAgain()
    {
        using var s = new WipeStream();
        byte[] a = new byte[WipeStream.Block], b = new byte[WipeStream.Block], c = new byte[WipeStream.Block];
        s.Fill(3, a);
        s.Fill(4, b);
        s.Fill(3, c);
        Assert.True(a.AsSpan().SequenceEqual(c));
        Assert.False(a.AsSpan(0, 64).SequenceEqual(b.AsSpan(0, 64)));
    }

    // ---------------------------------------------------------------- the drives' commands, byte for byte

    [Theory]
    [InlineData(true, 0x11, 0x43727970u)]
    [InlineData(false, 0x12, 0x426B4572u)]
    public void AtaSanitize(bool crypto, int feature, uint lba)
    {
        var d = new Drive();
        Assert.True(AtaDrive.StartSanitize(d, crypto).Ok);
        var (code, b) = Assert.Single(d.Sent);
        Assert.Equal((0x4D02Cu, 48), (code, b.Length));
        var expect = new byte[48];
        (expect[0], expect[2], expect[12], expect[24]) = (48, 1 | 8, 60, 48);
        (expect[34], expect[40], expect[42], expect[43], expect[44], expect[45], expect[46]) = ((byte)(lba >> 24), (byte)feature, (byte)lba, (byte)(lba >> 8), (byte)(lba >> 16), 0x40, 0xB4);
        Assert.Equal(expect, b);
    }

    [Fact]
    public void AtaSecureErase()
    {
        var d = new Drive();
        Assert.True(AtaDrive.SecureErase(d, true, "Viper1234", 900).Ok);
        Assert.Equal([0xF1, 0xF3, 0xF4], d.Sent.Select(x => (int)x.In[46]));
        var (set, erase) = (d.Sent[0].In, d.Sent[2].In);
        Assert.Equal((48 + 512, 1 | 4, 512), (set.Length, set[2], BinaryPrimitives.ReadInt32LittleEndian(set.AsSpan(8))));
        Assert.Equal((0, 2), (set[48], erase[48]));
        Assert.Equal("Viper1234\0", Encoding.ASCII.GetString(erase, 50, 10));
        Assert.Equal(900, BinaryPrimitives.ReadInt32LittleEndian(erase.AsSpan(12)));

        // The drive says no at the erase itself: the password is set by then.
        d = new() { Answer = (_, b) => b[46] = (byte)(b[46] == 0xF4 ? 0x51 : 0x50) };
        Assert.Equal((false, "erase unit", (byte)0x51, true), AtaDrive.SecureErase(d, false, "p", 60));
        Assert.Equal(0, d.Sent[2].In[48]);
        Assert.True(AtaDrive.Unlock(d, "p"));
        Assert.Equal([0xF2, 0xF6], d.Sent.TakeLast(2).Select(x => (int)x.In[46]));
    }

    [Fact]
    public void AtaIdentify()
    {
        var d = new Drive
        {
            Answer = (_, b) =>
            {
                void W(int word, int v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(48 + 2 * word), (ushort)v);
                switch (b[46])
                {
                    case 0xEC:
                        W(59, 0x1000 | 0x8000); W(82, 0x2 | 0x400); W(83, 0x400); W(89, 30); W(128, 0x1 | 0x8 | 0x20); W(100, 2000);
                        b[46] = 0x50;
                        break;
                    case 0x27: (b[42], b[43], b[46]) = (0xC3, 0x09, 0x50); break;
                }
            },
        };
        var a = AtaDrive.Identify(d)!;
        Assert.Equal((true, false, true), (a.SanitizeSupported, a.SanitizeCrypto, a.SanitizeBlock));
        Assert.Equal((true, true, true, false), (a.SecuritySupported, a.SecurityFrozen, a.EnhancedEraseSupported, a.SecurityLocked));
        Assert.Equal((60, 2000ul, 0x9C4ul), (a.EraseMinutes, a.UserSectors, a.NativeSectors));
        // Only questions were asked.
        Assert.Equal([0xEC, 0x27], d.Sent.Select(x => (int)x.In[46]));
        Assert.Null(AtaDrive.Identify(new Drive { FailCode = 50 }));
    }

    [Theory]
    [InlineData(true, 4 | 8)]
    [InlineData(false, 2 | 8)]
    public void NvmeSanitize(bool crypto, int cdw10)
    {
        var d = new Drive { Answer = (_, b) => b[16] = 1 };
        Assert.True(NvmeDrive.StartSanitize(d, crypto).Ok);
        Command(d, 0x84, 0, cdw10, 60);
    }

    [Theory]
    [InlineData(true, 3 | 2 << 9)]
    [InlineData(false, 3 | 1 << 9)]
    public void NvmeFormat(bool crypto, int cdw10)
    {
        var d = new Drive { Answer = (_, b) => b[16] = 1 };
        Assert.True(NvmeDrive.Format(d, crypto, 3).Ok);
        Command(d, 0x80, 0xFFFFFFFF, cdw10, 3600);
        Assert.False(NvmeDrive.Format(new Drive(), crypto, 3).Ok);
    }

    /// <summary>STORAGE_PROTOCOL_COMMAND with one 64-byte NVMe command and 64 bytes for an error.</summary>
    private static void Command(Drive d, byte opcode, uint nsid, int cdw10, int timeout)
    {
        var (code, b) = Assert.Single(d.Sent);
        Assert.Equal(0x2DD3C0u, code);
        var expect = new byte[208];
        void U(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(expect.AsSpan(at), v);
        U(0, 1); U(4, 84); U(8, 3); U(12, 0x80000000); U(24, 64); U(28, 64); U(40, (uint)timeout); U(44, 144); U(56, 1);
        expect[80] = opcode;
        U(84, nsid);
        U(120, (uint)cdw10);
        Assert.Equal(expect, b);
    }

    [Fact]
    public void NvmeThroughWindows()
    {
        var d = new Drive();
        Assert.True(NvmeDrive.Reinitialize(d).Ok);
        var (code, b) = Assert.Single(d.Sent);
        Assert.Equal(0x2D9640u, code);
        Assert.Equal(new byte[] { 16, 0, 0, 0, 16, 0, 0, 0, 0x58, 2, 0, 0, 0x12, 0, 0, 0 }, b);
        // Older Windows wants no input.
        d = new() { FailCode = 87 };
        NvmeDrive.Reinitialize(d);
        Assert.Equal([16, 0], d.Sent.Select(x => x.In.Length));
    }

    [Fact]
    public void NvmeIdentifyAndStatus()
    {
        var d = new Drive
        {
            Answer = (_, b) =>
            {
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), 40);
                if (b[0] == 49 && b[12] == 1) (b[48 + 328], b[48 + 256], b[48 + 524]) = (3, 2, 4);
                if (b[0] == 50) b[48 + 26] = 0x13;
                if (b[12] == 2) (b[48], b[49], b[50]) = (0, 0x80, 2);
            },
        };
        Assert.Equal(new NvmeInfo(true, true, true, true, 3), NvmeDrive.Identify(d));
        Assert.Equal(new SanitizeState(true, 50, true), NvmeDrive.SanitizeStatus(d));
        Assert.All(d.Sent, x => Assert.Equal(0x2D1400u, x.Code));
    }

    [Fact]
    public void ADrivesRefusalEndsTheWipe()
    {
        var (w, d, f) = Pretend(Virtual() with { BusType = "NVMe" });
        w.Around = new(true);
        w.Drive.FailCode = 50;
        d = d with { Nvme = new(true, false, false, false, 0) };
        var wipe = new Wipe(Job(d, "nvme-sanitize-crypto"), w);
        wipe.Run();
        Assert.Equal("NOT WIPED (the drive refused its own erase)", wipe.Status.Result);
        Assert.StartsWith("The drive refused its own erase (Sanitize): " + new Win32Exception(50).Message, wipe.Status.Message);
        Assert.Equal("online", w.Did[^1]);
        Assert.True(Marked(f));
    }

    [Fact]
    public void ADrivesOwnEraseThatChangedNothingIsCaught()
    {
        var (w, d, _) = Pretend(Virtual() with { BusType = "NVMe" });
        w.Around = new(true);
        // It takes the command, says "done", and the file is as before.
        w.Drive.Answer = (code, b) =>
        {
            if (code == DriveIo.ProtocolCommand) b[16] = 1;
            else (b[24], b[48 + 2]) = (40, 1);
        };
        d = d with { Nvme = new(true, false, false, false, 0) };
        var wipe = new Wipe(Job(d, "nvme-sanitize-crypto"), w) { PollEvery = TimeSpan.Zero };
        wipe.Run();
        Assert.Equal("NOT WIPED (the check found old data)", wipe.Status.Result);
        Assert.Equal(["offline", "OPEN FOR WRITING", "open for reading", "online"], w.Did);
    }

    [Theory]
    [InlineData(true, false, "WIPED", "3 of 4 places held data before the erase; none of them came back unchanged. PASSED. 1 of 4 places could not be read")]
    [InlineData(true, true, "NOT WIPED (the check found old data)", "3 of 3 places that held data came back UNCHANGED")]
    [InlineData(false, false, "WIPED, SAYS THE DRIVE (it could not be checked)", "the check cannot tell")]
    public void AFailingDriveIsStillToldToEraseItself(bool some, bool lies, string result, string check)
    {
        var (w, d, f) = Pretend(Virtual() with { BusType = "NVMe" });
        w.Around = new(true);
        // A locked range of a file gives an error to whoever else reads it.
        using var locked = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var bad = some ? 1 : 4 * MiB;
        locked.Lock(0, bad);
        w.Drive.Answer = (code, b) =>
        {
            if (code == DriveIo.ProtocolCommand)
            {
                b[16] = 1;
                locked.Unlock(0, bad);
                if (!lies) { locked.Write(new byte[4 * MiB]); locked.Flush(); }
            }
            else (b[24], b[48 + 2]) = (40, 1);
        };
        d = d with { Nvme = new(true, false, false, false, 0) };
        var wipe = new Wipe(Job(d, "nvme-sanitize-crypto"), w) { PollEvery = TimeSpan.Zero };
        wipe.Run();
        Assert.Equal(result, wipe.Status.Result);
        Assert.Contains(check, File.ReadAllText(Path.Combine(dir, "cert.txt")));
    }

    // ---------------------------------------------------------------- nothing else can write

    /// <summary>One line of Viper opens a disk for writing, and one line calls it. The window calls nothing that changes a disk.</summary>
    [Fact]
    public void ThereIsOneWayIn()
    {
        static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
        static List<string> Lines(string folder, string files, string pattern) => Directory.GetFiles(Path.Combine(Root(), "src", folder), files, SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")).SelectMany(f => File.ReadLines(f).Where(l => Regex.IsMatch(l, pattern)).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();

        var engine = Path.Combine("Generalmajor.Engine", "Viper");
        Assert.Equal("WipeTarget.Windows.cs", Assert.Single(Lines(engine, "*.cs", @"OpenWrite\(")).Split(':')[0]);
        Assert.StartsWith("WipeTarget.cs: var h = world.Open(number, true);", Assert.Single(Lines(engine, "*.cs", @"\.Open\([^)]*\btrue\b")));
        Assert.StartsWith("WipeTarget.cs: RandomAccess.Write(handle, data, at);", Assert.Single(Lines(engine, "*.cs", @"RandomAccess\.Write")));
        Assert.All(Lines(engine, "*.cs", @"SetOffline|SetReadOnly|Initialise\(|NewPartition|\.Format\(n,|Rescan"), l => Assert.StartsWith("WipeTarget.cs: ", l));
        Assert.Empty(Lines("Generalmajor.App", "Viper*.cs", @"OpenWrite|RawDisk|SetOffline|SetReadOnly|Initialise\(|NewPartition|storage\.(Format|Delete|Resize|SetLetter|SetActive)|PhysicalDrive|FileStream|File\.Open"));
        // The engine lets only its tests see inside.
        Assert.DoesNotContain("Generalmajor.App", File.ReadAllText(Path.Combine(Root(), "src", "Generalmajor.Engine", "Generalmajor.Engine.csproj")));
    }
}
