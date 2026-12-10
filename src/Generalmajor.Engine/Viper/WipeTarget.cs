using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>One wipe of one disk, as it was confirmed.</summary>
public sealed record WipeJob(WipeDisk Disk, string Method, WipeConsent Consent, string CertPath)
{
    public bool FullCheck { get; init; }

    /// <summary>The HPA was unhidden for it.</summary>
    public bool HpaUnhidden { get; init; }
}

/// <summary>Where this program runs, and which disks belong to the rescue stick.</summary>
/// <param name="Live">The running system is a rescue stick's: only then may a real disk be wiped.</param>
internal sealed record Surroundings(bool Live)
{
    public IReadOnlyCollection<string> StickLetters { get; init; } = [];
    public IReadOnlyCollection<int> StickDisks { get; init; } = [];
    public string SourceLetter { get; init; } = "";
    public IReadOnlyCollection<int> SourceDisks { get; init; } = [];

    /// <summary>The drive this program was started from.</summary>
    public string OwnLetter { get; init; } = "";
}

/// <summary>The PC's disks. Windows' own are the private class in <see cref="WipeTarget"/>; tests have pretend ones, whose handles are files.</summary>
internal interface IWipeWorld
{
    /// <summary>The disks as they are this moment; with each, why its partitions could not be read (or '').</summary>
    (Surroundings Around, IReadOnlyList<(Disk Disk, string PartsFailed)> Disks) Look();

    IStorage Storage { get; }

    SafeFileHandle Open(int number, bool write);

    IDrive Drive(SafeFileHandle handle);
}

/// <summary>
/// The one place in Viper where a disk is opened for writing. Only <see cref="Open"/> makes one of these, after every check: the code typed and counted down, the same disk as was confirmed, not the stick, not the source, not the running
/// system, not in use, and OUTSIDE THE RESCUE STICK NOTHING BUT A VIRTUAL TEST DISK. There is no switch for that rule. Everything that writes to the disk goes through <see cref="Write"/> or <see cref="Commands"/>.
/// </summary>
internal sealed partial class WipeTarget : IDisposable
{
    private const string Nothing = " NOT WIPED, nothing written.";
    private const string VirtualBus = "File Backed Virtual";
    private const int VirtualBusCode = 15;

    private readonly SafeFileHandle handle;
    private readonly WipeJob job;
    private readonly IWipeWorld? world;

    private WipeTarget(SafeFileHandle handle, long size, WipeJob job, IWipeWorld? world) => (this.handle, Size, this.job, this.world) = (handle, size, job, world);

    public long Size { get; }

    /// <summary>A test disk's file.</summary>
    public bool IsFile => world is null;

    public IDrive Commands => world?.Drive(handle) ?? throw new InvalidOperationException("A test disk takes no commands.");

    public void Write(ReadOnlySpan<byte> data, long at)
    {
        if (at < 0 || at + data.Length > Size) throw new ArgumentOutOfRangeException(nameof(at));
        RandomAccess.Write(handle, data, at);
    }

    public int Read(Span<byte> into, long at)
    {
        var got = 0;
        while (got < into.Length && RandomAccess.Read(handle, into[got..], at + got) is > 0 and var r) got += r;
        return got;
    }

    /// <summary>The same disk anew, for reading only: nothing cached from before can answer.</summary>
    public WipeTarget Again() => new(world is null ? File.OpenHandle(job.Disk.Target, share: FileShare.ReadWrite) : world.Open(job.Disk.Number, false), Size, job, world);

    /// <summary>Closes it, and brings a real disk back online, whatever happened.</summary>
    public void Release(Action<string> log)
    {
        handle.Dispose();
        if (world is not null) Online(world, job.Disk.Number, log);
    }

    public void Dispose() => handle.Dispose();

    // ---------------------------------------------------------------- the checks

    /// <summary>Why a disk may not be wiped, the strongest reason first.</summary>
    internal static IReadOnlyList<string> Refusals(Disk d, string partsFailed, Surroundings s)
    {
        var no = new List<string>();
        var stick = s.StickDisks.Contains(d.Number) || d.Letters.Any(s.StickLetters.Contains);
        if (stick) no.Add(Words.Why("stick"));
        if (partsFailed.Length > 0) no.Add($"Its partitions could not be read ({partsFailed.Trim()}), so Viper cannot tell whether this is the IanitorPE stick. Press \"Look again\".");
        if (!stick && s.SourceLetter.Length > 0 && (d.Letters.Contains(s.SourceLetter) || s.SourceDisks.Contains(d.Number))) no.Add(Words.Why("source"));
        if (d.Letters.Contains("X")) no.Add(Words.Why("running"));
        if (d.IsBoot || d.IsSystem) no.Add(Words.Why("system"));
        if (!s.Live && d.BusType != VirtualBus) no.Add(Words.Why("outside", "wipe"));
        if (s.OwnLetter.Length > 0 && s.OwnLetter != "X" && d.Letters.Contains(s.OwnLetter)) no.Add("This program was started from this disk.");
        if (d.NoMedia) no.Add("No media in this drive.");
        return no;
    }

