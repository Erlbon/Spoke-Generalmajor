using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace Generalmajor.Engine;

/// <param name="State">preparing, writing, erasing, checking, done, failed or stopped.</param>
/// <param name="Eta">Seconds left, -1 when not known.</param>
/// <param name="CanStop">A drive that erases itself cannot be stopped.</param>
/// <param name="Refused">The drive refused its own erase.</param>
public sealed record WipeStatus(string State = "preparing", string Phase = "Getting ready", int Pct = 0, int Speed = 0, int Eta = -1, bool CanStop = true, string Message = "", string Result = "", bool Refused = false);

/// <summary>One wipe of one disk, on its own thread: the overwrite or the drive's own erase, the check after it, and the certificate, which is written whatever happens.</summary>
public sealed class Wipe
{
    private const int MiB = 1 << 20;
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    private static readonly Lazy<string> runOn = new(() =>
    {
        static string One(string query, params string[] names)
        {
            try
            {
                using var s = new ManagementObjectSearcher(query);
                foreach (var o in s.Get()) return string.Join(' ', names.Select(n => o[n]?.ToString()?.Trim()).Where(x => x is { Length: > 0 }));
            }
            catch (Exception) { }
            return "";
        }
        var serial = One("SELECT SerialNumber FROM Win32_BIOS", "SerialNumber");
        return One("SELECT Manufacturer, Model FROM Win32_ComputerSystem", "Manufacturer", "Model") + (serial.Length > 0 ? ", serial " + serial : "");
    });

    private readonly WipeJob job;
    private readonly IWipeWorld? world;
    private readonly List<string> log = [], checks = [];
    private readonly string password = $"Viper{RandomNumberGenerator.GetInt32(1000, 9999)}";
    private volatile WipeStatus status = new();
    private volatile bool stop, ended;

    public Wipe(WipeJob job) : this(job, null) { }

    internal Wipe(WipeJob job, IWipeWorld? world) => (this.job, this.world) = (job, world);

    public WipeStatus Status { get => status; private set => status = value; }

    /// <summary>It is over, and its certificate is written.</summary>
    public bool Ended => ended;

    public DateTime Started { get; } = DateTime.Now;

    /// <summary>Not a background thread: when the window is closed, the program stays until the wipe is done.</summary>
    public void Start() => new Thread(Run) { Name = $"Wiping disk {job.Disk.Number}" }.Start();

    /// <summary>An overwrite stops at its next block.</summary>
    public void Stop() => stop = true;

    /// <summary>How long a test drive takes for each tenth of its own erase.</summary>
    internal int FakeStep { get; init; } = 300;

    public (bool Ok, string Text) MakeUsable() => Status.State == "done" ? WipeTarget.MakeUsable(job.Disk, world) : (false, $"Disk {job.Disk.Number} is not wiped. Nothing was done.");

