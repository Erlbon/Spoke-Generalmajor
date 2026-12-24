using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Salvage: gets the files back from a disk that was formatted by mistake. One page, steps from top to bottom.</summary>
internal sealed class SalvageForm : ToolForm, IPictures
{
    private enum Step { Idle, Scanning, Restoring, PhotoRec }

    private const string Name_ = "Salvage (recover formatted disk)", PickAnother = " Press Change and pick another disk (not the formatted disk).";
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly SalvageTools tools;
    private readonly string work, stick;
    private readonly ScrollPage page;
    private readonly FlowLayoutPanel list = ScrollPage.CardList(120);
    private readonly TreeView view = new()
    {
        CheckBoxes = true, BackColor = Theme.SlateDark, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = Theme.Ui, ItemHeight = 22, HideSelection = false, Margin = new(0, 4, 0, 4), LineColor = Theme.LineSoft, Height = 330,
        DrawMode = TreeViewDrawMode.OwnerDrawText,
    };
    private readonly TextBox findBox = new() { Width = 170, BackColor = Theme.SlateDark, ForeColor = Theme.Text, Margin = new(8, 8, 4, 4) };
    private readonly Label findNote = Make.Label("", dim: true);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };

    private readonly List<SalvagePatient> files = [];
    private readonly Dictionary<string, SalvageProbe> probes = [];
    private IReadOnlyList<SalvagePatient> patients = [];
    private SalvagePatient? cur;
    private HandOff hand = new(-1, "none");
    private bool looked, folded, muted, probing;
    private int lastWidth, ticks;

    // The chosen disk
    private Step step;
    private string note = "", target = "", targetWhy = "";
    private bool noteBad, anyHealth, anyFileSystem, treeBroken;
    private SalvageJob? job;
    private WorkerStatus? status;
    private SavedScan? sample;
    private ScanResult? found;
    private SalvageTree? tree;
    private RestoreResult? restored;
    private int zeros;
    private SalvagePhotoRec? photoRec;
    private PhotoRecResult? carved;
    private List<(int Disk, int Pid)> notes = [];
    private Process? effigi;
    private int findAt = -1;

    // What is drawn now
    private RoundButton? restoreButton;
    private SalvageRow? tickLine, progress;
    private SalvageBar? bar;
    private int badDrawn;

    public SalvageForm(Launch launch) : base(Name_, 820, 760, "unformat")
    {
        (this.launch, storage) = (launch, launch.Storage);
        string Test(string name) => storage.IsTest ? launch.Value(name) : "";
        tools = new(Test("--python"), Test("--worker"), Test("--photorec"));
        work = Test("--workdir") is { Length: > 0 } w ? w : Path.Combine(Path.GetTempPath(), "generalmajor-salvage");
        stick = storage.IsTest ? "" : Stick.Letters().FirstOrDefault() ?? "";

        page = new(this);
        var header = Make.Header(Name_);
        header.Location = new(18, 12);
        var sub = Make.Label("Get the files back from a disk that was formatted by mistake. The disk is only read, never written.", dim: true);
        sub.Location = new(20, 46);
        var again = MakeButton("Look again", "refresh", () => { if (step == Step.Idle) { Look(); Draw(); } });
        again.Location = new(20, 74);
        var image = MakeButton("Scan an image file...", "image", PickImage);
        image.Location = new(again.Right + 4, 74);
        page.Root.Controls.AddRange(header, sub, again, image, list);
        page.AddFoot("Engine: RecuperaBit by Andrea Lazzarotto (GPL-3; its source is beside it in tools\\recuperabit). PhotoRec by Christophe Grenier (GPL). The window and worker are Ianitor's own.");
        page.Foot.Resize += (_, _) => FitFoot();
        FitFoot();

        view.DrawNode += DrawNode;
        view.BeforeExpand += (_, e) =>
        {
            if (e.Node is not { Tag: SalvageNode n, Nodes: [{ Tag: null }] }) return;
            muted = true;
            view.BeginUpdate();
            e.Node.Nodes.Clear();
            AddKids(e.Node.Nodes, n);
            view.EndUpdate();
            muted = false;
        };
        view.AfterCheck += (_, e) =>
        {
            if (muted || e.Node is not { Tag: SalvageNode n }) return;
            tree!.Tick(n, e.Node.Checked);
            TicksChanged();
        };
        findBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Return) return;
            e.SuppressKeyPress = true;
            Find();
        };
        findBox.TextChanged += (_, _) => findAt = -1;
        timer.Tick += (_, _) => Tick();
        Resize += (_, _) =>
        {
            var w = page.Root.ClientSize.Width;
            if (Math.Abs(w - lastWidth) <= 8) return;
            lastWidth = w;
            Draw();
        };
        FormClosing += Closing_;
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            // The worker may still be saving: its note goes with it.
            if (job is not { Running: true }) ClearNotes();
        };
        Look();
        Draw();
    }

    private void FitFoot()
    {
        var (foot, credit) = (page.Foot, page.Foot.Controls[0]);
        var w = Math.Max(240, foot.ClientSize.Width - 180);
        credit.MaximumSize = new(w, 0);
        var h = Math.Max(52, Make.HeightAt(credit, w) + 20);
        if (foot.Height != h) foot.Height = h;
        credit.Location = new(22, (foot.ClientSize.Height - credit.Height) / 2);
    }

    private bool Busy => step != Step.Idle;

    private SalvageProbe? Probed => cur is { } p ? probes.GetValueOrDefault(p.Id) : null;

    private string Gate => cur is not { } p ? "This disk cannot be the formatted disk." : p.Gate(tools.Engine, Probed, anyHealth, anyFileSystem) is { Length: > 0 } no ? no : probing ? "Reading what is on the disk..." : "";

    /// <summary>On the stick, so that it outlives a restart.</summary>
    private string ScanDir => storage.IsTest || stick.Length == 0 && Pc.IsPe ? Path.Combine(work, "scans") : stick.Length > 0 ? stick + @":\ianitorpe\recovered\scans" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spoke-Generalmajor", "scans");

    private string RecoveredRoot => storage.IsTest ? launch.Value("--target") is { Length: > 0 } t ? t : Path.Combine(work, "recovered") : stick.Length > 0 ? stick + @":\ianitorpe\recovered" : "";

    private void Say(string text, bool bad = false) => (note, noteBad) = (text, bad);

    private void SayNow(string text, bool bad = false)
    {
        Say(text, bad);
        Draw();
    }

    // ---------------------------------------------------------------- the disks

    private SalvagePatient? Numbered(int number) => patients.FirstOrDefault(p => p.Disk.Number == number);

    private void Look()
    {
        var was = cur;
        var first = !looked;
        looked = true;
        cur = null;
        probes.Clear();
        var bad = "";
        Cursor.Current = Cursors.WaitCursor;
        try { patients = [.. SalvagePatient.Read(storage, Pc.IsPe), .. files]; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or System.Management.ManagementException) { (patients, bad) = ([.. files], "Could not list the disks: " + e.Message); }
        finally { Cursor.Current = Cursors.Default; }
        if (first && launch.Disk >= 0)
        {
            // A disk that is refused, or is another one now, is never chosen.
            hand = HandOff.Resolve(patients.Select(p => p.Disk).ToList(), launch.Disk, launch.Key, launch.From, "search", d => Numbered(d.Number)!.Why);
            folded = hand.Fold;
            if (hand.Chosen is { } d) cur = Numbered(d.Number);
        }
        else if (was is not null)
        {
            // Kept only when it is still the same disk, and still allowed.
            if (patients.FirstOrDefault(p => p.Id == was.Id) is not { } p) bad = $"Disk {was.Disk.Number} is not here any more. Choose the disk again.";
            else if (!p.IsFile && p.Disk.Key != was.Disk.Key) bad = $"Disk {p.Disk.Number} is another disk now (a disk was plugged in or out). Choose the disk again.";
            else if (p.Why.Length > 0) bad = Words.Refusal(p.Disk.Number, "search", p.Why);
            else cur = p;
        }
        Reset();
        if (bad.Length > 0) Say(bad, true);
    }

    private void Reset()
    {
        step = Step.Idle;
        (status, sample, found, tree, restored, carved) = (null, null, null, null, null, null);
        (anyHealth, anyFileSystem, treeBroken, target, targetWhy, findAt) = (false, false, false, "", "", -1);
        Say("");
        view.Nodes.Clear();
        ReadProbe();
    }

    /// <summary>What is on the chosen disk now: a few sectors.</summary>
    private async void ReadProbe()
    {
        if (cur is not { Why: "" } p || probes.ContainsKey(p.Id)) return;
        if (p.Probe.Length > 0) { probes[p.Id] = SalvageProbe.Parse(p.Probe); return; }
        if (OffScreen || !tools.Engine) return;
        probing = true;
        var said = await Task.Run(() => SalvageJob.Probe(tools, p, work));
        if (IsDisposed) return;
        probing = false;
        probes[p.Id] = said;
        if (cur?.Id == p.Id) Draw(); else ReadProbe();
    }

    private void Choose(int number)
    {
        if (Busy || Numbered(number) is not { Why: "" } p) return;
        (cur, folded) = (p, true);
        Reset();
        Draw();
    }

    private void PickImage()
    {
        if (Busy) return;
        using var d = new OpenFileDialog { Filter = "Disk images (*.img;*.dd;*.raw;*.bin;*.vhd;*.001)|*.img;*.dd;*.raw;*.bin;*.vhd;*.001|All files (*.*)|*.*", Title = "An image (a sector-by-sector copy) of the formatted disk" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (d.FileName.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { SayNow("A .vhdx is not a plain image. Convert it to an .img file in Effigi first, and scan that file here.", true); return; }
        var p = SalvagePatient.OfFile(d.FileName, 100 + files.Count);
        if (files.FirstOrDefault(f => f.Source.Equals(p.Source, StringComparison.OrdinalIgnoreCase)) is { } had) files[files.IndexOf(had)] = p = p with { Disk = p.Disk with { Number = had.Disk.Number } };
        else files.Add(p);
        (cur, folded) = (p, true);
        Look();
        Draw();
    }

    private void OpenEffigi()
    {
        var p = cur!;
        string[] args = ["--tool", "effigi", "--disk", p.Disk.Number.ToString(inv), "--key", p.Disk.KeyArg, "--from", "unformat", "--from-pid", Environment.ProcessId.ToString(inv)];
        if (storage.IsTest) { SayNow("Test mode: Effigi is not opened. It would get: " + string.Join(' ', args)); return; }
        if (effigi is { HasExited: false }) { SayNow("Effigi is already open."); return; }
        try { effigi = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false }); }
        catch (Win32Exception e) { SayNow("Effigi could not be opened: " + e.Message, true); return; }
        SayNow("Effigi is open: copy this disk to a sound one, then recover the files from the copy here.");
    }

    // ---------------------------------------------------------------- the page

    private int CardWidth => Math.Max(420, page.Root.ClientSize.Width - 40);

    private static RoundButton MakeButton(string text, string icon, Action click, Color? iconColour = null, bool on = true, int height = 32, bool bold = false)
    {
        var b = new RoundButton(text, TextRenderer.MeasureText(text, Theme.Ui).Width + 52, height)
        {
            Image = SalvageIcons.Get(icon, iconColour), ImageAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText, Padding = new(6, 0, 6, 0), Margin = new(0, 4, 8, 4), Enabled = on, Font = bold ? Theme.UiBold : Theme.Ui,
        };
        // After the click: the page may be built again.
        b.Click += (_, _) => b.FindForm()?.BeginInvoke(click);
        return b;
    }

    private FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        var f = new FlowLayoutPanel { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = new(0, 2, 0, 2), MaximumSize = new(CardWidth - 28, 0) };
        f.Controls.AddRange(buttons);
        return f;
    }

    /// <summary>The whole page, as it is now.</summary>
    private void Draw()
    {
        var at = -page.Root.AutoScrollPosition.Y;
        list.SuspendLayout();
        foreach (var kept in new Control[] { view, findBox, findNote }) kept.Parent?.Controls.Remove(kept);
        Make.Clear(list.Controls);
        (restoreButton, tickLine, progress, bar) = (null, null, null, null);
        if (note.Length > 0) list.Controls.Add(new SalvageRow(noteBad ? "warn" : "info", note, CardWidth, noteBad ? Theme.Bad : Theme.Text) { BackColor = Theme.Slate, Margin = new(0, 0, 0, 8) });
        list.Controls.Add(Disks());
        if (cur is { Why: "" } p) list.Controls.AddRange(ScanCard(p), FoundCard(), RestoreCard(), PhotoRecCard());
        else if (cur is null && note.Length == 0 && hand.Line.Length == 0) list.Controls.Add(new SalvageRow("info", "Choose the disk that was formatted.", CardWidth, Theme.TextDim) { BackColor = Theme.Slate });
        list.ResumeLayout();
        page.Root.AutoScrollPosition = new(0, at);
    }

    private Panel Disks()
    {
        var w = CardWidth;
        var sec = new Panel { BackColor = Theme.Slate, Margin = new(0, 0, 0, 10) };
        sec.Controls.Add(new SalvageRow("disk", "1  The formatted disk", 400, Theme.WhiteWarm, Theme.Amber, bold: true) { BackColor = Theme.Slate });
        // Folded on a disk that is not the one the sender meant: greyed, with that reason.
        var items = patients.Select(p => (p.Disk, folded && hand.State == "changed" && p.Disk.Number == hand.Asked ? hand.Why : p.Why)).ToList();
        var fold = !folded ? -1 : cur?.Disk.Number ?? (hand.Fold ? hand.Asked : -1);
        var says = hand.Line.Length > 0 && (cur is null ? fold >= 0 || hand.Bad : cur.Disk.Number == hand.Asked && fold >= 0);
        var y = DiskList.Add(sec, w, items, (d, why) => PatientCard(Numbered(d.Number)!, why, w), 30,
            items.Count > 0 ? "No disk can be the formatted disk here." : "No disk found. Connect the disk that was formatted, wait a few seconds, then press \"Look again\". Or scan an image file of it.",
            fold, () => { folded = false; Draw(); }, says ? hand.Line : "", hand.Bad);
        sec.Size = new(w, y);
        return sec;
    }

    private DiskCard PatientCard(SalvagePatient p, string why, int width)
    {
        var chosen = cur?.Disk.Number == p.Disk.Number;
        var (lines, warn, danger, buttons) = (new List<string>(), new List<string>(), new List<string>(), new List<Control>());
        if (p.IsFile) lines.Add("In " + Path.GetDirectoryName(p.Source));
        if (why.Length == 0)
        {
            // It is only read: another tool on it is a warning.
            if (!p.IsFile && InUse.Notes(p.Disk).Any(n => n.Pid != job?.Pid)) { var (text, wipe) = InUse.Reading(p.Disk, "recover"); (wipe ? danger : warn).Add(text); }
            if (chosen) ChosenLines(p, lines, warn, danger, buttons);
        }
        return new(p.Disk, width, new()
        {
            Title = p.IsFile ? $"{Path.GetFileName(p.Source)}   {Words.Size(p.Disk.Size)}" : "", Badge = p.IsFile ? "IMG" : "", KindLine = p.IsFile ? "Image file" : "", IdLine = !p.IsFile, Lines = lines, Warn = warn, Danger = danger, Why = why,
            Chosen = chosen, Buttons = buttons, Click = Busy ? null : () => Choose(p.Disk.Number), StripPaint = p.IsFile ? ImageStrip : null,
        });
    }

    private static void ImageStrip(Control c, Graphics g)
    {
        Make.Fill(g, Theme.SlateDark, 0, 0, c.Width, c.Height);
        using var font = new Font("Calibri", 9);
        TextRenderer.DrawText(g, "No partitions that can be read", font, new Rectangle(4, 0, c.Width - 8, c.Height), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    private void ChosenLines(SalvagePatient p, List<string> lines, List<string> warn, List<string> danger, List<Control> buttons)
    {
        var (level, health) = p.HealthSaid;
        if (level == "warn")
        {
            warn.AddRange(health);
            if (anyHealth) lines.Add("Scanning it anyway, as you chose.");
            else
            {
                warn.Add("This disk may be failing. A scan reads the whole disk, and a failing disk can stop working at any read. Copy it to another disk first, then scan the copy.");
                buttons.Add(MakeButton("Copy it first", "copy", OpenEffigi, on: !Busy));
                buttons.Add(MakeButton("Scan it anyway", "play", () => { anyHealth = true; Draw(); }, Theme.Warn, !Busy));
            }
        }
        else lines.Add(string.Join(' ', health));
        if (p.Disk.Media == "SSD") warn.Add("This is an SSD. When an SSD is formatted, Windows tells it the whole disk is free, and it usually wipes it within seconds. The scan may find nothing: that is the SSD, not the tool.");
        if (Probed is not { } probe) return;
        if (probe.Error.Length > 0) { danger.Add(probe.Error); return; }
        lines.AddRange(probe.Parts.Select(q => q.Line));
        if (probe.Parts.Count == 0) lines.Add("No partitions and no file system that this tool knows.");
        if (probe.HasNtfs) return;
        warn.Add(probe.Main is { Fs: { Length: > 0 } fs } && fs != "empty" ? $"This is {fs}. This tool reads NTFS only." : "No NTFS found on this disk. This tool reads NTFS only.");
        lines.Add("PhotoRec (step 5) finds pictures and documents by their content, without names or folders. If the disk was NTFS before it was formatted, a scan may still find the old files.");
        if (anyFileSystem) return;
        buttons.Add(MakeButton("Try PhotoRec", "carve", StartPhotoRec, on: !Busy && tools.PhotoRec.Length > 0));
        buttons.Add(MakeButton("Scan it anyway (it was NTFS before)", "play", () => { anyFileSystem = true; Draw(); }, on: !Busy));
    }

    private SalvageRow Dim(string icon, string text) => new(icon, text, CardWidth - 28, Theme.TextDim);

    private SalvageCard ScanCard(SalvagePatient p)
    {
        var (w, gate) = (CardWidth - 28, Gate);
        var c = new SalvageCard("2  Scan: look for the old files (reads only)", "search", CardWidth, gate.Length > 0 && tree is null);
        SalvageRow Row(string icon, string text, bool bold = false) => new(icon, text, w, bold: bold);
        RoundButton Scan(string text, string icon) => MakeButton(text, icon, () => StartScan(false), on: gate.Length == 0 && !Busy);
        if (step == Step.Scanning)
        {
            var rebuild = job?.Mode == "tree";
            if (!rebuild) c.Controls.Add(bar = new(status?.Pct ?? 0, w));
            c.Controls.Add(progress = Row("clock", ProgressText()));
            badDrawn = status?.BadBlocks ?? 0;
            if (badDrawn > 0) c.Controls.Add(new SalvageRow("warn", $"{badDrawn} blocks could not be read (they count as empty). The disk is failing: stop and copy it first if you can.", w, Theme.Warn));
            c.Controls.Add(rebuild ? Dim("info", "Rebuilding the file list from the saved scan. The disk is not read again.")
                : Dim("save", $"Saved on {(stick.Length > 0 || storage.IsTest || Pc.IsPe ? "the stick" : "this PC")} as it goes: if the PC stops, pick this disk again and the scan goes on from there."));
            c.Controls.Add(ButtonRow(MakeButton("Stop (keeps what was read)", "stop", StopJob, Theme.Bad)));
        }
        else if (tree is not null)
        {
            c.Controls.Add(new SalvageRow("ok", found is { } r ? $"Found {r.Files} files in {r.Partitions} NTFS partition(s){(r.Seconds is > 0 and { } s ? ", in " + SalvageJob.Duration(s) : "")}." : "Scan finished.", w, Theme.Good));
            c.Controls.Add(ButtonRow(MakeButton("Scan again", "refresh", () => StartScan(false), on: !Busy)));
        }
        else if ((sample ?? (Busy ? null : p.Saved(ScanDir))) is { } saved)
        {
            if (!saved.Done)
            {
                c.Controls.Add(Row("save", $"A scan of this disk was stopped at {saved.Pct.ToString("0.#", inv)} % (saved {saved.When}).", bold: true));
                c.Controls.Add(ButtonRow(MakeButton("Go on from there", "play", () => StartScan(true), on: gate.Length == 0), Scan("Start again", "refresh")));
                c.Controls.Add(Dim("info", "Start again deletes this saved scan and reads the disk from the beginning."));
            }
            else
            {
                c.Controls.Add(Row("save", $"A finished scan of this disk is saved ({saved.When}).", bold: true));
                var usable = saved.HasTree && !treeBroken;
                if (!usable) c.Controls.Add(Dim("info", "Takes about a minute; the disk is not read again."));
                c.Controls.Add(ButtonRow(usable ? MakeButton("Show what it found", "folder", OpenSaved) : MakeButton("Rebuild the file list from the saved scan", "refresh", StartRebuild, on: gate.Length == 0), Scan("Scan again", "refresh")));
                c.Controls.Add(Dim("info", "Scan again deletes this saved scan and reads the whole disk again."));
            }
        }
        else
        {
            c.Controls.Add(Row("info", $"Reads all {Words.Size(p.Disk.Size)} once and rebuilds the folders from what the format left. Nothing is written to the formatted disk. The time left shows once it runs."));
            if (gate.Length > 0) c.Controls.Add(Dim("info", gate));
            c.Controls.Add(ButtonRow(Scan("Scan the disk", "search")));
        }
        return c;
    }

    private SalvageCard FoundCard()
    {
        var w = CardWidth - 28;
        var c = new SalvageCard("3  What was found", "folder", CardWidth, tree is null);
        if (tree is not { } t)
        {
            c.Controls.Add(Dim("info", "The files and folders show here after the scan, all ticked."));
            return c;
        }
        c.Controls.Add(ButtonRow([.. new (FileKind?, string, string)[] { (null, "All", "all"), (FileKind.Pictures, "Pictures", "picture"), (FileKind.Documents, "Documents", "file"), (FileKind.Video, "Video", "video"), (FileKind.Other, "Other", "other") }.Select(f =>
        {
            var b = MakeButton($"{f.Item2}  {t.Count(f.Item1)}", f.Item3, () => Show(f.Item1));
            if (t.Filter == f.Item1) (b.BackColor, b.Edge, b.Font) = (Theme.SlateSel, Theme.Amber, Theme.UiBold);
            return b;
        })]));
        view.Width = w;
        c.Controls.Add(view);
        if (t.LostFolders > 0) c.Controls.Add(Dim("lost", "A \"Lost folder\" held files whose folder name the format wiped. They stay together and are restored under that name; rename it afterwards."));
        c.Controls.Add(tickLine = new("tick", t.TickedLine, w, bold: true));
        c.Controls.Add(ButtonRow(MakeButton("Tick all", "tick", () => TickAll(true), on: !Busy), MakeButton("Untick all", "untick", () => TickAll(false), on: !Busy), findBox, MakeButton("Find a name", "search", Find)));
        findNote.MaximumSize = new(w, 0);
        c.Controls.Add(findNote);
        return c;
    }

    private SalvageCard RestoreCard()
    {
        var w = CardWidth - 28;
        var c = new SalvageCard("4  Restore to", "save", CardWidth, tree is null);
        SalvageRow Red(string text, bool bold = false) => new("bad", text, w, Theme.Bad, bold: bold);
        if (step == Step.Restoring)
        {
            c.Controls.Add(bar = new(status?.Pct ?? 0, w));
            c.Controls.Add(progress = new("clock", ProgressText(), w));
            c.Controls.Add(ButtonRow(MakeButton("Stop", "stop", StopJob, Theme.Bad)));
            return c;
        }
        if (target.Length > 0)
        {
            var free = "";
            try { if (new DriveInfo(target[..1]) is { IsReady: true } d) free = $" ({Words.Size(d.AvailableFreeSpace)} free)"; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            c.Controls.Add(new SalvageRow("folder", target + free, w, bold: true));
        }
        else c.Controls.Add(new SalvageRow("warn", targetWhy.Length > 0 ? targetWhy : "Choose where the files go: press Change.", w, Theme.Warn));
        c.Controls.Add(Dim("info", "Never save onto the formatted disk itself: that would overwrite the files you want back."));
        c.Controls.Add(ButtonRow(MakeButton("Change...", "folder", PickTarget, on: !Busy)));
        if (tree is not null)
        {
            c.Controls.Add(ButtonRow(restoreButton = MakeButton("Restore", "save", StartRestore, height: 36, bold: true)));
            ShowRestoreButton();
        }
        if (restored is not { } r) return c;
        var ok = r.Restored > 0;
        c.Controls.Add(new SalvageRow(ok ? "ok" : "bad", $"{r.Restored} {(r.Restored == 1 ? "file" : "files")} restored, {Words.Size(r.Bytes)}{(r.Stopped ? ". Stopped before the end." : ".")}", w, ok ? Theme.Good : Theme.Bad, bold: true));
        if (r.Failed.Count > 0)
        {
            c.Controls.Add(Red($"{r.Failed.Count} {(r.Failed.Count == 1 ? "file could not be restored (no empty file was left in its place):" : "files could not be restored (no empty file was left in their place):")}", bold: true));
            foreach (var (path, why) in r.Failed.Take(8)) c.Controls.Add(Red($"{path}: {why}"));
            if (r.Failed.Count > 8) c.Controls.Add(Red($"and {r.Failed.Count - 8} more: see the report."));
        }
        if (r.Damaged > 0) c.Controls.Add(new SalvageRow("warn", $"{r.Damaged} restored but may be damaged (parts could not be read): see the report.", w, Theme.Warn));
        if (zeros > 0) c.Controls.Add(new SalvageRow("warn", $"{zeros} of the restored files {(zeros == 1 ? "holds" : "hold")} only zeros: the disk itself no longer has what was in {(zeros == 1 ? "it" : "them")}. An SSD clears old data soon after a format.", w, Theme.Warn));
        if (r.Report.Length > 0) c.Controls.Add(new SalvageRow("save", "Report beside the files: " + r.Report, w));
        c.Controls.Add(OpenRow(r.Out));
        return c;
    }

    private FlowLayoutPanel OpenRow(string folder) => ButtonRow(MakeButton(Pc.IsPe || storage.IsTest ? "Open in Dossier" : "Open the folder", "folder", () => OpenFolder(folder)));

    private SalvageCard PhotoRecCard()
    {
        var w = CardWidth - 28;
        var c = new SalvageCard("5  Second try: PhotoRec", "carve", CardWidth);
        if (step == Step.PhotoRec)
        {
            c.Controls.Add(progress = new("clock", ProgressText(), w));
            if (photoRec!.Progress() is { } at) c.Controls.Add(bar = new(at.Pct, w));
            c.Controls.Add(ButtonRow(MakeButton("Stop PhotoRec", "stop", () => StopPhotoRec(), Theme.Bad)));
            return c;
        }
        c.Controls.Add(new SalvageRow("info", "Second try for missing files. PhotoRec recognises file types by their content and saves them without names or folders.", w));
        if (carved is { Error.Length: > 0 } failed) c.Controls.Add(new SalvageRow("bad", failed.Error, w, Theme.Bad));
        if (carved is { } r && (r.Error.Length == 0 || r.Total > 0))
        {
            c.Controls.Add(new SalvageRow(r.Total > 0 ? "ok" : "bad", $"PhotoRec found {r.Total} files, {Words.Size(r.Bytes)}{(r is { Stopped: true, Full: false } ? " (stopped before the end)" : "")}.", w, r.Total > 0 ? Theme.Good : Theme.Bad, bold: true));
            if (r.Full) c.Controls.Add(new SalvageRow("warn", "The place the files go is full, so PhotoRec stopped before the end. The files found so far are saved.", w, Theme.Bad));
            c.Controls.Add(new SalvageRow("picture", $"Pictures {r.Kinds[FileKind.Pictures]},  documents {r.Kinds[FileKind.Documents]},  video {r.Kinds[FileKind.Video]},  other {r.Kinds[FileKind.Other]}", w));
            c.Controls.Add(new SalvageRow("folder", r.Out, w));
            c.Controls.Add(OpenRow(r.Out));
        }
        var here = tools.PhotoRec.Length > 0;
        if (!here) c.Controls.Add(Dim("info", SalvageTools.NoPhotoRec));
        c.Controls.Add(ButtonRow(MakeButton("Try PhotoRec for the rest", "carve", StartPhotoRec, on: !Busy && here && Probed is { Error: "", Main: not null })));
        return c;
    }

    private string ProgressText()
    {
        if (step == Step.PhotoRec)
        {
            var p = photoRec!;
            var at = p.Progress() is { Main: true } g ? $", {Math.Floor(g.Pct)} %" + (g.Left is { } left ? ", " + SalvageJob.LeftText(left) : "") : "";
            return $"PhotoRec: searching partition {p.Part} ({p.Found} {(p.Found == 1 ? "file" : "files")} found{at})" + (p.Waiting ? ". It has stopped; waiting until its last files are written." : ".");
        }
        if (status is not { } s) return "Starting";
        return step == Step.Restoring ? $"{(int)s.Pct} %: {s.Message}" : s.Phase == "scan" && job?.Mode != "tree" ? $"{(int)s.Pct} %, {SalvageJob.LeftText(s.Left)}. {s.Message}" : s.Message ?? "";
    }

    // ---------------------------------------------------------------- the tree

    private void Show(FileKind? kind)
    {
        tree!.Filter = kind;
        findAt = -1;
        ShowTree();
        Draw();
    }

    private void ShowTree()
    {
        muted = true;
        view.BeginUpdate();
        view.Nodes.Clear();
        if (tree is not null) AddKids(view.Nodes, tree.Root);
        if (view.Nodes.Count <= 3) foreach (TreeNode n in view.Nodes) n.Expand();
        view.EndUpdate();
        muted = false;
    }

    private void AddKids(TreeNodeCollection to, SalvageNode of)
    {
        foreach (var k in tree!.ShownKids(of))
        {
            var t = new TreeNode(tree.Text(k)) { Tag = k, Checked = tree.Checked(k) };
            if (k.IsDir) t.Nodes.Add("...");
            to.Add(t);
        }
    }

    private void DrawNode(object? sender, DrawTreeNodeEventArgs e)
    {
        if (e.Node?.Tag is not SalvageNode n || tree is null) { e.DrawDefault = true; return; }
        var (g, r, w) = (e.Graphics, e.Bounds, view.ClientSize.Width);
        if (r.Width <= 0) return;
        Make.Fill(g, e.State.HasFlag(TreeNodeStates.Selected) ? Theme.SlateSel : Theme.SlateDark, r.X, r.Y, w - r.X, r.Height);
        var icon = n.Flags == "P" ? "disk" : n.IsLost ? "lost" : n.IsDir ? "folder" : n.Kind switch { FileKind.Pictures => "picture", FileKind.Documents => "file", FileKind.Video => "video", _ => "other" };
        g.DrawImage(SalvageIcons.Get(icon, n.NameOnly ? Theme.Bad : n.IsDir ? Theme.Amber : Theme.TextDim), r.X + 1, r.Y + 3);
        void Text(string text, int x, int width, Color colour, TextFormatFlags flags) => TextRenderer.DrawText(g, text, Theme.Ui, new Rectangle(x, r.Y, width, r.Height), colour, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        Text(e.Node.Text, r.X + 20, Math.Max(40, w - r.X - 250), n.NameOnly ? Theme.Bad : n.IsLost ? Theme.Gold : Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        Text(Words.Size(tree.Bytes(n)), w - 235, 85, Theme.TextDim, TextFormatFlags.Right);
        if (n.Time.Length > 0) Text(n.Time, w - 140, 136, Theme.TextDim, TextFormatFlags.Left);
    }

    private void TickAll(bool on)
    {
        tree!.Tick(tree.Root, on);
        TicksChanged();
    }

    private void TicksChanged()
    {
        void Look(TreeNodeCollection all)
        {
            foreach (TreeNode t in all)
            {
                if (t.Tag is not SalvageNode n) continue;
                if (t.Checked != tree!.Checked(n)) t.Checked = !t.Checked;
                Look(t.Nodes);
            }
        }
        muted = true;
        Look(view.Nodes);
        muted = false;
        if (tickLine is not null) tickLine.Said = tree!.TickedLine;
        ShowRestoreButton();
    }

    private void ShowRestoreButton()
    {
        if (restoreButton is not { } b || tree is null) return;
        var n = tree.Ticked;
        var to = target.Length > 60 ? target[..2] + @"\...\" + Path.GetFileName(target) : target;
        b.Text = target.Length == 0 ? "Restore the ticked files" : n == 0 ? "Nothing is ticked in 3" : $"Restore {n} file{(n == 1 ? "" : "s")} to {to}";
        b.Width = TextRenderer.MeasureText(b.Text, Theme.UiBold).Width + 56;
        b.Enabled = !Busy && target.Length > 0 && n > 0;
    }

    private void Find()
    {
        var q = findBox.Text.Trim();
        if (q.Length == 0 || tree is null) return;
        var all = tree.ShownFiles().ToList();
        SalvageNode? hit = null;
        for (var i = 1; i <= all.Count && hit is null; i++)
        {
            var j = (findAt + i) % all.Count;
            if (all[j].Name.Contains(q, StringComparison.OrdinalIgnoreCase)) (hit, findAt) = (all[j], j);
        }
        if (hit is null) { findNote.Text = $"No file with \"{q}\" in its name."; return; }
        var chain = new Stack<SalvageNode>();
        for (var a = hit; a.Parent is not null; a = a.Parent) chain.Push(a);
        var (nodes, last) = (view.Nodes, (TreeNode?)null);
        foreach (var step in chain)
        {
            if (nodes.Cast<TreeNode>().FirstOrDefault(t => t.Tag == step) is not { } t) break;
            last = t;
            if (step == hit) break;
            t.Expand();
            nodes = t.Nodes;
        }
        if (last is not null)
        {
            view.SelectedNode = last;
            last.EnsureVisible();
            view.Focus();
        }
        findNote.Text = $"Found: {hit.Name}  (Find again for the next one)";
    }

    // ---------------------------------------------------------------- the scan and the restore

    private bool StartJob(Step s, string mode, params IEnumerable<string> rest)
    {
        try { job = new(tools, mode, cur!, rest, work); }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException) { SayNow("The scan engine could not be started: " + e.Message, true); return false; }
        (step, status) = (s, null);
        Say("");
        var restore = mode == "restore";
        WriteNotes(restore ? "recovering files from this disk" : Words.Doing("search"), restore ? target : "", job.Pid);
        timer.Start();
        return true;
    }

    private void DropTree()
    {
        (tree, restored) = (null, null);
        view.Nodes.Clear();
    }

    private void StartScan(bool resume)
    {
        if (Busy || cur is not { } p || Gate.Length > 0) return;
        if (resume && p.Saved(ScanDir) is null)
        {
            SayNow($"The saved scan cannot be used for this disk ({(p.OwnerWhy(ScanDir) is { Length: > 0 } why ? why : "it is gone")}). Start the scan again.", true);
            return;
        }
        if (!resume)
        {
            var saved = p.Saved(ScanDir);
            if ((saved is not null || tree is not null)
                && !Ask.Confirm(this, saved is { Done: false } ? "Start again" : "Scan again", SavedScan.Loss(saved), ok: "Delete and scan", cancelDefault: true)) return;
        }
        treeBroken = false;
        try { Directory.CreateDirectory(ScanDir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayNow("The scan has nowhere to be saved: " + e.Message, true); return; }
        if (!resume) p.Forget(ScanDir);
        p.SaveOwner(ScanDir);
        DropTree();
        if (!StartJob(Step.Scanning, "scan", ["--state", p.StateFile(ScanDir), "--tree", p.TreeFile(ScanDir), .. resume ? new[] { "--resume" } : []])) return;
        if (Pc.IsPe && stick.Length == 0 && !storage.IsTest) Say("No IanitorPE stick found: the scan is saved on X:, which is gone at restart.", true);
        Draw();
    }

    private void OpenSaved()
    {
        if (cur is not { } p) return;
        if (p.OwnerWhy(ScanDir) is { Length: > 0 } why) { SayNow($"The saved scan is not shown: {why}. Scan this disk again.", true); return; }
        found = null;
        if (!LoadTree("The saved list could not be read: ")) treeBroken = true;
        Draw();
    }

    private bool LoadTree(string bad)
    {
        try { tree = SalvageTree.Load(cur!.TreeFile(ScanDir)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException or IndexOutOfRangeException) { Say(bad + e.Message, true); return false; }
        SetDefaultTarget();
        ShowTree();
        return true;
    }

    /// <summary>The list again, from the finished scan that is saved: the disk is not read again.</summary>
    private void StartRebuild()
    {
        if (Busy || cur is not { } p || Gate.Length > 0) return;
        if (p.Saved(ScanDir) is null) { SayNow("The saved scan cannot be used for this disk. Start the scan again.", true); return; }
        DropTree();
        if (StartJob(Step.Scanning, "tree", "--state", p.StateFile(ScanDir), "--tree", p.TreeFile(ScanDir))) Draw();
    }

    private string NewName(string before) => before + cur!.ShortName + "-" + DateTime.Now.ToString("ddMM-HHmm", inv);

    /// <summary>Why nothing may be saved there, by the disks as they are now.</summary>
    private string TargetRefusal(string path)
    {
        try { return SalvageTarget.Why(path, cur!, storage.Read(), storage.IsTest ? DriveType.Network : null); }
        // Disks that cannot be listed cannot be told apart.
        catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException) { return SalvageTarget.Untold; }
    }

    /// <summary>A new folder on the stick, when it has room for the ticked files.</summary>
    private void SetDefaultTarget()
    {
        (target, targetWhy) = ("", "");
        if (RecoveredRoot.Length == 0) { targetWhy = "No Ianitor stick found to restore to: press Change and pick another disk (not the formatted disk)."; return; }
        var t = Path.Combine(RecoveredRoot, NewName(""));
        try { if (new DriveInfo(t[..1]) is { IsReady: true } d) targetWhy = SalvageTarget.RoomWhy(d.AvailableFreeSpace, tree?.TickedBytes ?? 0); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        if (targetWhy.Length == 0 && TargetRefusal(t) is { Length: > 0 } why) targetWhy = why + PickAnother;
        if (targetWhy.Length == 0) target = t;
    }

    private void PickTarget()
    {
        if (Busy || cur is null) return;
        if (Ask.Folder(this, "Where should the recovered files go?", "Not the formatted disk: that would overwrite the files you want back. A folder \"Recovered-...\" is made inside the one you pick.", target.Length > 0 ? Path.GetDirectoryName(target)! : "") is not { } f) return;
        if (TargetRefusal(f) is { Length: > 0 } why) { SayNow(why, true); return; }
        (target, targetWhy) = (Path.Combine(f, NewName("Recovered-")), "");
        SayNow("");
    }

    private void StartRestore()
    {
        if (Busy || target.Length == 0 || tree is null || cur is not { } p || tree.Selection is not { Count: > 0 } chosen) return;
        if (TargetRefusal(target) is { Length: > 0 } why) { SayNow(why, true); return; }
        if (Directory.Exists(target)) target += DateTime.Now.ToString("-ss", inv);
        var select = Path.Combine(work, $"select-{DateTime.Now:HHmmss}.txt");
        try
        {
            Directory.CreateDirectory(work);
            File.WriteAllLines(select, chosen);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayNow("The restore could not be started: " + e.Message, true); return; }
        restored = null;
        if (StartJob(Step.Restoring, "restore", "--state", p.StateFile(ScanDir), "--select", select, "--out", target, "--report", Path.Combine(target, "recovery-report.txt"))) Draw();
    }

    private void StopJob()
    {
        job?.Stop();
        SayNow("Stopping...");
    }

    private void Tick()
    {
        if (step == Step.PhotoRec)
        {
            // Every second: counting its files costs.
            if (++ticks % 2 == 1) return;
            if (photoRec!.Update())
            {
                timer.Stop();
                (carved, photoRec, step) = (photoRec.Result(), null, Step.Idle);
                ClearNotes();
                Draw();
                return;
            }
        }
        else
        {
            if (job is not { } j) { timer.Stop(); return; }
            var end = j.Ended();
            status = j.Last ?? status;
            if (end is not null) { Ended(j, end); return; }
        }
        // Only what changed: a page built again under the mouse would lose its clicks.
        if (progress is null || status?.BadBlocks > badDrawn && step == Step.Scanning || step == Step.PhotoRec && bar is null && photoRec!.Progress() is not null) { Draw(); return; }
        progress.Said = ProgressText();
        if (bar is not null) bar.Percent = step == Step.PhotoRec ? photoRec!.Progress()?.Pct ?? 0 : status?.Pct ?? 0;
    }

    private void Ended(SalvageJob j, WorkerStatus s)
    {
        timer.Stop();
        (job, step) = (null, Step.Idle);
        ClearNotes();
        var done = s.State == "done";
        if (j.Mode == "restore")
        {
            if (s.Restore is { } r) { (restored, zeros) = (r, 0); Say(""); CountZeros(r); }
            if (s.State == "failed") Say("The restore failed: " + s.Message, true);
        }
        else if (done)
        {
            found = s.Scan;
            Say("");
            var ok = LoadTree("The list of files could not be read: ");
            if (j.Mode == "tree") treeBroken = !ok;
            else if (found?.Files == 0) Say("The scan found no NTFS files on this disk. Try PhotoRec (step 5).", true);
        }
        else if (s.State == "stopped") Say(s.Message ?? "");
        else if (j.Mode == "tree")
        {
            treeBroken = true;
            Say($"The file list could not be rebuilt: {s.Message} Scan this disk again.", true);
        }
        else Say("The scan failed: " + s.Message, true);
        Draw();
    }

    private async void CountZeros(RestoreResult r)
    {
        var n = await Task.Run(() => RestoreResult.Zeros(r.Out));
        if (n == 0 || IsDisposed || restored != r) return;
        zeros = n;
        Draw();
    }

    private void OpenFolder(string folder)
    {
        const string dossier = @"X:\Program Files\Dossier\dossier.exe";
        try
        {
            if (File.Exists(dossier)) { Process.Start(new ProcessStartInfo(dossier, [folder.TrimEnd('\\') + @"\."]) { UseShellExecute = false }); return; }
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!OffScreen && File.Exists(explorer)) { Process.Start(new ProcessStartInfo(explorer, [folder]) { UseShellExecute = false }); return; }
        }
        catch (Win32Exception) { }
        SayNow("No file manager here. The files are in " + folder);
    }

    // ---------------------------------------------------------------- PhotoRec

    private void StartPhotoRec()
    {
        if (Busy || cur is not { } p || tools.PhotoRec is not { Length: > 0 } exe || Probed is not { Error: "" } probe) return;
        if (probe.Main is not { } part) { SayNow("No partition with data found for PhotoRec.", true); return; }
        if (target.Length == 0) SetDefaultTarget();
        if (target.Length == 0) { SayNow("Choose where the files go first (step 4, Change).", true); return; }
        var to = restored is { Out.Length: > 0 } r ? r.Out : target;
        if (TargetRefusal(to) is { Length: > 0 } why) { SayNow(why, true); return; }
        var folder = Path.Combine(to, "PhotoRec");
        if (Directory.Exists(folder)) folder += DateTime.Now.ToString("-HHmmss", inv);
        try { photoRec = new(exe, p, part.Number, folder, work); }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException) { SayNow("PhotoRec could not be started: " + e.Message, true); return; }
        (carved, step, ticks) = (null, Step.PhotoRec, 0);
        Say("");
        // It is a child of this window, and its own process can end before its files are written.
        WriteNotes(Words.Doing("search"), to, Environment.ProcessId);
        timer.Start();
        Draw();
    }

    private void StopPhotoRec(bool now = false)
    {
        photoRec?.Stop(now);
        SayNow("PhotoRec is stopping; the files it had found stay.");
    }

    // ---------------------------------------------------------------- in use, and closing

    /// <summary>The formatted disk is read, and the disk the files go to is written.</summary>
    private void WriteNotes(string reading, string to, int pid)
    {
        ClearNotes();
        void Put(Disk d, string doing, bool writes)
        {
            try { InUse.Set("unformat", d, doing, writes, pid); notes.Add((d.Number, pid)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var p = cur!;
        if (!p.IsFile) Put(p.Disk, reading, false);
        if (to.Length == 0) return;
        var disks = patients.Where(x => !x.IsFile).Select(x => x.Disk).ToList();
        try { disks = [.. storage.Read()]; } catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException) { }
        if (SalvageTarget.DiskOf(to, disks) is { } d && (p.IsFile || d.Number != p.Disk.Number)) Put(d, "recovering files onto this disk", true);
    }

    private void ClearNotes()
    {
        foreach (var (disk, pid) in notes) InUse.Clear("unformat", disk, pid);
        notes = [];
    }

    private void Closing_(object? sender, FormClosingEventArgs e)
    {
        if (OffScreen || !Busy) return;
        var ask = step switch
        {
            Step.Scanning => "A scan is running. Stop it and close? What it has read is saved, and you can carry on next time.",
            Step.Restoring => "Restoring is running. Stop it and close? Files already restored stay.",
            _ => "PhotoRec is running. Stop it and close? Files already found stay.",
        };
        if (!Ask.Confirm(this, Name_, [ask], ok: "Stop and close", cancelDefault: true)) { e.Cancel = true; return; }
        timer.Stop();
        if (step == Step.PhotoRec) StopPhotoRec(photoRec is { Patched: false }); else StopJob();
    }

    // ---------------------------------------------------------------- pictures

    public async Task Prepare(Launch launch)
    {
        var state = launch.State is { Length: > 0 } s ? s : "list";
        if (state != "handoff")
        {
            SalvagePatient? pick = int.TryParse(launch.Select.Split(':')[0], out var n) ? Numbered(n) : null;
            if (state switch { "smartwarn" => "smart", "ssd" => "ssd", "nonntfs" => "exfat", _ => "" } is { Length: > 0 } serial) pick = patients.First(p => p.Disk.Serial == serial);
            cur = pick ?? cur ?? patients.FirstOrDefault(p => p.Why.Length == 0);
            folded = state != "list";
            Reset();
            if (launch.Value("--tree") is { Length: > 0 } file && state is "found" or "filtered" or "restoring" or "restored" or "photorec")
            {
                tree = SalvageTree.Load(launch.Value("--tree"));
                found = new((int)tree.Count(null), 1, 2.1);
                SetDefaultTarget();
                ShowTree();
            }
            switch (state)
            {
                case "resume": sample = new(false, 42.3, "2026-12-03 10:12:44", false); break;
                case "rebuild": sample = new(true, 100, "2026-12-03 10:12:44", false); break;
                case "scanning": (step, status) = (Step.Scanning, new("running", "scan", 42, 2110, "215 040 of 512 000 MB read")); break;
                case "filtered":
                    tree!.Filter = FileKind.Pictures;
                    ShowTree();
                    foreach (TreeNode t in view.Nodes) t.Expand();
                    break;
                case "restoring": (step, status) = (Step.Restoring, new("running", "restore", 63, Message: @"351 of 559 files: Photos\Holiday 2025\IMG_1004.jpg")); break;
                case "restored": restored = new(559, 93068918, false, target, Path.Combine(target, "recovery-report.txt"), [(@"Lost folder 7\compressed-notes.txt", "NTFS-compressed (Ianitor cannot unpack these files yet)")], 0); break;
                case "photorec": (step, photoRec) = (Step.PhotoRec, SalvagePhotoRec.Sample(2, 37)); break;
                case "photorecdone": carved = new(@"E:\ianitorpe\recovered\Disk1-0312-1412\PhotoRec", 55, 9.4 * (1 << 20), new Dictionary<FileKind, int> { [FileKind.Pictures] = 31, [FileKind.Documents] = 23, [FileKind.Video] = 0, [FileKind.Other] = 1 }); break;
            }
        }
        Draw();
        await Task.Delay(100);
        var card = state switch { "found" or "filtered" => 1, "restoring" or "restored" => 2, "photorec" or "photorecdone" => 3, _ => -1 };
        if (card >= 0 && list.Controls.OfType<SalvageCard>().ElementAtOrDefault(card) is { } c) page.Root.AutoScrollPosition = new(0, Math.Max(0, list.Top + c.Top - 10));
        await Task.Delay(100);
    }
}