    /// <summary>Whether the running system is a rescue stick's. Anything that cannot be read counts as no. The environment is never asked: it can be set by whoever starts the program.</summary>
    internal static bool IsLive(bool miniNt, string startOptions, string systemFolder) =>
        systemFolder.StartsWith(@"X:\", StringComparison.OrdinalIgnoreCase) && (miniNt || Regex.IsMatch(startOptions, @"(^|[\s/])MININT(\s|$)", RegexOptions.IgnoreCase));

    private static string Busy(WipeDisk d) => InUse.Writing(d.Disk) is { Length: > 0 } t ? $"Disk {d.Number}: {t}{Nothing}" : "";

    /// <summary>Right before the first write: the disk under this number is still the one that was confirmed, nothing uses it, and it may still be wiped. '' when so.</summary>
    /// <param name="offline">The disk has been taken offline: it may not list its partitions any more.</param>
    internal static string StillSame(WipeDisk was, IWipeWorld world, bool offline, Action<string> log)
    {
        if (Busy(was) is { Length: > 0 } busy) return busy;
        var (around, disks) = world.Look();
        var found = disks.Where(x => x.Disk.Number == was.Number).ToList();
        if (found.Count == 0) return $"Disk {was.Number} is gone.{Nothing}";
        var (now, failed) = found[0];
        var old = was.Disk;
        var diff = new List<string>();
        if (found.Count > 1) diff.Add("number");
        if (now.UniqueId != old.UniqueId) diff.Add("unique id");
        if (now.Serial.Trim() != old.Serial.Trim()) diff.Add("serial");
        if (now.Size != old.Size) diff.Add("size");
        if (now.Model != old.Model) diff.Add("model");
        if (now.BusType != old.BusType) diff.Add("connection");
        if (failed.Length > 0)
        {
            if (offline) log("The partition layout could not be read again while the disk is offline; it matched just before.");
            else diff.Add("partitions (could not be read)");
        }
        else if ((was with { Disk = now }).Layout != was.Layout) diff.Add("partition layout");
        if (diff.Count > 0) return $"Disk {was.Number} is not the disk you confirmed any more ({string.Join(", ", diff)} changed: a disk was plugged in or out).{Nothing}";
        return Refusals(now, offline ? "" : failed, around) is { Count: > 0 } no ? no[0] + Nothing : "";
    }

    /// <summary>A test job writes to an ordinary file and to nothing else.</summary>
    internal static string FileWhy(WipeDisk d)
    {
        if (d.Target.Length == 0) return "The test job names no target file." + Nothing;
        var full = Path.GetFullPath(d.Target);
        if (d.Target.StartsWith(@"\\", StringComparison.Ordinal) || !Regex.IsMatch(full, @"^[A-Za-z]:\\") || d.Target.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
            return $"A test job may only write to a file, and this one names a device ({d.Target}).{Nothing}";
        var f = new FileInfo(full);
        if (f.Exists && (f.Length != d.Disk.Size || f.LinkTarget is not null)) return $"The test job's target ({d.Target}) is not a file of the test disk's size.{Nothing}";
        return "";
    }

    // ---------------------------------------------------------------- the one way in

    /// <summary>Runs every check, and only then opens the disk (or the test disk's file) for writing. Null, and why, when it may not be wiped: then nothing was written.</summary>
    public static (WipeTarget? Target, string Why) Open(WipeJob job, Action<string> log, IWipeWorld? test = null)
    {
        var d = job.Disk;
        if (!job.Consent.Take(d)) return (null, "The code was not typed, or the countdown did not end." + Nothing);
        if (!WipeMethods.For(d).Allows(job.Method)) return (null, $"Disk {d.Number} cannot be wiped with this method ({job.Method}).{Nothing}");
        if (d.Refuse.Count > 0) return (null, d.Refuse[0] + Nothing);
        if (!d.Fake) return OpenDisk(job, log, test ?? new Windows());

        if (FileWhy(d) is { Length: > 0 } no) return (null, no);
        if (Busy(d) is { Length: > 0 } busy) return (null, busy);
        if (!File.Exists(d.Target)) using (var f = File.Create(d.Target)) f.SetLength(d.Disk.Size);
        return (new(File.OpenHandle(d.Target, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.WriteThrough), d.Disk.Size, job, null), "");
    }

    private static (WipeTarget? Target, string Why) OpenDisk(WipeJob job, Action<string> log, IWipeWorld world)
    {
        var (d, n) = (job.Disk, job.Disk.Number);
        if (StillSame(d, world, false, log) is { Length: > 0 } why) return (null, why);
        if (d.IdWeak) log("This disk reports no serial and no unique id: it was matched by model, connection, size and partition layout, checked again right before it was opened.");
        SafeFileHandle? h = null;
        try
        {
            // Offline closes its volumes, so nothing else writes to it meanwhile. A disk that does not go offline is not wiped.
            if (Offline(world, n, log) is { Length: > 0 } off) why = $"The disk could not be taken offline ({off}), so other programs could still write to it.{Nothing}";
            else if ((why = StillSame(d, world, true, log)).Length == 0) (h, why) = OpenChecked(world, n, world.Look().Around.Live);
            if (h is null)
            {
                Online(world, n, log);
                return (null, why);
            }
            var (size, length) = (d.Disk.Size, DriveIo.Length(world.Drive(h)));
            if (length > 0 && length != size)
            {
                log(FormattableString.Invariant($"Windows now reports {length:N0} bytes (the card said {size:N0}); the wipe uses the new size."));
                size = length;
            }
            return (new(h, size, job, world), "");
        }
        catch
        {
            h?.Dispose();
            Online(world, n, log);
            throw;
        }
    }

    /// <summary>The last check, on the open handle itself: what is behind it, in Windows' own word. Only a virtual disk passes outside the rescue stick. No other line opens a disk for writing.</summary>
    private static (SafeFileHandle? Handle, string Why) OpenChecked(IWipeWorld world, int number, bool live)
    {
        var h = world.Open(number, true);
        if (live || DriveIo.Bus(world.Drive(h)) == VirtualBusCode) return (h, "");
        h.Dispose();
        return (null, Words.Why("outside", "wipe") + Nothing);
    }

    private static string Offline(IWipeWorld world, int n, Action<string> log)
    {
        try
        {
            if (world.Storage.Again(n) is not { } d) return $"disk {n} is gone";
            if (d.IsReadOnly)
            {
                world.Storage.SetReadOnly(n, false);
                log("Cleared the disk's read-only flag.");
            }
            if (!d.IsOffline) world.Storage.SetOffline(n, true);
            if (world.Storage.Again(n) is not { IsOffline: true }) return "Windows did not take the disk offline.";
            log("Took the disk offline (its volumes are closed, so nothing else can write to it).");
            return "";
        }
        catch (Exception e)
        {
            log("Could not change the disk's online state: " + e.Message);
            return e.Message;
        }
    }

    private static void Online(IWipeWorld world, int n, Action<string> log)
    {
        try
        {
            world.Storage.SetOffline(n, false);
            log("Brought the disk back online.");
        }
        catch (Exception e) { log("Could not change the disk's online state: " + e.Message); }
    }

    // ---------------------------------------------------------------- the two small changes besides a wipe

    /// <summary>Shows a drive's hidden end (HPA) until the PC is switched off. Nothing on the drive changes for good; it is refused like a wipe all the same.</summary>
    internal static (bool Ok, string Text) Unhide(WipeDisk d, IWipeWorld? test = null)
    {
        if (d.Fake) return (true, "");
        var world = test ?? new Windows();
        if (d.Ata is not { } ata || ata.NativeSectors <= ata.UserSectors) return (false, $"Disk {d.Number} has no hidden area.");
        if (StillSame(d, world, false, _ => { }) is { Length: > 0 } why) return (false, why);
        try
        {
            var (h, no) = OpenChecked(world, d.Number, world.Look().Around.Live);
            if (h is null) return (false, no);
            using (h) if (!AtaDrive.Unhide(world.Drive(h), ata.NativeSectors)) return (false, $"Disk {d.Number} refused to unhide its hidden area.");
            world.Storage.Rescan();
            return (true, $"Disk {d.Number}: the hidden area is visible until the PC is switched off. Its card now shows the full size.");
        }
        catch (System.ComponentModel.Win32Exception e) { return (false, "Could not unhide: " + e.Message); }
    }

    /// <summary>A wiped disk made usable: GPT, and one empty NTFS partition named "Wiped" and the date.</summary>
    internal static (bool Ok, string Text) MakeUsable(WipeDisk d, IWipeWorld? test = null)
    {
        var n = d.Number;
        if (InUse.Writing(d.Disk) is { Length: > 0 } busy) return (false, $"Disk {n} was not changed. {busy}");
        if (d.Fake) return (true, "Test disk: a real disk would now get GPT + an empty NTFS partition.");
        var world = test ?? new Windows();
        var (around, disks) = world.Look();
        if (disks.Where(x => x.Disk.Number == n).Select(x => x.Disk).ToList() is not [var now] || now.UniqueId != d.Disk.UniqueId || now.Serial.Trim() != d.Disk.Serial.Trim() || now.Model != d.Disk.Model || now.BusType != d.Disk.BusType)
            return (false, $"Disk {n} is not the wiped disk any more. Nothing was done.");
        if (Refusals(now, "", around) is { Count: > 0 } no) return (false, no[0] + " Nothing was done.");
        // Anything on it now was put there after the wipe.
        if (now.Letters.Any()) return (false, $"Disk {n} has partitions again. Nothing was done.");
        try
        {
            var s = world.Storage;
            if (now.IsOffline) s.SetOffline(n, false);
            if (now.IsRaw) s.Initialise(n, true);
            s.NewPartition(n);
            if (s.Again(n)?.Partitions.MaxBy(p => p.Size) is { } made) s.Format(n, made.Number, "NTFS", $"Wiped {DateTime.Now:yyyy-MM-dd}");
            return (true, "Made usable: one empty NTFS partition (GPT).");
        }
        catch (StorageException e) { return (false, "Could not make it usable: " + e.Message); }
    }
}
