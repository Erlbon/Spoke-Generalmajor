using System.Globalization;
using System.IO;
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Litmus, the fake drive check: is this USB stick or SD card really as big as it says, and how much of it is good?</summary>
internal sealed class LitmusWindow : ToolWindow, IPictures
{
    private enum Step { Idle, Confirm, Probing, Filling, FixConfirm, Fixing, Restoring }

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly bool isPe, dryRun;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private ScrollPage page = null!;
    private StackPanel list = null!;

    private IReadOnlyList<LitmusDrive> drives = [];
    private LitmusDrive? chosen;
    private LitmusProbeResult? probe;
    private LitmusFillResult? fill;
    private LitmusJob? job;
    private LitmusStatus? status;
    private LitmusLive? live;
    private DateTime jobStart;
    private Step step;
    private string note = "", report = "", fixText = "", code = "", typed = "", journal = "";
    private string? runOn;
    private bool noteBad, fixBad, closeAsked, asked;

    /// <summary>The disk the list is folded on, with its key, and how it was handed over.</summary>
    private int fold = -1;
    private string foldKey = "";
    private HandOff hand = new(-1, "none");

    public LitmusWindow(Launch launch) : base("Litmus (fake drive check)", 780, OffScreen && int.TryParse(launch.Value("--height"), out var h) ? h : 680, "fakecheck")
    {
        (this.launch, storage) = (launch, launch.Storage);
        isPe = storage.IsTest || Pc.IsPe;
        dryRun = launch.Has("--dry-run");
        Build();
        timer.Tick += (_, _) => Tick();
        // Roda's theme picked anew: the same page in its colours.
        var themeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        themeTimer.Tick += (_, _) =>
        {
            if (Busy || !IsFree || !Theme.Changed()) return;
            Recolour();
            Build();
            ShowView();
        };
        Closed += (_, _) => { timer.Stop(); themeTimer.Stop(); };
        ReadDrives();
        if (!isPe) note = Words.Why("outside", "test") + " A real stick is refused here.";
        ShowView();
        if (!OffScreen) themeTimer.Start();
    }

    private void Build()
    {
        page = new(this);
        page.Add(Make.Header("Litmus (fake drive check)"));
        page.Add(Make.Label("Is this USB stick or SD card as big as it says? Check it before you copy a rescue onto it.", dim: true).At(2, 4, 0, 6));
        page.Add(Make.Flow(Make.Button("Look again", "refresh", () =>
        {
            if (Busy) return;
            ReadDrives();
            ShowView();
        })).At(0, 0, 0, 8));
        list = page.Add(new StackPanel());
        page.AddFoot((dryRun ? "DRY RUN: nothing is written. " : "") + "Method after f3 (Fight Flash Fraud) by Digirati; this is our own code. Only USB sticks and SD cards; never the IanitorPE stick or this PC's own disks.");
    }

    // ---------------------------------------------------------------- the drives

    private bool Busy => step is Step.Probing or Step.Filling or Step.Fixing or Step.Restoring;

    /// <summary>Why this drive cannot be tested. Every job here writes, so a drive in use is refused too; that of a running job keeps its card.</summary>
    private string Why(LitmusDrive d) => d.Refuse.Count > 0 ? d.Refuse[0] : Busy && chosen?.Number == d.Number ? "" : InUse.Writing(d.Disk);

    private LitmusDrive Drive(Disk d) => drives.First(x => x.Number == d.Number);

    private void SelectDrive(int number)
    {
        if (Busy || drives.FirstOrDefault(d => d.Number == number) is not { } d || Why(d).Length > 0 || chosen?.Number == number) return;
        chosen = d;
        Reset();
        ShowView();
    }

    private string JournalFile(LitmusDrive d) => Path.Combine(storage.IsTest ? Path.Combine(LitmusJob.PretendDir, "journals") : Pc.LogDir, Litmus.JournalName(d.Disk));

    private string ReportDir => Path.Combine(storage.IsTest ? LitmusJob.PretendDir : Path.GetDirectoryName(Pc.LogDir) ?? Pc.LogDir, "reports");

    private void FindJournal() => journal = chosen is { } d && JournalFile(d) is var f && File.Exists(f) ? f : "";

    private void Reset()
    {
        (probe, fill, status, step) = (null, null, null, Step.Idle);
        (fixText, fixBad, report, note, noteBad, typed) = ("", false, "", "", false, "");
        code = chosen is { } d ? Litmus.Code(d.Disk.Serial) : "";
        FindJournal();
    }

