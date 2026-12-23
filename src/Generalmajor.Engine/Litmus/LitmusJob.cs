using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text;

namespace Generalmajor.Engine;

public enum LitmusWork { Probe, Fill, Fix, Restore }

/// <summary>How far a job is.</summary>
public sealed record LitmusStatus
{
    /// <summary>running, done, failed or stopped.</summary>
    public string State { get; init; } = "running";

    public string Phase { get; init; } = "Getting ready";
    public string Message { get; init; } = "";
    public int Percent { get; init; }

    /// <summary>Places probed, of about so many.</summary>
    public int Done { get; init; }
    public int Of { get; init; }

    public double WriteMBs { get; init; }
    public double ReadMBs { get; init; }
    public string Report { get; init; } = "";
    public LitmusProbeResult? Probe { get; init; }
    public LitmusFillResult? Fill { get; init; }
    public string Fix { get; init; } = "";
    public DateTime Updated { get; init; } = DateTime.Now;

    public bool Running => State == "running";
}

/// <summary>All that a job does to a drive goes through here: Windows' own for a real one, files for a pretend one.</summary>
public interface ILitmusHands
{
    bool Pretend { get; }

    /// <summary>Holds the disk's volumes while its raw blocks are written. A <see cref="LitmusRefusal"/> when one is in use.</summary>
    IDisposable Lock(Disk disk);

    ILitmusDevice Open(Disk disk);
    ILitmusStore Store(Disk disk, string letter);
    (int Code, string Said) Diskpart(string script);
}

public sealed class LitmusPretendHands(LitmusPretend pretend) : ILitmusHands
{
    private sealed class Nothing : IDisposable { public void Dispose() { } }

    public bool Pretend => true;
    public IDisposable Lock(Disk disk) => new Nothing();
    public ILitmusDevice Open(Disk disk) => new LitmusFileDevice(pretend, disk.Size);
    public ILitmusStore Store(Disk disk, string letter) => new LitmusPretendStore(Open(disk));
    public (int Code, string Said) Diskpart(string script) => throw new LitmusRefusal("A test drive is never given to diskpart.");
}

public sealed class LitmusWindowsHands : ILitmusHands
{
    public bool Pretend => false;

