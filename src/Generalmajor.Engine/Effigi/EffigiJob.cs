using System.Security.Cryptography;
using System.Text;

namespace Generalmajor.Engine;

public sealed record EffigiStep(string Step, bool Ok, string Message);

/// <summary>What was asked for. The disks as they were picked: the job looks at them again before it does anything.</summary>
public sealed record EffigiRequest
{
    public required EffigiDisk Old { get; init; }

    /// <summary>Null when the copy goes into an image file.</summary>
    public EffigiDisk? New { get; init; }

    public string NewImage { get; init; } = "";
    public string Root { get; init; } = "";
    public bool EveryByte { get; init; }
    public bool Fresh { get; init; }

    /// <summary>Every byte: the From disk read a second time afterwards and compared with the copy. Used space into an image file (<see cref="EffigiJob.ReadsBack"/>): the copy read back and compared with what was read from the From disk.</summary>
    public bool Verify { get; init; }

    /// <summary>Goes on with the disks of an earlier run, without picking them again.</summary>
    public bool GoingOn { get; init; }

    public string Notes { get; init; } = "";

    /// <summary>How small a .zst file or a Clonezilla image is packed: fast, normal or best.</summary>
    public string Level { get; init; } = "normal";

    /// <summary>How an E01 is made, and what is stored inside it. <see cref="Notes"/> are stored there too.</summary>
    public EffigiEvidence Ewf { get; init; } = new();

    /// <summary>A .vmdk as ESXi takes it.</summary>
    public bool Esxi { get; init; }

    /// <summary>Stream directly into .img.zst without a raw working copy (falls back to a working copy if the From disk has read errors).</summary>
    public bool StreamZstd { get; init; }

    public Func<IReadOnlyList<EffigiVolume>> Volumes { get; init; } = () => [];
}

/// <summary>One copy, from the checks to the report. It runs in a thread of its own; the window reads its properties.</summary>
public sealed partial class EffigiJob(IStorage storage, EffigiRequest ask)
{
    private sealed class End(string state, string message) : Exception(message) { public string State => state; }

    private const string StoppedText = "Stopped. What was copied is kept. To go on, press Go on. The To disk stays hidden from Windows until the copy is finished.";

    private EffigiDisk old = ask.Old, to = ask.New ?? ask.Old;
    private string log = "", stopText = "Stopped. Nothing was copied.";
    private readonly List<string> held = [];
    private readonly List<int> noted = [];
    private readonly List<EffigiStep> evidence = [];
    private readonly Lock progressGate = new();
    private bool readOnlySet, filled, live;
    private volatile string state = "running", phase = "Getting ready", area = "", message = "";
    private EffigiProgress progress = new(0, 0, 0);

    /// <summary>The seam: how a disk or an image file is opened.</summary>
    public Func<EffigiDisk, bool, IEffigiMedium> Open { get; init; } = EffigiMedium.Open;

    /// <summary>The disks, looked at again right before the work.</summary>
    internal Func<IReadOnlyList<EffigiDisk>> Disks { get; init; } = () => EffigiDisk.All(storage);

    internal Func<EffigiDisk, (bool Ok, string Message)>? DeviceCheck { get; init; }

    public Func<string, string, (int Code, string Said)> Bcdboot { get; init; } = RunBcdboot;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>After Windows has been told of a change.</summary>
    internal TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>running, done, failed, stopped or quiet.</summary>
    public string State { get => state; private set => state = value; }

    public string Phase { get => phase; private set => phase = value; }
    public string Area { get => area; private set => area = value; }
    public string Message { get => message; private set => message = value; }
    public string Folder { get; private set; } = "";
    public string ReportFile { get; private set; } = "";

    /// <summary>The report beside an E01.</summary>
    public string EwfReportFile { get; private set; } = "";

    public DateTime Started { get; } = DateTime.Now;
    public IReadOnlyList<EffigiStep> Steps { get; private set; } = [];
    public EffigiPlan? Plan { get; private set; }
    public EffigiMap? Map { get; private set; }
    public EffigiDisk Old => old;
    public EffigiDisk To => to;