    private void Unfold() => (fold, foldKey, hand) = (-1, "", new(-1, "none"));

    /// <summary>Reads the drives again. The chosen one stays chosen while it is there and can be tested; one handed over that cannot be tested is never chosen.</summary>
    private void ReadDrives()
    {
        var first = !asked;
        asked = true;
        var old = chosen;
        var err = "";
        Mouse.OverrideCursor = OffScreen ? null : Cursors.Wait;
        try { drives = Litmus.Drives(storage, isPe); }
        catch (Exception e) { (drives, err) = ([], "Could not list the drives: " + e.Message); }
        finally { Mouse.OverrideCursor = null; }

        LitmusDrive? pick = null;
        var (why, line, lineBad, stay) = ("", "", true, false);
        const string yourself = " Choose the drive yourself.";
        if (first && launch.Disk >= 0)
        {
            hand = HandOff.Resolve(drives.Select(d => d.Disk).ToList(), launch.Disk, launch.Key, launch.From, "test", d => Why(Drive(d)));
            (line, lineBad) = (hand.Line, hand.Bad);
            if (hand.Chosen is { } d) pick = Drive(d);
            else stay = true;
            if (hand.Fold) (fold, foldKey) = (launch.Disk, drives.First(d => d.Number == launch.Disk).Disk.Key);
        }
        else if (old is not null)
        {
            var now = drives.FirstOrDefault(d => d.Number == old.Number);
            if (now is null) why = $"Disk {old.Number} is no longer there." + yourself;
            else if (now.Disk.Key != old.Disk.Key) why = $"Disk {old.Number} is another drive now (a drive was plugged in or out)." + yourself;
            else if (Why(now) is { Length: > 0 } no) why = Words.Refusal(old.Number, "test", no) + yourself;
            else pick = now;
            if (pick is null) Unfold();
        }
        else if (fold >= 0)
        {
            // Folded on a drive that was refused: so it stays while it is still that drive and still refused.
            var now = drives.FirstOrDefault(d => d.Number == fold);
            if (now is null) why = $"Disk {fold} is no longer there." + yourself;
            else if (now.Disk.Key != foldKey) why = $"Disk {fold} is another drive now (a drive was plugged in or out)." + yourself;
            else if (hand.State != "changed" && Why(now).Length == 0) why = $"Disk {fold} can be tested now." + yourself;
            else stay = true;
            if (!stay) Unfold();
        }
        if (pick is null && why.Length == 0 && !stay) pick = drives.FirstOrDefault(d => Why(d).Length == 0);
        chosen = pick;
        Reset();
        if (why.Length > 0) (note, noteBad) = (why, true);
        else if (line.Length > 0) (note, noteBad) = (line, lineBad);
        if (err.Length > 0) (note, noteBad) = (err, true);
    }

    // ---------------------------------------------------------------- the page

    /// <summary>The bar's words in the drive's own units, as printed on it.</summary>
    private static string PartText(Partition p)
    {
        var t = string.Join(' ', new[] { p.Letter.Length > 0 ? p.Letter + ":" : "", p.FileSystem }.Where(x => x.Length > 0));
        return (t.Length > 0 ? t : "Drive") + "  " + Litmus.Size(p.Size);
    }

    /// <param name="why">Not empty: the greyed card of the drive that was asked for and cannot be tested.</param>
    private DiskCard DriveCard(LitmusDrive d, string why)
    {
        var mine = chosen?.Number == d.Number && why.Length == 0;
        var lines = new List<string> { $"Says it holds {Litmus.Size(d.Disk.Size)}  ({d.Disk.Size.ToString("N0", CultureInfo.InvariantCulture)} bytes), connected by {d.Disk.BusType}." };
        if (d.Disk.Size >= 1e6) lines.Add(Words.SizeNote(d.Disk.Size));
        if (d.Disk.Serial.Length > 0) lines.Add("Serial " + d.Disk.Serial);
        lines.Add(d.Letter.Length > 0 ? $"Volume {d.Letter}:" + (d.Free >= 0 ? $"  {Litmus.Size(d.Free)} free" : "") + (d.Used >= 0 ? $", {Litmus.Size(d.Used)} in use" : "") : "No volume with a letter on it.");
        var interrupted = mine && journal.Length > 0;
        return new(d.Disk, new()
        {
            Title = $"Disk {d.Number}   {d.Disk.Model}   {Litmus.Size(d.Disk.Size)}", IdLine = false, Lines = lines, Why = why, Chosen = mine, PartText = PartText,
            Warn = interrupted ? [$"A quick probe on this drive was interrupted. The blocks it had saved are in {journal}. Put them back before anything else."] : [],
            Buttons = interrupted ? [Make.Button("Put the saved blocks back", "undo", PutBack, on: !Busy)] : [],
            Click = Busy || mine || why.Length > 0 ? null : () => SelectDrive(d.Number),
        });
    }

