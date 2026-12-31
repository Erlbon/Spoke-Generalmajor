using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Salvage: gets the files back from a disk that was formatted by mistake. One page, steps from top to bottom.</summary>
internal sealed class SalvageWindow : ToolWindow, IPictures
{
    private enum Step { Idle, Scanning, Restoring, PhotoRec }

    private const string Name_ = "Salvage (recover formatted disk)", PickAnother = " Press Change and pick another disk (not the formatted disk).";
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly SalvageTools tools;
    private readonly string work, stick;
    private readonly ScrollPage page;
    private readonly StackPanel list = new();
    private readonly TreeView view = new() { Height = 330, Margin = new(0, 6, 0, 6) };
    private readonly TextBox findBox = Make.Input("", 170).At(8, 4, 10, 4);
    private readonly TextBlock findNote = Make.Label("", dim: true);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private readonly List<SalvagePatient> files = [];
    private readonly Dictionary<string, SalvageProbe> probes = [];
    private IReadOnlyList<SalvagePatient> patients = [];
    private SalvagePatient? cur;
    private HandOff hand = new(-1, "none");
    private bool looked, folded, probing, gone;
    private int ticks;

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
    private LookButton? restoreButton;
    private Row? tickLine, progress;
    private Bar? bar;
    private int badDrawn;

