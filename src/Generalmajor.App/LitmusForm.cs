using System.Globalization;
using System.Management;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Litmus, the fake drive check: is this USB stick or SD card really as big as it says, and how much of it is good?</summary>
internal sealed class LitmusForm : ToolForm, IPictures
{
    private enum Step { Idle, Confirm, Probing, Filling, FixConfirm, Fixing, Restoring }

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly bool isPe, dryRun;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 }, themeTimer = new() { Interval = 2000 };
    private ScrollPage page = null!;
    private FlowLayoutPanel list = null!;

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
    private int lastWidth;

    /// <summary>The disk the list is folded on, with its key, and how it was handed over.</summary>
    private int fold = -1;
    private string foldKey = "";
    private HandOff hand = new(-1, "none");

    public LitmusForm(Launch launch) : base("Litmus (fake drive check)", 780, OffScreen && int.TryParse(launch.Value("--height"), out var h) ? h : 680, "fakecheck")
    {
        (this.launch, storage) = (launch, launch.Storage);
        isPe = storage.IsTest || Pc.IsPe;
        dryRun = launch.Has("--dry-run");
        Build();
        timer.Tick += (_, _) => Tick();
        // Roda's theme picked anew: the same page in its colours.
        themeTimer.Tick += (_, _) =>
        {
            if (Busy || !CanFocus || !Theme.Changed()) return;
            foreach (var c in Controls.Cast<Control>().ToList()) c.Dispose();
            (BackColor, ForeColor) = (Theme.Slate, Theme.Text);
            Build();
            ShowView();
        };
        Resize += (_, _) =>
        {
            if (Math.Abs(page.Root.ClientSize.Width - lastWidth) <= 8) return;
            lastWidth = page.Root.ClientSize.Width;
            ShowView();
        };
        FormClosing += AskBeforeClosing;
        FormClosed += (_, _) => { timer.Dispose(); themeTimer.Dispose(); };
        ReadDrives();
        if (!isPe) note = Words.Why("outside", "test") + " A real stick is refused here.";
        ShowView();
        if (!OffScreen) themeTimer.Start();
    }

    private void Build()
    {
        page = new(this);
        var head = Make.Header("Litmus (fake drive check)");
        head.Location = new(18, 12);
        var sub = Make.Label("Is this USB stick or SD card as big as it says? Check it before you copy a rescue onto it.", dim: true);
        sub.Location = new(20, 46);
        var again = MakeButton("Look again", "refresh", () =>
        {
            if (Busy) return;
            ReadDrives();
            ShowView();
        });
        again.Location = new(18, 74);
        list = ScrollPage.CardList(120);
        page.Root.Controls.AddRange(head, sub, again, list);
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
        UseWaitCursor = true;
        try { drives = Litmus.Drives(storage, isPe); }
        catch (Exception e) { (drives, err) = ([], "Could not list the drives: " + e.Message); }
        finally { UseWaitCursor = false; }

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

    // ---------------------------------------------------------------- building blocks

    private int CardWidth => Math.Max(380, page.Root.ClientSize.Width - 40);

    private static RoundButton MakeButton(string text, string icon, Action click, Color? iconColour = null, bool on = true)
    {
        var b = new RoundButton(text, TextRenderer.MeasureText(text, Theme.Ui).Width + 52, 32)
        {
            Image = LitmusIcons.Get(icon, iconColour), ImageAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText, Padding = new(6, 0, 6, 0), Margin = new(0, 4, 8, 4), Enabled = on,
        };
        // After the click: the page may be built again.
        b.Click += (_, _) => b.FindForm()?.BeginInvoke(click);
        return b;
    }

    private FlowLayoutPanel Buttons(params Control[] buttons)
    {
        var f = new FlowLayoutPanel { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = new(0, 2, 0, 2), MaximumSize = new(CardWidth - 28, 0) };
        f.Controls.AddRange(buttons);
        return f;
    }

    private FlowLayoutPanel Card(string title, string icon)
    {
        var c = new CanvasFlow
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Padding = new(14, 8, 12, 10), Margin = new(0, 0, 0, 10),
            MinimumSize = new(CardWidth, 0),
        };
        c.Paint += (_, e) => Make.Fill(e.Graphics, Theme.Amber, 0, 0, 3, c.Height);
        c.Controls.Add(new LitmusRow(icon, title, CardWidth - 28, Theme.WhiteWarm, Theme.Amber, true));
        return c;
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
        return new(d.Disk, CardWidth, new()
        {
            Title = $"Disk {d.Number}   {d.Disk.Model}   {Litmus.Size(d.Disk.Size)}", IdLine = false, Lines = lines, Why = why, Chosen = mine, PartText = PartText,
            Warn = interrupted ? [$"A quick probe on this drive was interrupted. The blocks it had saved are in {journal}. Put them back before anything else."] : [],
            Buttons = interrupted ? [MakeButton("Put the saved blocks back", "undo", PutBack, on: !Busy)] : [],
            Click = Busy || mine || why.Length > 0 ? null : () => SelectDrive(d.Number),
        });
    }

    private void ShowView()
    {
        var at = -page.Root.AutoScrollPosition.Y;
        list.SuspendLayout();
        Make.Clear(list.Controls);
        live = null;
        Fill();
        list.ResumeLayout();
        page.Root.AutoScrollPosition = new(0, at);

        void Fill()
        {
            if (note.Length > 0) list.Controls.Add(new LitmusRow(noteBad ? "warn" : "info", note, CardWidth, noteBad ? Theme.Bad : Theme.Text) { BackColor = Theme.Slate, Margin = new(0, 0, 0, 8) });
            // A drive under the asked-for number that is not the one the sender meant is greyed too.
            var items = drives.Select(d => (d.Disk, Why(d) is { Length: > 0 } y ? y : hand.State == "changed" && d.Number == fold ? hand.Why : "")).ToList();
            var box = new Canvas { BackColor = Theme.Slate, Margin = new(0, 0, 0, 6) };
            var empty = drives.Count > 0 ? "No drive here can be tested (see why below). Plug in another USB stick or SD card, wait a few seconds, then press \"Look again\"."
                : "No USB stick or SD card found. Plug in the one to check, wait a few seconds, then press \"Look again\". Internal disks are not tested (USB and SD only).";
            box.Size = new(CardWidth, Math.Max(1, DiskList.Add(box, CardWidth, items, (d, why) => DriveCard(Drive(d), why), empty: empty, fold: fold, unfold: () => { Unfold(); ShowView(); })));
            list.Controls.Add(box);
            if (chosen is not { } drive) return;
            if (Why(drive) is { Length: > 0 } why)
            {
                // Another tool began on it since it was chosen.
                list.Controls.Add(new LitmusRow("bad", Words.Refusal(drive.Number, "test", why), CardWidth, Theme.Bad));
                return;
            }
            list.Controls.Add(ProbeCard(CardWidth - 28));
            list.Controls.Add(FillCard(drive, CardWidth - 28));
            if (probe is { Verdict: "fake" } p) list.Controls.Add(FixCard(drive, p, CardWidth - 28));
            list.Controls.Add(ReportCard(CardWidth - 28));
        }
    }

    private FlowLayoutPanel ProbeCard(int w)
    {
        var c = Card("Quick probe: the real size (seconds)", "probe");
        if (step == Step.Confirm)
        {
            c.Controls.Add(new LitmusRow("warn", "Keep the drive plugged in. The probe overwrites about 50 small areas, then puts back what was there. If it is interrupted, files on the drive can be damaged: open Litmus again and press Put the saved blocks back.", w, Theme.Warn));
            c.Controls.Add(Buttons(MakeButton("Start the probe", "probe", () => StartJob(LitmusWork.Probe)), MakeButton("Cancel", "close", () => Go(Step.Idle))));
            return c;
        }
        if (step == Step.Probing)
        {
            live = new(c, w, false);
            live.Show(status, jobStart);
            return c;
        }
        if (probe is not { } p) c.Controls.Add(new LitmusRow("info", "Writes test blocks at chosen places and reads them back, to find how much the drive really holds. The files on it stay.", w));
        else
        {
            var good = p is { Verdict: "real", Restored: true };
            c.Controls.Add(new LitmusRow(good ? "ok" : "bad", LitmusReport.Verdict(p, null), w, good ? Theme.Good : Theme.Bad, bold: true));
            if (p.Verdict is "fake" or "damaged" or "real") c.Controls.Add(new LitmusRow("size", $"Real size: about {Litmus.Size(p.Real)} of the {Litmus.Size(p.Claimed)} it says.", w));
            if (p.Kind == "wrap") c.Controls.Add(new LitmusRow("warn", $"It wraps round at {Litmus.Size(p.Module)}: what is written past that lands on top of the start, over the files already there.", w, Theme.Warn));
            else if (p.Kind == "drop" && !good) c.Controls.Add(new LitmusRow("warn", "What is written past the real size is lost.", w, Theme.Warn));
            c.Controls.Add(new LitmusRow(p.Restored ? "ok" : "warn", $"Files on the drive: {p.RestoreNote}  ({p.Tests} places in {LitmusReport.Duration(p.Seconds)})", w, p.Restored ? Theme.Text : Theme.Warn));
        }
        c.Controls.Add(Buttons(MakeButton(probe is null ? "Probe the size (seconds)" : "Probe again", "probe", () => Go(Step.Confirm), on: !Busy && journal.Length == 0)));
        return c;
    }

    private FlowLayoutPanel FillCard(LitmusDrive drive, int w)
    {
        var c = Card("Fill test: every free byte, and the real speeds (hours)", "fill");
        if (step == Step.Filling)
        {
            live = new(c, w, true);
            live.Show(status, jobStart);
            c.Controls.Add(Buttons(MakeButton("Stop (removes the test files)", "stop", StopFill, Theme.Bad)));
            return c;
        }
        if (fill is { } f)
        {
            var (icon, colour) = f.Verdict switch { "good" => ("ok", Theme.Good), "bad" => ("bad", Theme.Bad), _ => ("warn", Theme.Warn) };
            c.Controls.Add(new LitmusRow(icon, LitmusReport.Verdict(null, f), w, colour, bold: true));
            if (f.FullRead) c.Controls.Add(new LitmusRow("fill", $"Read back: {Litmus.Size(f.Good)} good, {(f.Over > 0 ? Litmus.Size(f.Over) : "nothing")} overwritten, {(f.Changed > 0 ? Litmus.Size(f.Changed) : "nothing")} changed.", w));
            if (f.FirstBad >= 0) c.Controls.Add(new LitmusRow("warn", $"Bad from about {Litmus.Size(f.FirstBad)} into the test data.", w, Theme.Warn));
            c.Controls.Add(new LitmusRow("speed", $"Wrote {Litmus.Size(f.Written)} at {LitmusReport.Speed(f.WriteMBs)}{(f.FullRead ? ", read at " + LitmusReport.Speed(f.ReadMBs) : "")}, in {LitmusReport.Duration(f.Seconds)}.{(f.NotRemoved.Length == 0 ? " Test files removed." : "")}", w));
            if (f.NotRemoved.Length > 0) c.Controls.Add(new LitmusRow("warn", $"Not all test files could be removed: {f.NotRemoved} Delete them yourself.", w, Theme.Warn));
        }
        else
        {
            c.Controls.Add(new LitmusRow("info", "Fills the free space with test files, checks each one as it goes and stops at the first fault; then reads it all back. The test files are removed at the end."
                + (drive.Free > 0 ? $" {Litmus.Size(drive.Free)} free: about {LitmusReport.Duration(drive.Free / (double)(10 << 20) * 1.5)} at 10 MB/s." : ""), w));
        }
        var gate = Litmus.FillGate(drive, probe);
        if (gate.Length > 0) c.Controls.Add(new LitmusRow("info", gate, w, Theme.TextDim));
        c.Controls.Add(Buttons(MakeButton(fill is null ? "Fill and read back (hours)" : "Fill test again", "fill", () => StartJob(LitmusWork.Fill), on: gate.Length == 0 && !Busy)));
        return c;
    }

    private FlowLayoutPanel FixCard(LitmusDrive drive, LitmusProbeResult p, int w)
    {
        var c = Card("Make it usable at the real size", "fix");
        Litmus.FixPlan plan;
        try { plan = Litmus.Fix(drive.Number, p.Real); } catch (LitmusRefusal) { return c; }
        if (fixText.Length > 0) c.Controls.Add(new LitmusRow(fixBad ? "bad" : "ok", fixText, w));
        else if (step == Step.Fixing) c.Controls.Add(new LitmusRow("clock", "Making the partition and formatting it...", w));
        else
        {
            c.Controls.Add(new LitmusRow("info", $"This makes one {plan.FileSystem} partition of {Litmus.Size(plan.SizeMB * (double)(1 << 20))} (label \"{plan.Label}\"), so nothing is written past the real size. The drive will still report {Litmus.Size(drive.Disk.Size)}. The memory in fake drives often fails later, so never use this drive for a rescue.", w));
            c.Controls.Add(new LitmusRow("warn", $"Everything on disk {drive.Number}{(drive.Letter.Length > 0 ? $" ({drive.Letter}:)" : "")} will be erased. This is the {drive.Disk.Model} that says it holds {Litmus.Size(drive.Disk.Size)}. This cannot be undone.", w, Theme.Bad));
            if (step == Step.FixConfirm)
            {
                c.Controls.Add(new LitmusRow("info", $"Type {code} to continue.", w, bold: true));
                var box = new TextBox { Width = 140, Font = Theme.UiBold, CharacterCasing = CharacterCasing.Upper, BackColor = Theme.SlateDark, ForeColor = Theme.Text, Margin = new(26, 8, 8, 4), Text = typed };
                var go = MakeButton("Erase and make usable", "fix", () => StartJob(LitmusWork.Fix), Theme.Bad, typed == code);
                box.TextChanged += (_, _) => go.Enabled = (typed = box.Text) == code;
                c.Controls.Add(Buttons(box, go, MakeButton("Cancel", "close", () => { typed = ""; Go(Step.Idle); })));
            }
            else c.Controls.Add(Buttons(MakeButton("Make it usable at the real size", "fix", () => { typed = ""; Go(Step.FixConfirm); }, on: !Busy)));
        }
        return c;
    }

    private FlowLayoutPanel ReportCard(int w)
    {
        var c = Card("Report", "save");
        c.Controls.Add(report.Length > 0 ? new LitmusRow("ok", "Saved by itself: " + report, w) : new LitmusRow("info", $"Each test's report is saved by itself to {ReportDir}.", w));
        if (!storage.IsTest && isPe && !Stick.Letters().Any()) c.Controls.Add(new LitmusRow("warn", "No IanitorPE stick found: reports go to X:, which is gone at restart. Use Save report as.", w, Theme.Warn));
        c.Controls.Add(Buttons(MakeButton("Save report as...", "save", SaveReport, on: probe is not null || fill is not null)));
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

    private void AskBeforeClosing(object? sender, FormClosingEventArgs e)
    {
        // A picture's made-up "running" must still close.
        if (OffScreen) return;
        if (step is Step.Probing or Step.Fixing or Step.Restoring)
        {
            if (!closeAsked)
            {
                (e.Cancel, closeAsked) = (true, true);
                (note, noteBad) = ("Wait: the drive is being written to. This takes seconds. If it does not end, press Close again to stop it.", true);
                ShowView();
                return;
            }
            // The job ends with the program, and its journal stays.
            e.Cancel = MessageBox.Show(this, "The check has not ended. Stop it and close the window?\r\n\r\nIf it was writing test blocks, files on the drive can be damaged until the saved blocks are put back. The blocks are saved in " + Path.GetDirectoryName(JournalFile(chosen!)) + ". Do not use the drive before that: open Litmus again, choose this drive and press Put the saved blocks back.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        }
        else if (step == Step.Filling)
        {
            // Stopped, the job goes on unseen until its test files are gone.
            if (MessageBox.Show(this, "A fill test is running. Stop it and remove the test files?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) job?.Stop();
            else e.Cancel = true;
        }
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
        page.Root.AutoScrollPosition = Point.Empty;
        await Task.Delay(100);
    }

    /// <summary>The real window and the real job, on a file that acts like a drive: "probe", "fill" or "fix", after a probe.</summary>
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