    private void ShowView()
    {
        list.Children.Clear();
        live = null;
        Fill();

        void Fill()
        {
            if (note.Length > 0) list.Children.Add(new Row(noteBad ? "warn" : "info", note, noteBad ? Theme.Bad : Theme.Text) { Margin = new(0, 0, 0, 8) });
            // A drive under the asked-for number that is not the one the sender meant is greyed too.
            var items = drives.Select(d => (d.Disk, Why(d) is { Length: > 0 } y ? y : hand.State == "changed" && d.Number == fold ? hand.Why : "")).ToList();
            var empty = drives.Count > 0 ? "No drive here can be tested (see why below). Plug in another USB stick or SD card, wait a few seconds, then press \"Look again\"."
                : "No USB stick or SD card found. Plug in the one to check, wait a few seconds, then press \"Look again\". Internal disks are not tested (USB and SD only).";
            DiskList.Add(list, items, (d, why) => DriveCard(Drive(d), why), empty: empty, fold: fold, unfold: () => { Unfold(); ShowView(); });
            if (chosen is not { } drive) return;
            if (Why(drive) is { Length: > 0 } why)
            {
                // Another tool began on it since it was chosen.
                list.Children.Add(new Row("bad", Words.Refusal(drive.Number, "test", why), Theme.Bad));
                return;
            }
            list.Children.Add(ProbeCard());
            list.Children.Add(FillCard(drive));
            if (probe is { Verdict: "fake" } p) list.Children.Add(FixCard(drive, p));
            list.Children.Add(ReportCard());
        }
    }

    private Card ProbeCard()
    {
        var c = new Card("probe", "Quick probe: the real size (seconds)");
        if (step == Step.Confirm)
        {
            c.Add(new Row("warn", "Keep the drive plugged in. The probe overwrites about 50 small areas, then puts back what was there. If it is interrupted, files on the drive can be damaged: open Litmus again and press Put the saved blocks back.", Theme.Warn));
            c.Buttons(Make.Button("Start the probe", "probe", () => StartJob(LitmusWork.Probe)), Make.Button("Cancel", "close", () => Go(Step.Idle)));
            return c;
        }
        if (step == Step.Probing)
        {
            live = new(c, false);
            live.Show(status, jobStart);
            return c;
        }
        if (probe is not { } p) c.Add(new Row("info", "Writes test blocks at chosen places and reads them back, to find how much the drive really holds. The files on it stay."));
        else
        {
            var good = p is { Verdict: "real", Restored: true };
            c.Add(new Row(good ? "ok" : "bad", LitmusReport.Verdict(p, null), good ? Theme.Good : Theme.Bad, bold: true));
            if (p.Verdict is "fake" or "damaged" or "real") c.Add(new Row("size", $"Real size: about {Litmus.Size(p.Real)} of the {Litmus.Size(p.Claimed)} it says."));
            if (p.Kind == "wrap") c.Add(new Row("warn", $"It wraps round at {Litmus.Size(p.Module)}: what is written past that lands on top of the start, over the files already there.", Theme.Warn));
            else if (p.Kind == "drop" && !good) c.Add(new Row("warn", "What is written past the real size is lost.", Theme.Warn));
            c.Add(new Row(p.Restored ? "ok" : "warn", $"Files on the drive: {p.RestoreNote}  ({p.Tests} places in {LitmusReport.Duration(p.Seconds)})", p.Restored ? Theme.Text : Theme.Warn));
        }
        c.Buttons(Make.Button(probe is null ? "Probe the size (seconds)" : "Probe again", "probe", () => Go(Step.Confirm), on: !Busy && journal.Length == 0));
        return c;
    }