    public SalvageWindow(Launch launch) : base(Name_, 820, 760, "unformat")
    {
        (this.launch, storage) = (launch, launch.Storage);
        string Test(string name) => storage.IsTest ? launch.Value(name) : "";
        tools = new(Test("--python"), Test("--worker"), Test("--photorec"));
        work = Test("--workdir") is { Length: > 0 } w ? w : Path.Combine(Path.GetTempPath(), "generalmajor-salvage");
        stick = storage.IsTest ? "" : Stick.Letters().FirstOrDefault() ?? "";

        page = new(this);
        page.Add(Make.Header(Name_));
        page.Add(Make.Label("Get the files back from a disk that was formatted by mistake. The disk is only read, never written.", dim: true).At(2, 4, 0, 6));
        page.Add(Make.Flow(Make.Button("Look again", "refresh", () => { if (step == Step.Idle) { Look(); Draw(); } }), Make.Button("Scan an image file...", "image", PickImage)).At(0, 0, 0, 8));
        page.Add(list);
        page.AddFoot("Engine: RecuperaBit by Andrea Lazzarotto (GPL-3; its source is beside it in tools\\recuperabit). PhotoRec by Christophe Grenier (GPL). The window and worker are Ianitor's own.");

        ScrollViewer.SetHorizontalScrollBarVisibility(view, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(view, ScrollBarVisibility.Disabled);
        view.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is SalvageItem { Items: [string] } t) AddKids(t.Items, t.Node); }));
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space || view.SelectedItem is not SalvageItem t) return;
            e.Handled = true;
            Ticked(t.Node, !tree!.Checked(t.Node));
        };
        findBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Return) return;
            e.Handled = true;
            Find();
        };
        findBox.TextChanged += (_, _) => findAt = -1;
        timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            gone = true;
            timer.Stop();
            // The worker may still be saving: its note goes with it.
            if (job is not { Running: true }) ClearNotes();
        };
        Look();
        Draw();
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
        Mouse.OverrideCursor = OffScreen ? null : Cursors.Wait;
        try { patients = [.. SalvagePatient.Read(storage, Pc.IsPe), .. files]; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or System.Management.ManagementException) { (patients, bad) = ([.. files], "Could not list the disks: " + e.Message); }
        finally { Mouse.OverrideCursor = null; }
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
        view.Items.Clear();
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
        if (gone) return;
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
        if (Ask.Open(this, "An image (a sector-by-sector copy) of the formatted disk", "Disk images (*.img;*.dd;*.raw;*.bin;*.vhd;*.001)|*.img;*.dd;*.raw;*.bin;*.vhd;*.001|All files (*.*)|*.*") is not { } file) return;
        if (file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { SayNow("A .vhdx is not a plain image. Convert it to an .img file in Effigi first, and scan that file here.", true); return; }
        var p = SalvagePatient.OfFile(file, 100 + files.Count);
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

    /// <summary>The whole page, as it is now.</summary>
    private void Draw()
    {
        foreach (var kept in new FrameworkElement[] { view, findBox, findNote }) (kept.Parent as Panel)?.Children.Remove(kept);
        list.Children.Clear();
        (restoreButton, tickLine, progress, bar) = (null, null, null, null);
        if (note.Length > 0) list.Children.Add(new Row(noteBad ? "warn" : "info", note, noteBad ? Theme.Bad : Theme.Text) { Margin = new(0, 0, 0, 8) });
        AddDisks();
        if (cur is { Why: "" } p) foreach (var c in new[] { ScanCard(p), FoundCard(), RestoreCard(), PhotoRecCard() }) list.Children.Add(c);
        else if (cur is null && note.Length == 0 && hand.Line.Length == 0) list.Children.Add(new Row("info", "Choose the disk that was formatted.", Theme.TextDim));
    }

    private void AddDisks()
    {
        list.Children.Add(new Row("drive", "1  The formatted disk", Theme.WhiteWarm, Theme.Amber, bold: true) { Margin = new(0, 0, 0, 6) });
        // Folded on a disk that is not the one the sender meant: greyed, with that reason.
        var items = patients.Select(p => (p.Disk, folded && hand.State == "changed" && p.Disk.Number == hand.Asked ? hand.Why : p.Why)).ToList();
        var fold = !folded ? -1 : cur?.Disk.Number ?? (hand.Fold ? hand.Asked : -1);
        var says = hand.Line.Length > 0 && (cur is null ? fold >= 0 || hand.Bad : cur.Disk.Number == hand.Asked && fold >= 0);
        DiskList.Add(list, items, (d, why) => PatientCard(Numbered(d.Number)!, why),
            items.Count > 0 ? "No disk can be the formatted disk here." : "No disk found. Connect the disk that was formatted, wait a few seconds, then press \"Look again\". Or scan an image file of it.",
            fold, () => { folded = false; Draw(); }, says ? hand.Line : "", hand.Bad);
    }

    private DiskCard PatientCard(SalvagePatient p, string why)
    {
        var chosen = cur?.Disk.Number == p.Disk.Number;
        var (lines, warn, danger, buttons) = (new List<string>(), new List<string>(), new List<string>(), new List<LookButton>());
        if (p.IsFile) lines.Add("In " + Path.GetDirectoryName(p.Source));
        if (why.Length == 0)
        {
            // It is only read: another tool on it is a warning.
            if (!p.IsFile && InUse.Notes(p.Disk).Any(n => n.Pid != job?.Pid)) { var (text, wipe) = InUse.Reading(p.Disk, "recover"); (wipe ? danger : warn).Add(text); }
            if (chosen) ChosenLines(p, lines, warn, danger, buttons);
        }
        return new(p.Disk, new()
        {
            Title = p.IsFile ? $"{Path.GetFileName(p.Source)}   {Words.Size(p.Disk.Size)}" : "", Badge = p.IsFile ? "IMG" : "", KindLine = p.IsFile ? "Image file" : "", IdLine = !p.IsFile, Lines = lines, Warn = warn, Danger = danger, Why = why,
            Chosen = chosen, Buttons = buttons, Click = Busy ? null : () => Choose(p.Disk.Number), StripPaint = p.IsFile ? ImageStrip : null,
        });
    }

    private static void ImageStrip(DrawingContext g, Drawn on)
    {
        g.DrawRectangle(Theme.SlateDark, null, new(on.RenderSize));
        g.Write("No partitions that can be read", Theme.Credit, new(6, 0, Math.Max(0, on.ActualWidth - 12), on.ActualHeight), Theme.TextDim, on);
    }

    private void ChosenLines(SalvagePatient p, List<string> lines, List<string> warn, List<string> danger, List<LookButton> buttons)
    {
        var (level, health) = p.HealthSaid;
        if (level == "warn")
        {
            warn.AddRange(health);
            if (anyHealth) lines.Add("Scanning it anyway, as you chose.");
            else
            {
                warn.Add("This disk may be failing. A scan reads the whole disk, and a failing disk can stop working at any read. Copy it to another disk first, then scan the copy.");
                buttons.Add(Make.Button("Copy it first", "copyfile", OpenEffigi, on: !Busy));
                buttons.Add(Make.Button("Scan it anyway", "play", () => { anyHealth = true; Draw(); }, Theme.Warn, !Busy));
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
        buttons.Add(Make.Button("Try PhotoRec", "carve", StartPhotoRec, on: !Busy && tools.PhotoRec.Length > 0));
        buttons.Add(Make.Button("Scan it anyway (it was NTFS before)", "play", () => { anyFileSystem = true; Draw(); }, on: !Busy));
    }

    private static Row Dim(string icon, string text) => new(icon, text, Theme.TextDim);

    private Card ScanCard(SalvagePatient p)
    {
        var gate = Gate;
        var c = new Card("find", "2  Scan: look for the old files (reads only)", gate.Length > 0 && tree is null);
        LookButton Scan(string text, string icon) => Make.Button(text, icon, () => StartScan(false), on: gate.Length == 0 && !Busy);
        if (step == Step.Scanning)
        {
            var rebuild = job?.Mode == "tree";
            if (!rebuild) c.Add(bar = new Bar((status?.Pct ?? 0) / 100));
            c.Add(progress = new Row("clock", ProgressText()));
            badDrawn = status?.BadBlocks ?? 0;
            if (badDrawn > 0) c.Add(new Row("warn", $"{badDrawn} blocks could not be read (they count as empty). The disk is failing: stop and copy it first if you can.", Theme.Warn));
            c.Add(rebuild ? Dim("info", "Rebuilding the file list from the saved scan. The disk is not read again.")
                : Dim("save", $"Saved on {(stick.Length > 0 || storage.IsTest || Pc.IsPe ? "the stick" : "this PC")} as it goes: if the PC stops, pick this disk again and the scan goes on from there."));
            c.Buttons(Make.Button("Stop (keeps what was read)", "stop", StopJob, Theme.Bad));
        }
        else if (tree is not null)
        {
            c.Add(new Row("ok", found is { } r ? $"Found {r.Files} files in {r.Partitions} NTFS partition(s){(r.Seconds is > 0 and { } s ? ", in " + SalvageJob.Duration(s) : "")}." : "Scan finished.", Theme.Good));
            c.Buttons(Make.Button("Scan again", "refresh", () => StartScan(false), on: !Busy));
        }
        else if ((sample ?? (Busy ? null : p.Saved(ScanDir))) is { } saved)
        {
            if (!saved.Done)
            {
                c.Add(new Row("save", $"A scan of this disk was stopped at {saved.Pct.ToString("0.#", inv)} % (saved {saved.When}).", bold: true));
                c.Buttons(Make.Button("Go on from there", "play", () => StartScan(true), on: gate.Length == 0), Scan("Start again", "refresh"));
                c.Add(Dim("info", "Start again deletes this saved scan and reads the disk from the beginning."));
            }
            else
            {
                c.Add(new Row("save", $"A finished scan of this disk is saved ({saved.When}).", bold: true));
                var usable = saved.HasTree && !treeBroken;
                if (!usable) c.Add(Dim("info", "Takes about a minute; the disk is not read again."));
                c.Buttons(usable ? Make.Button("Show what it found", "folder", OpenSaved) : Make.Button("Rebuild the file list from the saved scan", "refresh", StartRebuild, on: gate.Length == 0), Scan("Scan again", "refresh"));
                c.Add(Dim("info", "Scan again deletes this saved scan and reads the whole disk again."));
            }
        }
        else
        {
            c.Add(new Row("info", $"Reads all {Words.Size(p.Disk.Size)} once and rebuilds the folders from what the format left. Nothing is written to the formatted disk. The time left shows once it runs."));
            if (gate.Length > 0) c.Add(Dim("info", gate));
            c.Buttons(Scan("Scan the disk", "find"));
        }
        return c;
    }

    private Card FoundCard()
    {
        var c = new Card("folder", "3  What was found", tree is null);
        if (tree is not { } t)
        {
            c.Add(Dim("info", "The files and folders show here after the scan, all ticked."));
            return c;
        }
        c.Buttons([.. new (FileKind?, string, string)[] { (null, "All", "all"), (FileKind.Pictures, "Pictures", "picture"), (FileKind.Documents, "Documents", "file"), (FileKind.Video, "Video", "video"), (FileKind.Other, "Other", "other") }.Select(f =>
        {
            var b = Make.Button($"{f.Item2}  {t.Count(f.Item1)}", f.Item3, () => Show(f.Item1));
            if (t.Filter == f.Item1) b.Hot = true;
            return b;
        })]);
        c.Add(view);
        if (t.LostFolders > 0) c.Add(Dim("lost", "A \"Lost folder\" held files whose folder name the format wiped. They stay together and are restored under that name; rename it afterwards."));
        c.Add(tickLine = new Row("check", t.TickedLine, bold: true));
        c.Buttons(Make.Button("Tick all", "check", () => TickAll(true), on: !Busy), Make.Button("Untick all", "untick", () => TickAll(false), on: !Busy), findBox, Make.Button("Find a name", "find", Find));
        c.Add(findNote);
        return c;
    }

    private Card RestoreCard()
    {
        var c = new Card("save", "4  Restore to", tree is null);
        Row Red(string text, bool bold = false) => new("bad", text, Theme.Bad, bold: bold);
        if (step == Step.Restoring)
        {
            c.Add(bar = new Bar((status?.Pct ?? 0) / 100));
            c.Add(progress = new Row("clock", ProgressText()));
            c.Buttons(Make.Button("Stop", "stop", StopJob, Theme.Bad));
            return c;
        }
        if (target.Length > 0)
        {
            var free = "";
            try { if (new DriveInfo(target[..1]) is { IsReady: true } d) free = $" ({Words.Size(d.AvailableFreeSpace)} free)"; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            c.Add(new Row("folder", target + free, bold: true));
        }
        else c.Add(new Row("warn", targetWhy.Length > 0 ? targetWhy : "Choose where the files go: press Change.", Theme.Warn));
        c.Add(Dim("info", "Never save onto the formatted disk itself: that would overwrite the files you want back."));
        c.Buttons(Make.Button("Change...", "folder", PickTarget, on: !Busy));
        if (tree is not null)
        {
            c.Buttons(restoreButton = Make.Button("Restore", "save", StartRestore));
            restoreButton.Hot = true;
            ShowRestoreButton();
        }
        if (restored is not { } r) return c;
        var ok = r.Restored > 0;
        c.Add(new Row(ok ? "ok" : "bad", $"{r.Restored} {(r.Restored == 1 ? "file" : "files")} restored, {Words.Size(r.Bytes)}{(r.Stopped ? ". Stopped before the end." : ".")}", ok ? Theme.Good : Theme.Bad, bold: true));
        if (r.Failed.Count > 0)
        {
            c.Add(Red($"{r.Failed.Count} {(r.Failed.Count == 1 ? "file could not be restored (no empty file was left in its place):" : "files could not be restored (no empty file was left in their place):")}", bold: true));
            foreach (var (path, why) in r.Failed.Take(8)) c.Add(Red($"{path}: {why}"));
            if (r.Failed.Count > 8) c.Add(Red($"and {r.Failed.Count - 8} more: see the report."));
        }
        if (r.Damaged > 0) c.Add(new Row("warn", $"{r.Damaged} restored but may be damaged (parts could not be read): see the report.", Theme.Warn));
        if (zeros > 0) c.Add(new Row("warn", $"{zeros} of the restored files {(zeros == 1 ? "holds" : "hold")} only zeros: the disk itself no longer has what was in {(zeros == 1 ? "it" : "them")}. An SSD clears old data soon after a format.", Theme.Warn));
        if (r.Report.Length > 0) c.Add(new Row("save", "Report beside the files: " + r.Report));
        c.Add(OpenRow(r.Out));
        return c;
    }

    private WrapPanel OpenRow(string folder) => Make.Flow(Make.Button(Pc.IsPe || storage.IsTest ? "Open in Dossier" : "Open the folder", "folder", () => OpenFolder(folder)));

    private Card PhotoRecCard()
    {
        var c = new Card("carve", "5  Second try: PhotoRec");
        if (step == Step.PhotoRec)
        {
            c.Add(progress = new Row("clock", ProgressText()));
            if (photoRec!.Progress() is { } at) c.Add(bar = new Bar((at.Pct) / 100));
            c.Buttons(Make.Button("Stop PhotoRec", "stop", () => StopPhotoRec(), Theme.Bad));
            return c;
        }
        c.Add(new Row("info", "Second try for missing files. PhotoRec recognises file types by their content and saves them without names or folders."));
        if (carved is { Error.Length: > 0 } failed) c.Add(new Row("bad", failed.Error, Theme.Bad));
        if (carved is { } r && (r.Error.Length == 0 || r.Total > 0))
        {
            c.Add(new Row(r.Total > 0 ? "ok" : "bad", $"PhotoRec found {r.Total} files, {Words.Size(r.Bytes)}{(r is { Stopped: true, Full: false } ? " (stopped before the end)" : "")}.", r.Total > 0 ? Theme.Good : Theme.Bad, bold: true));
            if (r.Full) c.Add(new Row("warn", "The place the files go is full, so PhotoRec stopped before the end. The files found so far are saved.", Theme.Bad));
            c.Add(new Row("picture", $"Pictures {r.Kinds[FileKind.Pictures]},  documents {r.Kinds[FileKind.Documents]},  video {r.Kinds[FileKind.Video]},  other {r.Kinds[FileKind.Other]}"));
            c.Add(new Row("folder", r.Out));
            c.Add(OpenRow(r.Out));
        }
        var here = tools.PhotoRec.Length > 0;
        if (!here) c.Add(Dim("info", SalvageTools.NoPhotoRec));
        c.Buttons(Make.Button("Try PhotoRec for the rest", "carve", StartPhotoRec, on: !Busy && here && Probed is { Error: "", Main: not null }));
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
        view.Items.Clear();
        if (tree is null) return;
        AddKids(view.Items, tree.Root);
        if (view.Items.Count <= 3) foreach (SalvageItem n in view.Items) n.IsExpanded = true;
    }

    private void AddKids(ItemCollection to, SalvageNode of)
    {
        to.Clear();
        foreach (var k in tree!.ShownKids(of)) to.Add(new SalvageItem(tree, k, Ticked));
    }

    private void Ticked(SalvageNode n, bool on)
    {
        tree!.Tick(n, on);
        TicksChanged();
    }

    private void TickAll(bool on) => Ticked(tree!.Root, on);

    private void TicksChanged()
    {
        static void Again(ItemCollection all)
        {
            foreach (var t in all.OfType<SalvageItem>())
            {
                t.Tick();
                Again(t.Items);
            }
        }
        Again(view.Items);
        if (tickLine is not null) tickLine.Said = tree!.TickedLine;
        ShowRestoreButton();
    }

    private void ShowRestoreButton()
    {
        if (restoreButton is not { } b || tree is null) return;
        var n = tree.Ticked;
        var to = target.Length > 60 ? target[..2] + @"\...\" + Path.GetFileName(target) : target;
        b.Text = target.Length == 0 ? "Restore the ticked files" : n == 0 ? "Nothing is ticked in 3" : $"Restore {n} file{(n == 1 ? "" : "s")} to {to}";
        b.IsEnabled = !Busy && target.Length > 0 && n > 0;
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
        var (nodes, last) = (view.Items, (SalvageItem?)null);
        foreach (var step in chain)
        {
            if (nodes.OfType<SalvageItem>().FirstOrDefault(t => t.Node == step) is not { } t) break;
            last = t;
            if (step == hit) break;
            t.IsExpanded = true;
            nodes = t.Items;
        }
        if (last is not null)
        {
            last.IsSelected = true;
            view.UpdateLayout();
            last.BringIntoView();
            last.Focus();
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
        view.Items.Clear();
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
        if (bar is not null) bar.Show((step == Step.PhotoRec ? photoRec!.Progress()?.Pct ?? 0 : status?.Pct ?? 0) / 100);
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
        if (n == 0 || gone || restored != r) return;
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

    protected override bool MayClose(bool windowsEnds)
    {
        if (OffScreen || !Busy) return true;
        var ask = step switch
        {
            Step.Scanning => "A scan is running. Stop it and close? What it has read is saved, and you can carry on next time.",
            Step.Restoring => "Restoring is running. Stop it and close? Files already restored stay.",
            _ => "PhotoRec is running. Stop it and close? Files already found stay.",
        };
        if (!Ask.Confirm(this, Name_, [ask], ok: "Stop and close", cancelDefault: true)) return false;
        timer.Stop();
        if (step == Step.PhotoRec) StopPhotoRec(photoRec is { Patched: false }); else StopJob();
        return true;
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
                    foreach (SalvageItem t in view.Items) t.IsExpanded = true;
                    break;
                case "restoring": (step, status) = (Step.Restoring, new("running", "restore", 63, Message: @"351 of 559 files: Photos\Holiday 2025\IMG_1004.jpg")); break;
                case "restored": restored = new(559, 93068918, false, target, Path.Combine(target, "recovery-report.txt"), [(@"Lost folder 7\compressed-notes.txt", "NTFS-compressed (Ianitor cannot unpack these files yet)")], 0); break;
                case "photorec": (step, photoRec) = (Step.PhotoRec, SalvagePhotoRec.Sample(2, 37)); break;
                case "photorecdone": carved = new(@"E:\ianitorpe\recovered\Disk1-0312-1412\PhotoRec", 55, 9.4 * (1 << 20), new Dictionary<FileKind, int> { [FileKind.Pictures] = 31, [FileKind.Documents] = 23, [FileKind.Video] = 0, [FileKind.Other] = 1 }); break;
            }
        }
        Draw();
        Settle();
        var card = state switch { "found" or "filtered" => 1, "restoring" or "restored" => 2, "photorec" or "photorecdone" => 3, _ => -1 };
        if (card >= 0 && list.Children.OfType<Card>().ElementAtOrDefault(card) is { } c) page.Root.ScrollToVerticalOffset(c.TranslatePoint(new(), page.Items).Y);
        await Task.Delay(100);
    }
}