    public EffigiProgress Progress
    {
        get
        {
            lock (progressGate) return live && Map is { } m && Plan is { } p ? EffigiProgress.Of(m, p.Domain) : progress;
        }
        private set
        {
            lock (progressGate) progress = value;
        }
    }

    private void SetLive(bool on)
    {
        lock (progressGate)
        {
            if (!on && live && Map is { } m && Plan is { } p) progress = EffigiProgress.Of(m, p.Domain);
            live = on;
        }
    }

    public static string MissingRoot(string what) =>
        Pc.IsPe ? $"The IanitorPE stick was not found. The {what} saves its progress and logs on the stick, so it cannot start without it. Plug the stick in and press Look again."
        : $"No folder was set for Effigi's progress and logs, so the {what} cannot start.";

    public string LogFile => log;

    private void Log(string text)
    {
        held.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}\r\n");
        if (log.Length == 0) return;
        try { File.AppendAllText(log, string.Concat(held)); held.Clear(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Doing(string phase, string area = "") => (Phase, Area) = (phase, area);

    private static End Failed(string why) => new("failed", why);

    public string Run(CancellationToken stop = default)
    {
        string state, message;
        try
        {
            try
            {
                if (old.ImageFile.Length > 0 && ask.NewImage.Length > 0) Convert(stop); else Copy(stop);
                throw new InvalidOperationException("no end");
            }
            catch (End e) { (state, message) = (e.State, e.Message); }
            catch (OperationCanceledException) { (state, message) = ("stopped", stopText); }
            catch (EffigiQuietException) { (state, message) = ("quiet", "The From disk stopped answering. Let it cool, then press Go on: the copy goes on from where it stopped."); }
            catch (Exception e)
            {
                Log("ERROR " + e);
                (state, message) = ("failed", $"The copy stopped with an error: {e.Message.TrimEnd('.')}. Open the log for the details.");
            }
            message = Leave(state, message);
        }
        catch (Exception e) { (state, message) = ("failed", $"The copy stopped with an error: {e.Message.TrimEnd('.')}. Open the log for the details."); }
        Message = message;
        State = state;
        return state;
    }

    /// <summary>On every way out: the notes taken away, the From disk writable again if it was, the report.</summary>
    private string Leave(string state, string message)
    {
        SetLive(false);
        foreach (var n in noted) InUse.Clear("effigi", n);
        if (readOnlySet)
        {
            restored = SetBack();
            Log("From disk: " + restored);
            if (!restored.StartsWith("set back", StringComparison.Ordinal)) message += " Warning: " + restored;
        }
        if (state is "done" or "failed" && unpacked.Length > 0) Delete(unpacked, unpacked + ".ok");
        if (noted.Contains(to.Number)) InUse.SayChanged("effigi", to.Number);
        if (state is "done" or "failed" && hashing && Folder.Length > 0)
            try { ReportFile = WriteReport(state, message); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("report not written: " + e.Message); }
        Log($"END {state} - {message}");
        return message;
    }

    private string restored = "", readOnly = "";
    private bool hashing;

    private string SetBack()
    {
        try
        {
            storage.SetReadOnly(old.Number, false);
            return storage.Again(old.Number) is { IsReadOnly: false } ? "set back: the From disk is writable in Windows again, as it was"
                : $"Disk {old.Number} is still read-only in Windows. Set it back with Disk Generalmajor or diskpart (attributes disk clear readonly).";
        }
        catch (Exception e) { return $"Disk {old.Number} could not be set back from read-only ({e.Message.Trim().TrimEnd('.')}). Set it back with diskpart (attributes disk clear readonly)."; }
    }

    private void SetReadOnly()
    {
        if (old.IsFile) { readOnly = "an image file: Effigi opens it for reading only and never writes to it"; return; }
        if (storage.Again(old.Number) is not { } now) readOnly = $"NOT set read-only: Windows could not be asked about disk {old.Number}. Effigi's own tools only read the From disk, but Windows was not stopped from writing to it.";
        else if (now.IsReadOnly) readOnly = "was already read-only in Windows; left as it was";
        else
        {
            try
            {
                storage.SetReadOnly(old.Number, true);
                readOnlySet = true;
                Thread.Sleep(300);
                readOnly = storage.Again(old.Number) is { IsReadOnly: true } ? "set read-only in Windows for this job; it is set back when the job ends"
                    : $"NOT set read-only: Windows did not keep the read-only setting on disk {old.Number}. Effigi's own tools only read the From disk, but Windows was not stopped from writing to it.";
            }
            catch (StorageException e) { readOnly = $"NOT set read-only: could not be set read-only ({e.Message.Trim().TrimEnd('.')}). Effigi's own tools only read the From disk, but Windows was not stopped from writing to it."; }
        }
        Log("From disk read-only: " + readOnly);
    }

    private void Note(EffigiDisk d, string doing, bool writes)
    {
        if (d.IsFile) return;
        try { InUse.Set("effigi", d.Disk, doing, writes); noted.Add(d.Number); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("in-use note not written: " + e.Message); }
    }

    private void Copy(CancellationToken stop)
    {
        // ---- the same two disks as were picked
        Doing("Checking the disks");
        var disks = Disks();
        if (ask.Old.ImageFile.Length > 0)
        {
            var (image, why) = EffigiImages.Source(ask.Old.ImageFile);
            old = image ?? throw Failed($"The From image cannot be read: {why} Nothing was done.");
        }
        else old = disks.FirstOrDefault(d => d.Number == ask.Old.Number) ?? throw Failed("The From disk or the To disk is no longer there. Nothing was done.");
        var image_ = ask.NewImage.Length > 0;
        to = image_ ? EffigiImages.Stub(old, ask.NewImage) : disks.FirstOrDefault(d => d.Number == ask.New!.Number) ?? throw Failed("The From disk or the To disk is no longer there. Nothing was done.");
        if (old.Identity != ask.Old.Identity) throw Failed($"Disk {old.Number} is not the From disk that was picked. Nothing was done.");
        foreach (var (found, picked) in image_ ? new[] { (old, ask.Old) } : [(old, ask.Old), (to, ask.New!)])
        {
            if (!found.NeedsUniqueId) continue;
            if (found.Disk.UniqueId != picked.Disk.UniqueId) throw Failed($"Disk {found.Number} is not the disk that was picked, or it is on another connection now. Nothing was done. Pick both disks again.");
            if (ask.GoingOn && !image_ && found.Disk.UniqueId.Length == 0) throw Failed($"Disk {found.Number} has no serial number and no ID of its own, so the From disk and the To disk cannot be told apart for sure. Nothing was done. Pick both disks again.");
        }

        // ---- the copy folder: the same pair goes on from its map
        if (ask.Root.Length == 0) throw Failed(MissingRoot("copy"));
        if (!image_ && !to.IsFile && to.Disk.Letters.Contains(Path.GetFullPath(ask.Root)[..1].ToUpperInvariant())) throw Failed("The copy's own progress file and log would be on the To disk. Nothing was done.");
        Directory.CreateDirectory(ask.Root);
        var folder = ask.Fresh ? "" : EffigiFolder.Find(ask.Root, old, to, ask.EveryByte);
        if (image_ && !File.Exists(to.Target)) folder = "";
        var resumed = folder.Length > 0;
        if (!image_ && !to.IsPicked(ask.New!.Identity, old, resumed)) throw Failed($"Disk {to.Number} is not the To disk that was picked. Nothing was done.");
        if (!resumed) folder = EffigiFolder.Make(ask.Root, old, to, ask.EveryByte);
        (Folder, log, hashing) = (folder, Path.Combine(folder, "effigi.log"), ask.EveryByte);
        Log($"START mode {EffigiFolder.Mode(ask.EveryByte)}{(resumed ? ", going on in this folder" : "")}. Old: disk {old.Number} {old.Model} {old.Serial} {old.Size} bytes {old.Style}. New: disk {to.Number} {to.Model} {to.Serial} {to.Size} bytes.");
        if (old.Refuse.Count > 0) throw Failed(string.Join(' ', old.Refuse));
        if (EffigiDisk.NewWhy(old, to) is { Count: > 0 } no) throw Failed(string.Join(' ', no));
        foreach (var d in image_ ? new[] { old } : [old, to])
            if (d.StillSame(storage) is { Length: > 0 } changed) throw Failed(changed);
        if (!image_ && InUse.Writing(to.Disk) is { Length: > 0 } busy) throw Failed(busy + " Nothing was done.");
        Note(old, "copying from this disk", false);
        if (!image_) Note(to, "copying onto this disk", true);
        if (!EffigiImages.DirectRead(old.ImageFormat) && old.ImageFile.Length > 0) Unpack(stop);

        Doing("Checking the From disk for hidden space");
        Log("hidden space: " + Hidden);
        SetReadOnly();

        Doing("Checking that the disks are the ones you picked");
        foreach (var d in image_ ? new[] { old } : [old, to]) Check(d);

        // ---- both tables saved before anything is written
        Doing("Saving the partition tables");
        SaveTable(old, "old");
        if (!image_) SaveTable(to, "new");

        // ---- the plan
        Doing(ask.EveryByte ? "Getting ready to copy every byte" : "Finding the used space");
        using var from = Open(old, false);
        Plan = EffigiPlan.Make(old, to, ask.EveryByte, p => EffigiNtfs.UsedSpace(from, p.Offset, p.Size, old.Sector, Path.Combine(folder, $"bitmap-p{p.Index}.bin")));
        Log("plan: " + Plan.Message);
        foreach (var a in Plan.Areas) Log($"  area {a.Name}: in {a.InPos}+{a.Size} -> out {a.OutPos}, {a.Note}");
        foreach (var n in Plan.Notes) Log("  note: " + n);
        if (!Plan.Ok) throw Failed(Plan.Message);
        Plan.DomainMap(old.Size).Save(Path.Combine(folder, "domain.map"), "Effigi domain map (ddrescue -m): + = copied, ? = not copied");
        EffigiFolder.WritePlan(folder, Plan);
        var mapFile = Path.Combine(folder, "copy.map");
        var map = Map = resumed && File.Exists(mapFile) ? EffigiMap.Load(mapFile, old.Size) : new(old.Size);

        if (image_)
        {
            Doing("Making the image file");
            var volumes = ask.Volumes();
            var volume = EffigiImages.VolumeOf(to.ImageFile, volumes);
            var goingOn = File.Exists(to.Target);
            var need = EffigiImages.Need(old, Plan, to.ImageFormat, volume?.FileSystem ?? "", ask.EveryByte, ask.Ewf.Compression == "none").Bytes;
            var directZstNeed = EffigiImages.Need(old with { ImageFile = "stream" }, Plan, "zst", volume?.FileSystem ?? "", ask.EveryByte).Bytes;
            var streamZst = to.ImageFormat == "zst" && !goingOn && !ask.Verify && (ask.StreamZstd || volume is not null && volume.Free < need && volume.Free >= directZstNeed);
            if (streamZst) need = directZstNeed;
            Log($"image {to.ImageFile}: needs {need} bytes{(volume is null ? "" : $", {volume.Free} free on {volume.Name}")}{(goingOn ? ", going on in the file there" : "")}{(streamZst ? " (streaming directly)" : "")}");
            if (goingOn && !resumed) throw Failed($"A different file is already there: {to.Target}. Nothing was written.");
            if (EffigiImages.TargetWhy(old, to.ImageFile, volumes, need, goingOn, ask.Ewf.PartBytes) is { Count: > 0 } why) throw Failed(string.Join(' ', why) + " Nothing was written.");
            if (streamZst && TryStreamZstd(from, stop)) return;
            if (EffigiImages.Create(to) is { Length: > 0 } not) throw Failed(not);
            if (!to.DirectTarget) Check(to);
        }

        // ---- nothing on the To disk mounted while it is written
        Doing("Taking the To disk offline");
        stopText = StoppedText;
        Offline();
        (long Rescued, long Bad) done;
        using var sums = ask.Verify && !ask.EveryByte && ReadsBack(to) ? new EffigiSums(Path.Combine(folder, "copied.sums"), map) : null;
        using (var target = Open(to, true))
        {
            var copier = new EffigiCopier(from, target, map, Plan.Domain, old.Sector) { Timeout = Timeout, Save = () => { sums?.Save(); map.Save(mapFile); }, Copied = sums is null ? null : sums.Add };
            SetLive(true);
            foreach (var fast in new[] { true, false })
            {
                foreach (var a in Plan.Areas)
                {
                    var p = copier.Progress(a);
                    if (p.Todo <= 0 && (fast || p.Bad <= 0)) continue;
                    stop.ThrowIfCancellationRequested();
                    Doing(fast ? "Copying" : "Trying the unreadable parts again", a.Name);
                    Log($"{(fast ? "fast pass" : "retry pass")}: {a.Name}");
                    try { if (fast) copier.Fast(a, stop); else copier.Retry(a, stop); }
                    catch (Exception e) when (e is IOException or EffigiException or UnauthorizedAccessException)
                    {
                        Log("  ERROR " + e.Message);
                        throw Failed($"The copy stopped with an error on {a.Name}. Open the log for the details, then pick the same two disks again to go on.");
                    }
                    Log($"  {copier.Progress(a)}");
                }
            }
            SetLive(false);
            var end = Progress;
            done = (end.Rescued, end.Bad);
            Log($"copy done: {end.Rescued} bytes copied, {end.Bad} bytes unreadable, {end.Todo} bytes not tried");
            if (end.Bad > 0) Fill(target);
            if (hashing) Hash(from, target, end.Bad, stop);
        }
        EffigiImages.Finish(to);
        if (sums is not null) ReadBack(sums, done.Rescued, stop);

        // ---- after the copy, on the To disk only
        Doing("Getting ready to copy");
        Steps = [.. evidence, .. After()];
        if (!image_ && Disks().FirstOrDefault(d => d.Number == to.Number) is { } now) EffigiFolder.SayNew(folder, now);
        if (image_ && !EffigiImages.Own.Contains(to.ImageFormat) && !to.DirectTarget) Steps = [.. Steps, .. Make(to with { ImageFormat = "img" }, stop)];
        var bad = Steps.Where(s => !s.Ok).Select(s => s.Step).ToList();
        if (bad.Count > 0) throw Failed($"The data was copied ({Words.Size(done.Rescued)} copied, {Words.Size(done.Bad)} could not be read), but these steps failed: {string.Join(", ", bad)}. Press Open the log to see why.");
        throw new End("done", $"{Words.Size(done.Rescued)} copied." + (done.Bad > 0 ? $" {Words.Size(done.Bad)} could not be read: press Files hit by unreadable parts to see which files are damaged." : ""));
    }

    private void Check(EffigiDisk d)
    {
        var (ok, message) = DeviceCheck?.Invoke(d) ?? EffigiMedium.Check(d, Open);
        Log("device check: " + message);
        if (!ok) throw Failed(message);
    }

    private void SaveTable(EffigiDisk d, string which)
    {
        var dir = Path.Combine(Folder, "tables");
        Directory.CreateDirectory(dir);
        var mark = $"effigi-{which}.txt";
        if (Directory.GetDirectories(dir).Any(x => File.Exists(Path.Combine(x, mark)))) return;
        var reason = which + " disk, before the copy";
        var r = PartBackup.Save(d.IsFile ? PartBackup.Target.Image(d.Target, d.Sector) : PartBackup.Target.Of(d.Disk), dir, "Effigi: " + reason);
        Log($"table backup ({reason}): {r.Message}");
        if (!r.Ok) throw Failed($"The partition table of disk {d.Number} could not be saved: {r.Message} Nothing was copied.");
        File.WriteAllText(Path.Combine(r.Folder, mark), reason);
    }

    private void Offline()
    {
        if (to.IsFile) { Log("new disk offline: image file: nothing mounted"); return; }
        var refused = $"Windows is still using the To disk (disk {to.Number}), so it cannot be copied to. Nothing was written. Close any program that uses it, or unplug it and plug it in again.";
        try
        {
            if (storage.Again(to.Number) is { IsOffline: false })
            {
                storage.SetOffline(to.Number, true);
                Thread.Sleep(500);
            }
            if (storage.Again(to.Number) is not { IsOffline: true }) throw Failed(refused);
        }
        catch (StorageException e) { Log("new disk offline: " + e.Message); throw Failed(refused); }
        // Once more, now that nothing else can write it: the disk with that number is still the one that was picked.
        if (to.StillSame(storage) is { Length: > 0 } changed) throw Failed(changed);
        Log($"new disk offline: disk {to.Number} offline: none of its volumes are mounted");
    }

    /// <summary>The unreadable runs, and where they are on the To disk.</summary>
    private List<(EffigiRun Run, long Out)> BadRuns() =>
        Plan!.Areas.SelectMany(a => EffigiRun.Common(EffigiRun.Common(Map!.Runs("-/*"), Plan.Domain), [new(a.InPos, a.InPos + a.Size)]).Select(r => (r, r.Start - a.InPos + a.OutPos))).OrderBy(x => x.r.Start).ToList();

    /// <summary>Zeros where the From disk could not be read, so that no old data is left there. The map still says unreadable: Go on may read it yet.</summary>
    private void Fill(IEffigiMedium target)
    {
        Doing("Filling the unreadable spots with zeros");
        var bad = BadRuns();
        var text = $"{Words.Size(bad.Sum(b => b.Run.Length))} in {bad.Count}{(bad.Count == 1 ? " spot" : " spots")}";
        var file = Path.Combine(Folder, "fill.txt");
        var mark = string.Join(';', bad.Select(b => $"{b.Run.Start}-{b.Run.End}")) + "|" + to.Size;
        EffigiStep step;
        if (File.Exists(file) && File.ReadAllText(file) == mark) step = new("Unreadable spots filled", true, text + ": already filled with zeros by an earlier run");
        else
        {
            try
            {
                var zeros = new byte[1 << 20];
                foreach (var (r, at) in bad)
                    for (long p = 0; p < r.Length; p += zeros.Length) target.Write(at + p, zeros, (int)Math.Min(zeros.Length, r.Length - p));
                target.Flush();
                File.WriteAllText(file, mark);
                step = new("Unreadable spots filled", true, text + " filled with zeros on the To disk");
            }
            catch (Exception e) when (e is IOException or EffigiException)
            {
                Log("zero fill: " + e.Message);
                step = new("Unreadable spots filled", false, "the unreadable spots could not be filled with zeros");
            }
        }
        filled = step.Ok;
        fill = step.Message;
        Log("zero fill: " + step.Message);
        evidence.Add(step);
    }

    private string fill = "nothing unreadable: nothing to fill", sha = "", md5 = "", notHashed = "", verified = "not asked for";

    /// <summary>The whole of it, piece by piece.</summary>
    private void ReadAll(IEffigiMedium m, CancellationToken stop, Action<byte[], int> piece)
    {
        var b = new byte[4 << 20];
        for (long at = 0; at < old.Size; at += b.Length)
        {
            stop.ThrowIfCancellationRequested();
            var n = (int)Math.Min(b.Length, old.Size - at);
            m.Read(at, b, n);
            piece(b, n);
            Progress = new(old.Size, at + n, 0);
        }
    }

    private (string Sha, string Md5) Hashes(IEffigiMedium m, CancellationToken stop)
    {
        using var s = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var d = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        ReadAll(m, stop, (b, n) =>
        {
            s.AppendData(b, 0, n);
            d.AppendData(b, 0, n);
        });
        return (System.Convert.ToHexString(s.GetHashAndReset()), System.Convert.ToHexString(d.GetHashAndReset()));
    }

    private void Hash(IEffigiMedium from, IEffigiMedium target, long bad, CancellationToken stop)
    {
        var before = Progress;
        Doing("Reading the copy to make its hashes");
        stopText = "Stopped while reading the copy for its hashes. The copy is kept; press Go on to make them.";
        try
        {
            (sha, md5) = Hashes(target, stop);
            evidence.Add(new("Hashes of the copy", true, $"SHA-256 {sha}, MD5 {md5} (in the report)"));
        }
        catch (IOException e)
        {
            notHashed = e.Message;
            evidence.Add(new("Hashes of the copy", false, "could not be made: " + e.Message));
        }
        Log(evidence[^1].Message);
        if (ask.Verify)
        {
            var ok = true;
            if (bad > 0) verified = $"not done: {Words.Size(bad)} could not be read, and a disk that fails is never read twice.";
            else if (sha.Length == 0) (ok, verified) = (false, "not done: the copy's own hashes could not be made.");
            else
            {
                Doing("Reading the From disk a second time");
                stopText = "Stopped while reading the From disk a second time. The copy and its hashes are kept; press Go on to compare again.";
                try
                {
                    var two = Hashes(from, stop);
                    ok = two == (sha, md5);
                    verified = ok ? $"done: the From disk was read a second time and gives the same SHA-256 and MD5 as the copy (SHA-256 {two.Sha})."
                        : $"done: the From disk gives a DIFFERENT result than the copy (From SHA-256 {two.Sha}, copy {sha}). Do not use this copy as evidence.";
                }
                catch (IOException e) { (ok, verified) = (false, $"not done: the From disk could not be read a second time ({e.Message})."); }
            }
            Log("second read: " + verified);
            evidence.Add(new("Second read of the From disk", ok, verified));
        }
        Progress = before;
        stopText = StoppedText;
    }

    /// <summary>The kinds the copy is written straight into. The others are packed from a working copy.</summary>
    public static bool ReadsBack(EffigiDisk to) => to.IsImageTarget && (EffigiImages.Own.Contains(to.ImageFormat) || to.DirectTarget);

    private string readBack = "not read back and compared";

    private void ReadBack(EffigiSums sums, long rescued, CancellationToken stop)
    {
        Doing("Reading the copy back to compare it");
        stopText = "Stopped while reading the copy back. The copy is kept; press Go on to compare it again.";
        var before = Progress;
        var (ok, text) = (true, "");
        var (compared, different, first) = (0L, 0L, -1L);
        try
        {
            if (!to.DirectTarget) EffigiMedium.Forget(to.Target);
            using var m = Open(to, false);
            var b = new byte[1 << 20];
            foreach (var s in sums.All())
            {
                stop.ThrowIfCancellationRequested();
                m.Read(s.Out, b, s.Count);
                compared += s.Count;
                if (!SHA256.HashData(b.AsSpan(0, s.Count)).AsSpan().SequenceEqual(s.Hash))
                {
                    different += s.Count;
                    if (first < 0) first = s.Out;
                }
                Progress = new(rescued, compared, 0);
            }
            var rest = rescued - compared;
            ok = different == 0;
            readBack = !ok ? "NOT the same as what was read from it"
                : rest > 0 ? $"read back and compared, but for {Words.Size(rest)}" : "read back and compared";
            text = !ok ? $"{Words.Size(different)} of the copy is DIFFERENT from what was read from the From disk (first at byte {first}). Do not use this copy."
                : $"{Words.Size(compared)} read back: the same as what was read from the From disk" + (rest > 0 ? $". {Words.Size(rest)} was copied in an earlier run without this check, so it could not be compared" : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (ok, readBack, text) = (false, "NOT compared", "the copy could not be read back: " + e.Message); }
        Log("read back: " + text);
        evidence.Add(new("Copy read back", ok, text));
        Progress = before;
    }

    internal static string Ascii(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s) b.Append(c is >= ' ' and < (char)127 or '\r' or '\n' or '\t' ? c : '?');
        return b.ToString();
    }
}