    private Card FillCard(LitmusDrive drive)
    {
        var c = new Card("fill", "Fill test: every free byte, and the real speeds (hours)");
        if (step == Step.Filling)
        {
            live = new(c, true);
            live.Show(status, jobStart);
            c.Buttons(Make.Button("Stop (removes the test files)", "stop", StopFill, Theme.Bad));
            return c;
        }
        if (fill is { } f)
        {
            var (icon, colour) = f.Verdict switch { "good" => ("ok", Theme.Good), "bad" => ("bad", Theme.Bad), _ => ("warn", Theme.Warn) };
            c.Add(new Row(icon, LitmusReport.Verdict(null, f), colour, bold: true));
            if (f.FullRead) c.Add(new Row("fill", $"Read back: {Litmus.Size(f.Good)} good, {(f.Over > 0 ? Litmus.Size(f.Over) : "nothing")} overwritten, {(f.Changed > 0 ? Litmus.Size(f.Changed) : "nothing")} changed."));
            if (f.FirstBad >= 0) c.Add(new Row("warn", $"Bad from about {Litmus.Size(f.FirstBad)} into the test data.", Theme.Warn));
            c.Add(new Row("speed", $"Wrote {Litmus.Size(f.Written)} at {LitmusReport.Speed(f.WriteMBs)}{(f.FullRead ? ", read at " + LitmusReport.Speed(f.ReadMBs) : "")}, in {LitmusReport.Duration(f.Seconds)}.{(f.NotRemoved.Length == 0 ? " Test files removed." : "")}"));
            if (f.NotRemoved.Length > 0) c.Add(new Row("warn", $"Not all test files could be removed: {f.NotRemoved} Delete them yourself.", Theme.Warn));
        }
        else
        {
            c.Add(new Row("info", "Fills the free space with test files, checks each one as it goes and stops at the first fault; then reads it all back. The test files are removed at the end."
                + (drive.Free > 0 ? $" {Litmus.Size(drive.Free)} free: about {LitmusReport.Duration(drive.Free / (double)(10 << 20) * 1.5)} at 10 MB/s." : "")));
        }
        var gate = Litmus.FillGate(drive, probe);
        if (gate.Length > 0) c.Add(new Row("info", gate, Theme.TextDim));
        c.Buttons(Make.Button(fill is null ? "Fill and read back (hours)" : "Fill test again", "fill", () => StartJob(LitmusWork.Fill), on: gate.Length == 0 && !Busy));
        return c;
    }

    private Card FixCard(LitmusDrive drive, LitmusProbeResult p)
    {
        var c = new Card("plus", "Make it usable at the real size");
        Litmus.FixPlan plan;
        try { plan = Litmus.Fix(drive.Number, p.Real); } catch (LitmusRefusal) { return c; }
        if (fixText.Length > 0) c.Add(new Row(fixBad ? "bad" : "ok", fixText));
        else if (step == Step.Fixing) c.Add(new Row("clock", "Making the partition and formatting it..."));
        else
        {
            c.Add(new Row("info", $"This makes one {plan.FileSystem} partition of {Litmus.Size(plan.SizeMB * (double)(1 << 20))} (label \"{plan.Label}\"), so nothing is written past the real size. The drive will still report {Litmus.Size(drive.Disk.Size)}. The memory in fake drives often fails later, so never use this drive for a rescue."));
            c.Add(new Row("warn", $"Everything on disk {drive.Number}{(drive.Letter.Length > 0 ? $" ({drive.Letter}:)" : "")} will be erased. This is the {drive.Disk.Model} that says it holds {Litmus.Size(drive.Disk.Size)}. This cannot be undone.", Theme.Bad));
            if (step == Step.FixConfirm)
            {
                c.Add(new Row("info", $"Type {code} to continue.", bold: true));
                var box = Make.Input(typed, 140).At(26, 4, 10, 4);
                box.CharacterCasing = CharacterCasing.Upper;
                var go = Make.Button("Erase and make usable", "plus", () => StartJob(LitmusWork.Fix), Theme.Bad, typed == code);
                box.TextChanged += (_, _) => go.IsEnabled = (typed = box.Text) == code;
                c.Buttons(box, go, Make.Button("Cancel", "close", () => { typed = ""; Go(Step.Idle); }));
            }
            else c.Buttons(Make.Button("Make it usable at the real size", "plus", () => { typed = ""; Go(Step.FixConfirm); }, on: !Busy));
        }
        return c;
    }