    internal void Run()
    {
        WipeTarget? target = null;
        var noted = false;
        try
        {
            Log($"Viper started: {WipeMethods.Name(job.Method)}{(job.FullCheck ? ", full check ticked" : "")}.");
            Certificate("RUNNING (if this line is still here, the wipe never finished: treat the disk as NOT wiped)");
            try
            {
                // Asked before the note is written, and again by WipeTarget after it: two tools that start at once both stop.
                if (InUse.Writing(job.Disk.Disk).Length == 0) { InUse.Set("footgun", job.Disk.Disk, "wiping this disk", true); noted = true; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("Could not write the \"in use\" note: " + e.Message); }
            (target, var why) = WipeTarget.Open(job, Log, world);
            if (target is null)
            {
                checks.Add("Not run: nothing was written.");
                End("failed", "NOT WIPED", why);
            }
            else if (WipeMethods.IsFirmware(job.Method)) Firmware(target);
            else Overwritten(target);
        }
        catch (Exception e)
        {
            target?.Release(Log);
            End("failed", "NOT WIPED (an error stopped it)", "Stopped by an error: " + e.Message);
        }
        finally
        {
            target?.Dispose();
            if (noted) InUse.Clear("footgun", job.Disk.Number);
            ended = true;
        }
    }

    private void Log(string text) => log.Add(DateTime.Now.ToString("HH:mm:ss", inv) + "  " + text);

    private void End(string state, string result, string message)
    {
        Status = Status with { State = state, Result = result, Message = message, CanStop = false };
        Log(message);
        Certificate(result);
    }

    private string Took => Duration((DateTime.Now - Started).TotalSeconds);

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(Math.Max(0, seconds)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ---------------------------------------------------------------- overwriting

    private void Overwritten(WipeTarget target)
    {
        var r = Overwrite(target);
        target.Release(Log);
        switch (r)
        {
            case "stopped":
                checks.Add("Not run: stopped.");
                End("stopped", "STOPPED - NOT WIPED", "Stopped by you. The disk is partly overwritten: treat it as NOT wiped.");
                break;
            case "checkfailed":
                End("failed", "NOT WIPED (the check failed)", "The check found places that did not read back as written. The disk may be failing. Treat it as NOT wiped.");
                break;
            default:
                Status = Status with { Pct = 100 };
                End("done", "WIPED", $"Wiped in {Took}. {checks[0]}");
                break;
        }
    }

    /// <summary>"ok", "stopped" or "checkfailed".</summary>
    private string Overwrite(WipeTarget target)
    {
        const int B = WipeStream.Block;
        var size = target.Size;
        string[] passes = job.Method == "dod3" ? ["zero", "ones", "random"] : ["random"];
        using var stream = new WipeStream();
        byte[] buf = new byte[B], zero = new byte[B], ones = new byte[B];
        Array.Fill(ones, (byte)0xFF);
        var total = size * passes.Length + (job.FullCheck ? size : 0);
        var done = 0L;
        var clock = Stopwatch.StartNew();

        void Progress(int n)
        {
            done += n;
            var (s, sec) = (Status with { Pct = (int)(done * 100.0 / total) }, clock.Elapsed.TotalSeconds);
            Status = sec > 0.5 ? s with { Speed = (int)(done / sec / MiB), Eta = (int)((total - done) / (done / sec)) } : s;
        }

        for (var pass = 1; pass <= passes.Length; pass++)
        {
            var kind = passes[pass - 1];
            var what = kind switch { "zero" => "zeros", "ones" => "ones (FF)", _ => "random data" };
            Status = Status with { State = "writing", Phase = $"Writing {what}{(passes.Length > 1 ? $" (pass {pass} of {passes.Length})" : "")}" };
            Log(string.Create(inv, $"Pass {pass}: writing {what} over all {size:N0} bytes."));
            for (var pos = 0L; pos < size;)
            {
                if (stop) return "stopped";
                var n = (int)Math.Min(B, size - pos);
                var data = kind switch { "zero" => zero, "ones" => ones, _ => buf };
                if (data == buf) stream.Fill(pos / B, buf);
                target.Write(data.AsSpan(0, n), pos);
                pos += n;
                Progress(n);
            }
            Log($"Pass {pass} done.");
        }

        // The sample always, every sector when it was asked for: both against the last pass.
        var read = new byte[B];
        var plan = WipeStream.Sample(size);
        Status = Status with { State = "checking", CanStop = true, Phase = $"Checking a sample ({plan.Count} places)" };
        var bad = 0;
        var made = -1L;
        foreach (var at in plan)
        {
            if (stop) return "stopped";
            if (at / B != made) stream.Fill(made = at / B, buf);
            var expect = buf.AsSpan((int)(at % B), MiB);
            if (target.Read(read.AsSpan(0, MiB), at) != MiB || !read.AsSpan(0, MiB).SequenceEqual(expect)) bad++;
        }
        checks.Add(bad == 0 ? $"Sample: {plan.Count} places of 1 MB spread over the whole disk read back exactly as written. PASSED." : $"Sample: {bad} of {plan.Count} places did NOT read back as written. FAILED.");
        Log($"Sample check: {plan.Count - bad} of {plan.Count} places matched.");
        if (job.FullCheck)
        {
            Status = Status with { Phase = "Checking every sector" };
            var wrong = 0;
            for (var pos = 0L; pos < size;)
            {
                if (stop) return "stopped";
                var n = (int)Math.Min(B, size - pos);
                stream.Fill(pos / B, buf);
                if (target.Read(read.AsSpan(0, n), pos) != n || !read.AsSpan(0, n).SequenceEqual(buf.AsSpan(0, n))) wrong++;
                pos += n;
                Progress(n);
            }
            checks.Add(wrong == 0 ? "Full: every sector read back exactly as written. PASSED." : $"Full: {wrong} blocks of 16 MB did NOT read back as written. FAILED.");
            Log($"Full check: {wrong} blocks differed.");
            bad += wrong;
        }
        return bad > 0 ? "checkfailed" : "ok";
    }

    // ---------------------------------------------------------------- the drive's own erase

    /// <summary>A place that cannot be read has no hash: a failing drive is still told to erase itself.</summary>
    private static List<(string? Hash, bool Empty)> Samples(WipeTarget target)
    {
        var read = new byte[MiB];
        var all = new List<(string?, bool)>();
        foreach (var at in WipeStream.Sample(target.Size))
        {
            int n;
            try { n = target.Read(read, at); } catch (IOException) { all.Add((null, false)); continue; }
            var got = read.AsSpan(0, n);
            all.Add((Convert.ToHexString(SHA256.HashData(got)), got.IsEmpty || !got.ContainsAnyExcept(got[0])));
        }
        return all;
    }

    private void Firmware(WipeTarget target)
    {
        Status = Status with { Phase = "Reading a sample before the erase" };
        var before = Samples(target);
        if (stop)
        {
            target.Release(Log);
            End("stopped", "STOPPED BEFORE ANYTHING WAS WRITTEN", "Stopped before the drive was told to erase. Nothing was changed.");
            return;
        }
        if ((target.IsFile ? FakeErase(target) : Erase(target.Commands)) is { Length: > 0 } why)
        {
            checks.Add("Not run: the erase did not happen.");
            target.Release(Log);
            Status = Status with { Refused = true };
            End("failed", "NOT WIPED (the drive refused its own erase)", why);
            return;
        }
        Log("The drive says the erase is done.");
        Status = Status with { State = "checking", Phase = "Reading the same sample after the erase", Pct = 92 };
        List<(string? Hash, bool Empty)> after;
        using (var again = target.Again()) after = Samples(again);
        int meaningful = 0, unchanged = 0, unread = 0;
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i].Hash is null || after[i].Hash is null) { unread++; continue; }
            if (before[i].Empty) continue;
            meaningful++;
            if (before[i].Hash == after[i].Hash) unchanged++;
        }
        var skipped = unread > 0 ? $" {unread} of {before.Count} places could not be read, so they were not compared." : "";
        checks.Add((meaningful == 0 && unread > 0 ? "Sample: no place that held data could be read both before and after the erase, so the check cannot tell; the drive reported success."
            : meaningful == 0 ? $"Sample: all {before.Count} places were already empty before the erase, so the check cannot tell; the drive reported success."
            : unchanged == 0 ? $"Sample: {meaningful} of {before.Count} places held data before the erase; none of them came back unchanged. PASSED."
            : $"Sample: {unchanged} of {meaningful} places that held data came back UNCHANGED. FAILED: the drive did not really erase.") + skipped);
        Log($"Sample check: {meaningful} places held data, {unchanged} unchanged, {unread} could not be read.");
        target.Release(Log);
        if (unchanged > 0)
        {
            End("failed", "NOT WIPED (the check found old data)", "The drive said it erased, but the check found old data. Treat the disk as NOT wiped.");
            return;
        }
        Status = Status with { Pct = 100 };
        End("done", meaningful == 0 && unread > 0 ? "WIPED, SAYS THE DRIVE (it could not be checked)" : "WIPED", $"Wiped in {Took}. {checks[0]}");
    }

    /// <summary>Tests only: a drive that erases itself, played on a file.</summary>
    private string FakeErase(WipeTarget target)
    {
        if (job.Disk.FakeRefuse) return "The drive refused the command (test: FakeRefuse).";
        if (job.Disk.FakeLie) return "";
        for (var p = 0; p <= 100; p += 10)
        {
            Status = Status with { State = "erasing", CanStop = false, Pct = 10 + (int)(p * 0.8), Phase = $"The drive is erasing itself ({p}%)" };
            Thread.Sleep(FakeStep);
        }
        using var stream = new WipeStream();
        var b = new byte[WipeStream.Block];
        var noise = job.Method.Contains("crypto", StringComparison.Ordinal) || job.Method == "nvme-reinit";
        for (var pos = 0L; pos < target.Size; pos += b.Length)
        {
            if (noise) stream.Fill(pos / b.Length, b);
            target.Write(b.AsSpan(0, (int)Math.Min(b.Length, target.Size - pos)), pos);
        }
        return "";
    }

    /// <summary>Sends the drive its own erase, and waits. '' when it is done, else why not.</summary>
    private string Erase(IDrive drive)
    {
        var m = job.Method;
        Log($"Sending the drive its own erase: {WipeMethods.Name(m)}.");
        Status = Status with { State = "erasing", CanStop = false, Phase = "The drive is erasing itself", Pct = 10 };
        static string Refused(string what, int error, uint code) => $"The drive refused {what} ({DriveIo.ErrorText(error)}, status {code}).";
        switch (m)
        {
            case "nvme-sanitize-crypto" or "nvme-sanitize-block":
                var ns = NvmeDrive.StartSanitize(drive, m.EndsWith("crypto", StringComparison.Ordinal));
                return ns.Ok ? Wait(() => NvmeDrive.SanitizeStatus(drive)) : $"The drive refused its own erase (Sanitize): {DriveIo.ErrorText(ns.Err)} (status {ns.ReturnStatus}). The disk is NOT wiped.";
            case "nvme-format-crypto" or "nvme-format-erase":
                if (job.Disk.Nvme is not { Flbas: >= 0 } nvme) return "The drive's sector format is not known, so Format was not sent.";
                var nf = NvmeDrive.Format(drive, m.EndsWith("crypto", StringComparison.Ordinal), nvme.Flbas);
                return nf.Ok ? "" : Refused("Format", nf.Err, nf.ReturnStatus);
            case "nvme-reinit":
                var nr = NvmeDrive.Reinitialize(drive);
                return nr.Ok ? "" : $"Windows could not pass the crypto erase on ({DriveIo.ErrorText(nr.Error)}).";
            case "ata-sanitize-crypto" or "ata-sanitize-block":
                var s = AtaDrive.StartSanitize(drive, m.EndsWith("crypto", StringComparison.Ordinal));
                return s.Ok ? Wait(() => AtaDrive.SanitizeStatus(drive)) : $"The drive refused its own erase (Sanitize) (status {s.Status}, error {s.Error}). The disk is NOT wiped.";
            case "ata-secure" or "ata-secure-enhanced":
                var enhanced = m == "ata-secure-enhanced";
                var minutes = (enhanced ? job.Disk.Ata?.EnhancedEraseMinutes : job.Disk.Ata?.EraseMinutes) is > 0 and var said ? said : 120;
                Status = Status with { Phase = $"The drive is erasing itself (it does not report progress; it said about {minutes} minutes)", Eta = minutes * 60 };
                var r = AtaDrive.SecureErase(drive, enhanced, password, Math.Max(600, minutes * 60 * 2));
                if (r.Ok) return "";
                var why = $"The drive refused Secure Erase at \"{r.Step}\" (status {r.Status}).";
                if (r.PasswordSet) why += AtaDrive.Unlock(drive, password) ? " The temporary password was removed again."
                    : $" The drive is now locked with the password \"{password}\" (also written in the certificate). You need this password to use the disk again. Keep it.";
                return why;
            default: return "Unknown method " + m;
        }
    }

    /// <summary>How long between two questions to a drive that erases itself.</summary>
    internal TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Until the drive itself says done or failed. No time limit, but a drive that is silent for 10 minutes is reported.</summary>
    private string Wait(Func<SanitizeState> ask)
    {
        for (var silent = 0; ;)
        {
            Thread.Sleep(PollEvery);
            var s = ask();
            if (!s.Ok)
            {
                if ((silent += 2) >= 600) return "The drive stopped answering about its progress for 10 minutes.";
                continue;
            }
            silent = 0;
            if (s.Failed) return "The drive reports that its sanitize FAILED.";
            if (s.Done && !s.InProgress) return "";
            Status = Status with { Pct = 10 + (int)(s.Pct * 0.8), Phase = $"The drive is erasing itself ({s.Pct}%)", Eta = s.Pct > 2 ? (int)((DateTime.Now - Started).TotalSeconds * (100 - s.Pct) / s.Pct) : Status.Eta };
        }
    }

    // ---------------------------------------------------------------- the certificate

    private static string Size(double b)
    {
        const double k = 1024;
        return b >= k * k * k * k ? (b / (k * k * k * k)).ToString("N1", inv) + " TB" : b >= k * k * k ? (b / (k * k * k)).ToString("N0", inv) + " GB" : b >= k * k ? (b / (k * k)).ToString("N0", inv) + " MB" : b > 0 ? (b / k).ToString("N0", inv) + " KB" : "0";
    }

    private void Certificate(string result)
    {
        var (w, d) = (job.Disk, job.Disk.Disk);
        var before = w.Disk.Partitions.Select(p => (p.Letter.Length > 0 ? p.Letter + ": " : "") + $"{Size(p.Size)} {p.FsText}".Trim() + (p.Label.Length > 0 ? $" \"{p.Label}\"" : "")).ToList();
        var (hpa, dco) = w.Hidden;
        var hidden = w.Ata is null ? "not checked (only SATA disks answering ATA commands can hide areas; NVMe has none)" : "none found";
        if (hpa > 0) hidden = $"an HPA of {Size(hpa)} " + (job.HpaUnhidden ? "was unhidden for this wipe" : "was NOT reached");
        if (dco > 0) hidden += $"; a DCO hides {Size(dco)}, NOT reached";
        List<string> l =
        [
            "VIPER WIPE CERTIFICATE - IanitorPE rescue stick",
            "==============================================",
            "Result:          " + result,
            "",
            "THE DISK",
            "  Model:         " + d.Model,
            "  Serial:        " + (d.Serial.Trim() is { Length: > 0 } sn ? sn : "(the disk reports none)"),
            string.Create(inv, $"  Size:          {Size(d.Size)} ({d.Size:N0} bytes)"),
            "  Connection:    " + d.BusType + (d.Media.Length > 0 ? ", " + d.Media : ""),
            $"  Disk number:   {d.Number} (at the time of the wipe)",
        ];
        if (d.UniqueId.Length > 0) l.Add("  Unique id:     " + d.UniqueId);
        l.Add("  Before:        " + (before.Count == 0 ? "no partitions" : $"{before.Count} partition{(before.Count == 1 ? "" : "s")}: " + string.Join(", ", before)));
        l.AddRange(w.Windows.Select(x => $"  Windows found: {x.Letter}:" + (x.ComputerName.Length > 0 ? $" \"{x.ComputerName}\"" : "")));
        l.AddRange(["", "THE WIPE", $"  Method:        {WipeMethods.Name(job.Method)}  [{job.Method}]"]);
        if (job.Method == "random-ssd") l.Add("  Spare cells:   NOT reached. The drive refused its own erase; an overwrite reaches every sector Windows can see, not the drive's spare cells.");
        if (WipeMethods.IsFirmware(job.Method)) l.Add("  How:           the drive was told to erase itself; Viper cannot see inside the drive, so the check below is what proves it.");
        if (job.Method.StartsWith("ata-secure", StringComparison.Ordinal)) l.Add("  Temporary drive password (only needed if the erase did not finish): " + password);
        l.Add("  Hidden areas:  " + hidden);
        l.Add($"  Confirmed by:  typing {(job.Consent.FromSerial ? "the last 6 characters of the serial" : "a random code shown on screen")} ({job.Consent.Code}), then a 10-second countdown");
        l.Add("  Started:       " + Started.ToString("yyyy-MM-dd HH:mm:ss", inv));
        if (!result.StartsWith("RUNNING", StringComparison.Ordinal)) l.Add($"  Finished:      {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv)}  (took {Took})");
        l.AddRange(["", "THE CHECK"]);
        l.AddRange(checks.Count > 0 ? checks.Select(c => "  " + c) : ["  (not run yet)"]);
        l.AddRange(["", "WHAT HAPPENED"]);
        l.AddRange(log.Select(x => "  " + x));
        l.AddRange(["", "Run on:          " + runOn.Value, "Tool:            Viper, part of Ianitor. The random data cannot be recreated: its key existed only in memory."]);
        if (w.Fake) l.Add("TEST RUN:        the target was a test file, not a disk: " + w.Target);
        var body = string.Join("\r\n", l);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(body)));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(job.CertPath)!);
            File.WriteAllText(job.CertPath, $"{body}\r\nFingerprint (SHA-256) of everything above this line: {hash}. If any text above is changed, the fingerprint no longer matches.\r\n", Encoding.ASCII);
        }
        catch (Exception e) { Status = Status with { Message = "The certificate could not be written: " + e.Message }; }
    }
}

/// <summary>Viper's one small change to a drive besides a wipe.</summary>
public static class HiddenArea
{
    public static (bool Ok, string Text) Unhide(WipeDisk disk) => WipeTarget.Unhide(disk);
}