    public IDisposable Lock(Disk disk)
    {
        var paths = new List<string>();
        try
        {
            using var s = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\Microsoft\Windows\Storage"), new ObjectQuery("SELECT * FROM MSFT_Partition WHERE DiskNumber = " + disk.Number));
            using var all = s.Get();
            // The letter can be missing; the GUID path is always there.
            foreach (var p in all) paths.AddRange((p["AccessPaths"] as string[] ?? []).Where(a => a.StartsWith(@"\\?\Volume{", StringComparison.Ordinal)).Select(a => @"\\.\" + a[4..].TrimEnd('\\')));
        }
        catch (ManagementException e) { throw new LitmusRefusal($"Its volumes could not be listed ({e.Message.Trim()})."); }
        return new LitmusRawDevice.Volumes(paths);
    }

    public ILitmusDevice Open(Disk disk) => new LitmusRawDevice(disk.Number);

    public ILitmusStore Store(Disk disk, string letter) => new LitmusFolderStore(letter + @":\");

    public (int Code, string Said) Diskpart(string script)
    {
        var file = Path.Combine(Path.GetTempPath(), $"generalmajor-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, script, Encoding.ASCII);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "diskpart.exe"), ["/s", file]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var said = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, said);
        }
        finally { File.Delete(file); }
    }
}

/// <summary>One piece of work on one drive, with every check again right before anything is written.</summary>
public sealed class LitmusJob(LitmusWork work, LitmusDrive drive, IStorage storage, bool isPe, ILitmusHands hands)
{
    private readonly CancellationTokenSource stop = new();
    private volatile LitmusStatus status = new();

    /// <summary>The test drives' files, reports and journals.</summary>
    public static string PretendDir => Path.Combine(Path.GetTempPath(), "generalmajor-fakecheck");

    public LitmusWork Work => work;
    public LitmusStatus Status => status;
    public DateTime Start { get; private set; } = DateTime.Now;

    /// <summary>The probe of this same drive: a fill test and a fix need it.</summary>
    public LitmusProbeResult? Probe { get; init; }

    public required string JournalPath { get; init; }
    public required string ReportDir { get; init; }
    public string LogPath { get; init; } = "";
    public string RunOn { get; init; } = "";

    /// <summary>The fix and putting blocks back: what had to be typed, and what was.</summary>
    public string Code { get; init; } = "";
    public string Typed { get; init; } = "";

    public long FileBytes { get; init; } = 1 << 30;

    /// <summary>A test's pretend look at the PC's disks.</summary>
    internal LitmusDiskMap? Look { get; init; }

    /// <summary>A fill test goes on after its window closes, until its test files are gone.</summary>
    public void Begin()
    {
        Start = DateTime.Now;
        new Thread(() => Run()) { IsBackground = work != LitmusWork.Fill, Name = "Litmus" }.Start();
    }

    /// <summary>Stops a fill test.</summary>
    public void Stop() => stop.Cancel();

    private void Say(Func<LitmusStatus, LitmusStatus> change) => status = change(status) with { Updated = DateTime.Now };

    private void Phase(string text)
    {
        Log(text);
        Say(s => s with { Phase = text });
    }

    private void Log(string text)
    {
        if (LogPath.Length == 0) return;
        try { File.AppendAllText(LogPath, $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  {text}\r\n", Encoding.ASCII); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public LitmusStatus Run()
    {
        (string State, string Message) end;
        try { end = Go(drive.Disk); }
        catch (LitmusRefusal e) { end = ("failed", "Nothing was written. " + e.Message); }
        catch (Exception e)
        {
            Log("ERROR: " + e);
            end = ("failed", "The check stopped on an error: " + e.Message + (LogPath.Length > 0 ? $" (log: {LogPath})" : ""));
        }
        Log($"end: {end.State}: {end.Message}");
        Say(s => s with { State = end.State, Message = end.Message, Percent = 100 });
        return status;
    }

    private (string State, string Message) Go(Disk d)
    {
        foreach (var dir in new[] { Path.GetDirectoryName(LogPath), Path.GetDirectoryName(JournalPath) }) if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
        Log($"start: {work} on disk {d.Number} ({d.Model})");
        if (storage.IsTest && !hands.Pretend) return ("failed", "Nothing was written: a test job without a test file never goes to a real disk.");
        // Before the note and after it: two tools that start at once both see each other, and both stop.
        Free(d);
        var noted = false;
        try { InUse.Set("fakecheck", d, Doing, true); noted = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("could not write the in-use note: " + e.Message); }
        try
        {
            Free(d);
            if (drive.Refuse.Count > 0) throw new LitmusRefusal(drive.Refuse[0]);
            if (!hands.Pretend)
            {
                Phase("Checking it is the same drive");
                if (Litmus.SameDrive(storage, drive, isPe, Look) is { Length: > 0 } why) throw new LitmusRefusal(why);
            }
            return work switch { LitmusWork.Probe => DoProbe(d), LitmusWork.Fill => DoFill(d), LitmusWork.Fix => DoFix(d), _ => DoRestore(d) };
        }
        finally { if (noted) InUse.Clear("fakecheck", d.Number); }
    }

    private static void Free(Disk d)
    {
        if (InUse.Writing(d) is { Length: > 0 } busy) throw new LitmusRefusal(busy);
    }

    private string Doing => work switch
    {
        LitmusWork.Probe => "checking its real size (it writes test blocks and puts them back)",
        LitmusWork.Fill => "filling it with test files",
        LitmusWork.Fix => "making it usable at its real size (this erases it)",
        _ => "putting saved blocks back on it",
    };

    private void NotOnTheDrive(Disk d, string path)
    {
        if (!hands.Pretend && Path.GetFullPath(path) is var p && d.Letters.Any(l => p.StartsWith(l + ":", StringComparison.OrdinalIgnoreCase))) throw new LitmusRefusal($"{p} would be on the drive itself.");
    }

    private (string, string) DoProbe(Disk d)
    {
        NotOnTheDrive(d, JournalPath);
        if (File.Exists(JournalPath)) throw new LitmusRefusal($"A quick probe on this drive was interrupted. The blocks it had saved are in {JournalPath}. Put them back before anything else.");
        Phase("Probing the real size");
        LitmusProbeResult r;
        using (hands.Lock(d))
        {
            using (var device = hands.Open(d))
            {
                Log($"opened, {device.Length} bytes");
                r = LitmusProbe.Run(device, JournalPath,
                    t => { Log(t); Say(s => s with { Message = t }); },
                    (n, of) => Say(s => s with { Done = n, Of = of, Percent = 100 * n / Math.Max(1, of) }));
                Phase("Letting go of the drive");
            }
        }
        Log($"probe returned: {r.Verdict}, {r.Tests} places; {r.RestoreNote}");
        Say(s => s with { Probe = r });
        return (r.Verdict == "error" ? "failed" : "done", LitmusReport.Verdict(r, null) + Save(r, null, ""));
    }

    private (string, string) DoFill(Disk d)
    {
        if (Litmus.FillGate(drive, Probe) is { Length: > 0 } gate) throw new LitmusRefusal(gate);
        if (!hands.Pretend && storage.Again(d.Number)?.Letters.Contains(drive.Letter) != true) throw new LitmusRefusal($"{drive.Letter}: is not on disk {d.Number} any more. Look for drives again.");
        Phase("Fill test");
        LitmusFillResult r;
        using (var store = hands.Store(d, drive.Letter))
        {
            r = LitmusFill.Run(store, FileBytes, stop: stop.Token, progress: p => Say(s => s with
            {
                Phase = p.Writing ? "Writing and checking" : "Reading everything back", Percent = p.Of > 0 ? (int)(100 * p.Done / p.Of) : 0, WriteMBs = Math.Round(p.WriteMBs, 1), ReadMBs = Math.Round(p.ReadMBs, 1),
                Message = $"{Litmus.Size(p.Done)} of {Litmus.Size(p.Of)}",
            }));
            Phase("Removing the test files");
        }
        Log($"fill returned: {r.Verdict}, {r.Written} bytes written");
        Say(s => s with { Fill = r });
        return (r.Verdict switch { "stopped" => "stopped", "error" => "failed", _ => "done" }, LitmusReport.Verdict(Probe, r) + Save(Probe, r, ""));
    }

    private void CodeTyped()
    {
        if (Code.Length == 0 || Typed != Code) throw new LitmusRefusal("The code was not typed.");
    }

    private (string, string) DoFix(Disk d)
    {
        if (Probe is not { Verdict: "fake" } probe || probe.Claimed != d.Size) throw new LitmusRefusal("The quick probe has not found this drive to be a fake.");
        CodeTyped();
        var plan = Litmus.Fix(d.Number, probe.Real);
        Phase("Making it usable at the real size");
        if (hands.Pretend)
        {
            var note = "Test drive: diskpart was not run. It would run: " + plan.Script.Replace("\r\n", "; ");
            Say(s => s with { Fix = note });
            return ("done", note + Save(probe, null, note));
        }
        Log("running diskpart");
        var (code, said) = hands.Diskpart(plan.Script);
        Log($"diskpart exit {code}\r\n{said}");
        var ok = code == 0 && said.Contains("successfully formatted", StringComparison.OrdinalIgnoreCase);
        var text = ok ? $"One {plan.FileSystem} partition of {plan.SizeMB} MB, label {plan.Label}. The drive still says its false size; only the partition is the real size."
            : $"diskpart did not finish (exit {code}): " + string.Join(' ', said.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).TakeLast(3));
        Say(s => s with { Fix = text });
        return (ok ? "done" : "failed", text + Save(probe, null, text));
    }

    /// <summary>The blocks of an interrupted probe, from its journal.</summary>
    private (string, string) DoRestore(Disk d)
    {
        CodeTyped();
        Phase("Putting the saved blocks back");
        var saved = LitmusJournal.Read(JournalPath);
        if (saved.Claimed != d.Size) return ("failed", "Nothing was written: this journal belongs to a drive of another size.");
        int written, bad;
        using (hands.Lock(d))
        using (var device = hands.Open(d))
        {
            Log($"restore: {saved.Items.Count} saved blocks");
            // Past the real size of a fake nothing is kept, so nothing is checked there.
            var fake = Probe is { Verdict: "fake" or "damaged" } ? Probe : null;
            (written, bad) = LitmusJournal.Restore(device, saved.Items, fake?.Module ?? 0, fake?.Real ?? 0);
            Phase("Letting go of the drive");
        }
        if (bad > 0)
        {
            // Out of the way of a new probe, which can tell what is wrong with the drive, but never lost.
            var kept = $"{JournalPath}.not-back-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(JournalPath, kept); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("the journal could not be renamed: " + e.Message); kept = JournalPath; }
            return ("failed", $"{bad} of the {written} saved blocks did not read back as they were saved, so files on this drive may be damaged. The drive is failing, or it is a fake that holds less than it says: a quick probe tells which. The saved blocks are kept in {kept}.");
        }
        try { File.Move(JournalPath, JournalPath + ".done", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("the journal could not be renamed: " + e.Message); }
        return ("done", $"Put back {written} saved blocks from {JournalPath}." + (saved.Torn ? " The last record was cut off and was left out." : ""));
    }

    /// <summary>The report, always and by itself. A word when it could not be saved.</summary>
    private string Save(LitmusProbeResult? probe, LitmusFillResult? fill, string fix)
    {
        Phase("Saving the report");
        try
        {
            NotOnTheDrive(drive.Disk, ReportDir);
            Directory.CreateDirectory(ReportDir);
            var p = Path.Combine(ReportDir, Litmus.ReportName(drive.Disk));
            File.WriteAllText(p, LitmusReport.Text(drive.Disk, probe, fill, fix, RunOn), Encoding.ASCII);
            Say(s => s with { Report = p });
            Log("report saved: " + p);
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or LitmusRefusal)
        {
            Log("report NOT saved: " + e.Message);
            return " The report could not be saved: " + e.Message;
        }
    }
}