    private Card ReportCard()
    {
        var c = new Card("save", "Report");
        c.Add(report.Length > 0 ? new Row("ok", "Saved by itself: " + report) : new Row("info", $"Each test's report is saved by itself to {ReportDir}."));
        if (!storage.IsTest && isPe && !Stick.Letters().Any()) c.Add(new Row("warn", "No IanitorPE stick found: reports go to X:, which is gone at restart. Use Save report as.", Theme.Warn));
        c.Buttons(Make.Button("Save report as...", "save", SaveReport, on: probe is not null || fill is not null));
        return c;
    }

    private void Go(Step to)
    {
        step = to;
        ShowView();
    }

    // ---------------------------------------------------------------- jobs

    private void PutBack()
    {
        if (chosen is not { } d) return;
        List<string> lines = ["The blocks an interrupted probe saved are written back to this drive.", d.Disk.Line, "On any other drive they would overwrite about 50 small areas, and files there could be lost."];
        if (!Words.SerialOk(d.Disk.Serial)) lines.Add("WARNING: this drive reports no usable serial, so Litmus cannot be sure it is the one that was probed. Go on only if you are.");
        if (!Ask.Confirm(this, "Put the saved blocks back", [.. lines, $"Type {code} to confirm."], code, "Put back")) return;
        typed = code;
        StartJob(LitmusWork.Restore);
        typed = "";
    }

    private void StartJob(LitmusWork work)
    {
        if (Busy || chosen is not { } d) return;
        void Not(string why, bool bad = true)
        {
            (note, noteBad) = (why, bad);
            Go(Step.Idle);
        }
        if (storage.IsTest && d.Pretend is null) { Not("This test drive is for pictures only (it has no test file), so nothing can run on it."); return; }
        if (InUse.Writing(d.Disk) is { Length: > 0 } busy) { Not($"Nothing was started on disk {d.Number}. {busy}"); return; }
        if (dryRun)
        {
            var what = work switch { LitmusWork.Probe => "probe the real size of", LitmusWork.Fill => "fill-test the free space of", LitmusWork.Fix => "erase and make usable at the real size", _ => "put the saved blocks back on" };
            Not($"Dry run: would {what} disk {d.Number} ({d.Disk.Model}). Nothing was written.", false);
            return;
        }
        var file = JournalFile(d);
        job = new(work, d, storage, isPe, d.Pretend is { } p ? new LitmusPretendHands(p) : new LitmusWindowsHands())
        {
            Probe = probe, JournalPath = work == LitmusWork.Restore ? journal : file, ReportDir = ReportDir, RunOn = RunOn, Code = code, Typed = typed, FileBytes = storage.IsTest ? 4 << 20 : 1 << 30,
            LogPath = Path.Combine(Path.GetDirectoryName(file)!, $"fakecheck-worker-{DateTime.Now:yyyyMMdd-HHmmss}-{Random.Shared.Next(0x10000):x4}.log"),
        };
        (status, note, closeAsked, jobStart) = (null, "", false, DateTime.Now);
        step = work switch { LitmusWork.Probe => Step.Probing, LitmusWork.Fill => Step.Filling, LitmusWork.Fix => Step.Fixing, _ => Step.Restoring };
        job.Begin();
        timer.Start();
        ShowView();
    }

    /// <summary>This PC's maker and model, for the report.</summary>
    private string RunOn
    {
        get
        {
            if (runOn is not null) return runOn;
            runOn = "";
            if (storage.IsTest) return runOn;
            try
            {
                using var s = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem", new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10) });
                foreach (var o in s.Get()) runOn = $"{o["Manufacturer"]} {o["Model"]}".Trim();
            }
            catch (ManagementException) { }
            return runOn;
        }
    }

    private void StopFill()
    {
        job?.Stop();
        note = "Stopping: the test files are being removed.";
        ShowView();
    }

    private void Tick()
    {
        if (job is not { } j) return;
        var s = status = j.Status;
        if (s.Running) { live?.Show(s, jobStart); return; }
        timer.Stop();
        if (s.Report.Length > 0) report = s.Report;
        var failed = s.State == "failed";
        switch (j.Work)
        {
            case LitmusWork.Probe: probe = s.Probe ?? probe; break;
            case LitmusWork.Fill: fill = s.Fill ?? fill; break;
            case LitmusWork.Fix: if (s.Fix.Length > 0) (fixText, fixBad) = (s.Fix, failed); break;
            default: (note, noteBad) = (s.Message, failed); break;
        }
        if (failed) (note, noteBad) = (s.Message, true);
        FindJournal();
        (step, job, closeAsked) = (Step.Idle, null, false);
        ShowView();
    }

    private void SaveReport()
    {
        if (chosen is not { } d || Ask.SaveAs(this, "Save report as", Litmus.ReportName(d.Disk)) is not { } file) return;
        try
        {
            File.WriteAllText(file, LitmusReport.Text(d.Disk, probe, fill, fixText), System.Text.Encoding.ASCII);
            (note, noteBad) = ("Report saved to " + file, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (note, noteBad) = ("Could not save: " + e.Message, true); }
        ShowView();
    }

    protected override bool MayClose(bool windowsEnds)
    {
        // A picture's made-up "running" must still close.
        if (OffScreen) return true;
        if (step is Step.Probing or Step.Fixing or Step.Restoring)
        {
            if (!closeAsked)
            {
                closeAsked = true;
                (note, noteBad) = ("Wait: the drive is being written to. This takes seconds. If it does not end, press Close again to stop it.", true);
                ShowView();
                return false;
            }
            // The job ends with the program, and its journal stays.
            return MessageBox.Show(this, "The check has not ended. Stop it and close the window?\r\n\r\nIf it was writing test blocks, files on the drive can be damaged until the saved blocks are put back. The blocks are saved in " + Path.GetDirectoryName(JournalFile(chosen!)) + ". Do not use the drive before that: open Litmus again, choose this drive and press Put the saved blocks back.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        if (step == Step.Filling)
        {
            // Stopped, the job goes on unseen until its test files are gone.
            if (MessageBox.Show(this, "A fill test is running. Stop it and remove the test files?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            job?.Stop();
        }
        return true;
    }

    // ---------------------------------------------------------------- pictures

    public async Task Prepare(Launch l)
    {
        if (!storage.IsTest) return;
        if (l.Select.Length > 0) SelectDrive(int.Parse(l.Select.Split(':')[0], CultureInfo.InvariantCulture));
        if (l.State.StartsWith("auto-", StringComparison.Ordinal)) await RunOnFile(l.State[5..]);
        else if (chosen is { } d)
        {
            var size = d.Disk.Size;
            var fake = new LitmusProbeResult { Verdict = "fake", Claimed = size, Real = 31914983424, Kind = "wrap", Module = 34359738368, Tests = 47, Seconds = 6.4, Restored = true, RestoreNote = "Put back 49 saved blocks; all read back the same." };
            var real = new LitmusProbeResult { Verdict = "real", Claimed = size, Real = size, Tests = 58, Seconds = 4.9, Restored = true, RestoreNote = "Put back 60 saved blocks; all read back the same." };
            switch (l.State)
            {
                case "confirm": step = Step.Confirm; break;
                case "probing":
                    (step, jobStart) = (Step.Probing, DateTime.Now.AddSeconds(-8));
                    status = new() { Phase = "Probing the real size", Done = 21, Of = 43, Message = "Nothing written at 64.4 GB could be read back." };
                    break;
                case "fake": (probe, report) = (fake, Path.Combine(ReportDir, "fakecheck-4C5300012309-20261203-101500.txt")); break;
                case "fixconfirm": (probe, step, typed) = (fake, Step.FixConfirm, code[..3]); break;
                case "real": probe = real; break;
                case "filling":
                    (probe, step, jobStart) = (real, Step.Filling, DateTime.Now.AddSeconds(-1712));
                    status = new() { Phase = "Writing and checking", Percent = 38, Message = "23.8 GB of 62.6 GB", WriteMBs = 18.4, ReadMBs = 61.2 };
                    break;
                case "filldone":
                    (probe, report) = (real, Path.Combine(ReportDir, "fakecheck-2117E59AB3C1-20261203-140200.txt"));
                    fill = new() { Verdict = "good", Written = 62600000000, Good = 62600000000, FullRead = true, WriteMBs = 18.2, ReadMBs = 60.7, Seconds = 4430 };
                    break;
            }
        }
        ShowView();
        page.Root.ScrollToTop();
        await Task.Delay(100);
    }

    /// <summary>The real window and the real job, on a file that acts like a drive: "probe", "fill" or "plus", after a probe.</summary>
    private async Task RunOnFile(string what)
    {
        foreach (var work in what switch { "fill" => new[] { LitmusWork.Probe, LitmusWork.Fill }, "fix" => [LitmusWork.Probe, LitmusWork.Fix], _ => [LitmusWork.Probe] })
        {
            typed = code;
            StartJob(work);
            for (var i = 0; i < 1200 && step != Step.Idle; i++) await Task.Delay(100);
        }
    }
}
