using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>The Disks page: every disk with its map, what can be done with the chosen one, and the other disk tools.</summary>
internal sealed class DisksPage : DockPanel
{
    private sealed record Change(DateTime When, string Why, IReadOnlyList<string> Lines);

    private sealed record WhyNote(string Name, string Why, string Line);

    private readonly ToolWindow owner;
    private readonly IStorage storage;
    private readonly Changes changes;
    private readonly bool admin, isPe;
    private readonly string from;

    private readonly StackPanel list = new() { Margin = new(20, 6, 20, 4) }, actions = new() { Margin = new(0, 2, 0, 4) }, bottom = new() { Margin = new(22, 8, 22, 10) };
    private readonly DockPanel top;
    private readonly Border info = new(), changeBox = new() { Background = Theme.SlateRise, BorderBrush = Theme.Warn, BorderThickness = new(4, 0, 0, 0), Padding = new(12, 6, 12, 8) };
    private readonly EdgeBox run = new(Theme.Amber);
    private readonly Bar runBar = new() { MaxWidth = double.PositiveInfinity, Height = 10, Margin = new(0, 6, 0, 6) };
    private readonly TextBlock detail = Make.Label("Nothing selected.", dim: true).At(0, 0, 0, 4), uuid = Make.Label("", dim: true).At(26, 0, 0, 4), status = Make.Label("", dim: true).At(0, 0, 0, 6), runText = Make.Label(""), runNote = Make.Label("", dim: true);
    private readonly LookButton runStop = new("Stop", "stop"), runRaw = new("Show chkdsk's own output", "log"), runLog = new("Open the log", "log");
    private readonly TextBox raw = new() { AcceptsReturn = true, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 180, Margin = new(0, 0, 0, 8) };
    private readonly DispatcherTimer chkTimer = new() { Interval = TimeSpan.FromMilliseconds(500) }, watchTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private IReadOnlyList<Disk> disks = [];
    private Stick stick;
    private readonly Dictionary<int, DiskCard> cards = [];
    private readonly List<WhyNote> whyNotes = [];
    private readonly List<LookButton> buttons = [];
    private readonly List<(Process Process, string Tool)> watch = [];
    private WrapPanel group = new();
    private int? selDisk, selPart;
    private int foldTo = -1;
    private bool looking, gone;
    private HandOff hand = new(-1, "none");
    private Change? change;
    private DateTime lastRead = DateTime.Now;
    private string signature = "", pending = "", backupDir = "", lastLog = "";
    private int tick, reads;
    private Chkdsk? chk;
    private (int Disk, int Count, TextBlock? Line) egg = (-1, 0, null);

    /// <summary>A change is running: the window must not close.</summary>
    public bool Busy { get; private set; }

    public bool Checking => chk is not null;

    public (int? Disk, int? Part) Selected => (selDisk, selPart);

    public IEnumerable<LookButton> ActionButtons => buttons;

    public DisksPage(ToolWindow owner, IStorage storage, int disk = -1, string key = "", string from = "")
    {
        (this.owner, this.storage, this.from) = (owner, storage, from);
        admin = storage.IsTest || Pc.IsAdmin;
        isPe = storage.IsTest || Pc.IsPe;
        changes = new(storage, BackUpTable);
        Take(Look());
        if (disk >= 0)
        {
            hand = HandOff.Resolve(disks, disk, key, from, "use", d => d.NoMedia ? Words.Why("nomedia") : "");
            selDisk = hand.Chosen?.Number;
            if (hand.Fold) foldTo = disk;
        }
        stick ??= Stick.Find(storage, disks);

        run.Items.Margin = new(12, 6, 10, 6);
        foreach (var e in new UIElement[] { runText, runBar, runNote }) run.Add(e);
        run.Buttons(runStop, runRaw, runLog);
        Theme.Mono.On(raw);
        foreach (var e in new UIElement[] { uuid, run, raw, status, changeBox }) e.Show(false);
        foreach (var e in new UIElement[]
        {
            detail, info, uuid, actions, run, raw, status, Make.Credit("Disk Generalmajor uses the standard Windows disk functions. Actions that could lose data ask you to type the disk or drive to confirm."),
        }) bottom.Children.Add(e);

        var refresh = new LookButton("Refresh", "recover");
        refresh.Click += async (_, _) => { Say("Reading the disks..."); await Reload("Refreshed.", rescan: true); };
        var right = new StackPanel
        {
            Children = { new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { refresh, new LookButton("Save report...", "save", Save) { Margin = new(0, 4, 0, 4) } } } },
        };
        if (!admin) right.Children.Add(new LookButton("Restart as administrator", "shield", RestartAsAdmin) { Edge = Theme.Amber, Margin = new(0, 0, 0, 4) });
        top = Make.Beside(new StackPanel
        {
            Children =
            {
                Make.Header("Disk Generalmajor").At(0, 2, 0, 4),
                Make.Label("Click a partition, or a disk's card (or its free space) for whole-disk actions and the other disk tools. Click it again to deselect.", dim: true).At(2, 0, 20, 0),
            },
        }, right).At(20, 10, 20, 8);

        foreach (var (e, side) in new (UIElement, Dock)[] { (bottom, Dock.Bottom), (top, Dock.Top), (changeBox, Dock.Top) })
        {
            SetDock(e, side);
            Children.Add(e);
        }
        Children.Add(Make.Scroll(list));

        chkTimer.Tick += (_, _) => ChkdskTick();
        watchTimer.Tick += async (_, _) => await Watch();
        runStop.Click += (_, _) => chk?.Stop();
        runRaw.Click += (_, _) => SwitchRaw();
        runLog.Click += (_, _) => OpenLog();
        owner.Closed += (_, _) => StopTimers();
        if (owner.IsVisible) watchTimer.Start(); else owner.ContentRendered += (_, _) => { if (!gone) watchTimer.Start(); };

        BuildList();
        SelectionChanged();
        if (storage.IsTest) Say("Test disks from a file: nothing on any disk is read or changed.");
        else if (!admin) Say("You can look at the disks, but not change them: this window has no administrator rights.");
    }

    /// <summary>The page is done with.</summary>
    public void StopTimers()
    {
        gone = true;
        chkTimer.Stop();
        watchTimer.Stop();
    }

    private Disk? Chosen => disks.FirstOrDefault(d => d.Number == selDisk);

    private Partition? ChosenPart => Chosen?.Partitions.FirstOrDefault(p => p.Number == selPart);

    private bool WholeChosen(int number) => selDisk == number && selPart is null;

    public void Say(string text, bool? good = null)
    {
        (status.Text, status.Foreground) = (text, good switch { true => Theme.Good, false => Theme.Bad, _ => Theme.TextDim });
        status.Show(text.Length > 0);
    }

    public void Choose(int? disk, int? part)
    {
        (selDisk, selPart) = (disk, part);
        SelectionChanged();
    }

    private void RestartAsAdmin()
    {
        var args = new List<string> { "--tool", "disk-general" };
        if (Chosen is { } d) args.AddRange(["--disk", d.Number.ToString(CultureInfo.InvariantCulture), "--key", d.KeyArg]);
        var p = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        args.ForEach(p.ArgumentList.Add);
        try { Process.Start(p); } catch (System.ComponentModel.Win32Exception) { Say("Not restarted: administrator rights were not given."); return; }
        owner.Close();
    }

    // ---------------------------------------------------------------- reading

    private sealed record Seen(DateTime At, IReadOnlyList<Disk> Disks, Stick Stick, string Signature);

    private Seen Look()
    {
        var at = DateTime.Now;
        var all = storage.Read();
        if (!storage.IsTest) all = all.Select(d => d with { WindowsLine = Pc.WindowsLine(d) }).ToList();
        return new(at, all, Stick.Find(storage, all), storage.Signature());
    }

    private void Take(Seen s) => (lastRead, disks, stick, signature) = (s.At, s.Disks, s.Stick, s.Signature);

    /// <summary>Reads the disks again. The chosen disk stays chosen, also under a new number.</summary>
    private async Task Reload(string why = "", bool announce = false, bool rescan = false)
    {
        announce |= why.Length > 0;
        // Off the window's thread: a slow or failing disk can take long to answer.
        var mine = ++reads;
        looking = true;
        Seen seen;
        try
        {
            seen = await Task.Run(() =>
            {
                if (rescan) storage.Rescan();
                return Look();
            });
        }
        finally { if (mine == reads) looking = false; }
        // A later look has the last word.
        if (gone || mine != reads) return;
        var before = disks;
        Take(seen);
        if (announce && hand.State != "none") hand = new(-1, "none");
        if (selDisk is { } n)
        {
            var now = Difference.Follow(before, disks, n);
            if (now < 0) (selDisk, selPart) = (null, null);
            else
            {
                selDisk = now;
                if (ChosenPart is null) selPart = null;
            }
        }
        if (foldTo >= 0) foldTo = Difference.Follow(before, disks, foldTo);
        IReadOnlyList<string> lines = [];
        if (announce)
        {
            lines = Difference.Lines(before, disks);
            if (lines.Count > 0 || why.Length > 0) change = new(lastRead, why, lines);
        }
        BuildList();
        ShowChange();
        SelectionChanged();
        if (announce && Difference.Summary(lines, why) is { Length: > 0 } t) Say(t);
    }

    /// <summary>What changed at the last look, one line for each disk.</summary>
    private void ShowChange()
    {
        changeBox.Show(change is not null);
        if (change is not { } c) return;
        var said = new StackPanel();
        said.Children.Add(Make.Label("Disks read again at " + c.When.ToString("HH:mm", CultureInfo.InvariantCulture) + (c.Why.Length > 0 ? $" ({c.Why.TrimEnd('.')})" : "") + (c.Lines.Count > 0 ? ":" : ": nothing changed."), font: Theme.UiBold).At(0, 4, 12, 0));
        foreach (var (line, dim) in c.Lines.Take(8).Select(l => (l, false)).Concat(c.Lines.Count > 8 ? [($"and {c.Lines.Count - 8} more (Save report... lists every disk)", true)] : []))
            said.Children.Add(Make.Label(line, dim).At(12, 1, 12, 0));
        changeBox.Child = Make.Beside(said, new LookButton("Hide", "close", () => { change = null; ShowChange(); }, Theme.TextDim) { Margin = new(0) });
    }

    /// <summary>The tools opened from here, and the disks coming and going.</summary>
    private async Task Watch()
    {
        foreach (var w in watch.Where(w => w.Process.HasExited).ToList())
        {
            pending = Words.Tool(w.Tool) + " has closed.";
            watch.Remove(w);
        }
        // Later, while a question is open or a change runs.
        if (!owner.IsFree || Busy || looking) return;
        if (InUse.ChangedSince(lastRead) is { } c) pending = $"{pending} {Words.Tool(c.Tool)} changed {(c.Number >= 0 ? "disk " + c.Number : "a disk")}.".Trim();
        var changed = false;
        if (pending.Length == 0 && ++tick % 2 == 0)
        {
            looking = true;
            try { changed = await Task.Run(storage.Signature) is { Length: > 0 } s && s != signature; } finally { looking = false; }
            if (gone || !owner.IsFree || Busy) return;
        }
        if (pending.Length > 0)
        {
            var why = pending;
            pending = "";
            await Reload(why);
        }
        else if (changed) await Reload(announce: true);
    }

    // ---------------------------------------------------------------- the cards

    private void BuildList()
    {
        egg = (-1, 0, null);
        list.Children.Clear();
        cards.Clear();
        if (disks.Count == 0) { list.Children.Add(Make.Label("No disks found. Press Refresh, or check that the drive is connected.", dim: true)); return; }
        var items = disks.Select(d => (d, hand.State is "refused" or "changed" && d.Number == hand.Asked ? hand.Why : d.NoMedia ? Words.Why("nomedia") : "")).ToList();
        DiskList.Add(list, items, Card, fold: foldTo, line: hand.Line, lineBad: hand.Bad, unfold: () =>
        {
            foldTo = -1;
            if (hand.State == "chosen") hand = new(-1, "none");
            BuildList();
            SelectionChanged();
        });
    }

    private DiskCard Card(Disk d, string why)
    {
        var flags = new[] { (d.IsSystem, "system"), (d.IsBoot, "boot") }.Where(f => f.Item1).Select(f => RodaLanguage.Text(f.Item2)).ToList();
        var warn = new List<string> { InUse.Writing(d) };
        if (d.IsOffline) warn.Add("Offline: Windows does not use this disk until it is brought online.");
        if (d.IsReadOnly) warn.Add("Read-only: nothing can be written to it until read-only is cleared.");
        var card = new DiskCard(d, new()
        {
            KindLine = $"{d.Kind.Label}   {(d.Style.Length > 0 ? d.Style : "no table")}   health: {d.Health}" + (flags.Count > 0 ? $"   [{string.Join(", ", flags)}]" : ""),
            Warn = warn, Why = why, WindowsLine = d.WindowsLine, Strip = Map(d, why.Length > 0), Accent = Theme.Gold, Chosen = why.Length == 0 && WholeChosen(d.Number),
            Click = () =>
            {
                ChooseWhole(d.Number);
                EggStep(d.Number);
            },
        });
        if (why.Length == 0)
            card.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                Choose(d.Number, null);
                ShowMenu(card);
            };
        return cards[d.Number] = card;
    }

    private void ChooseWhole(int number)
    {
        // Once more on the same one lets go of it.
        if (WholeChosen(number)) selDisk = null; else (selDisk, selPart) = (number, null);
        SelectionChanged();
    }

    private void EggStep(int number)
    {
        if (egg.Line is not null) list.Children.Remove(egg.Line);
        egg = (number, egg.Disk == number ? egg.Count + 1 : 1, null);
        if (egg.Count != 3 || !cards.TryGetValue(number, out var card) || stick.Where(card.Disk).Length > 0) return;
        egg.Line = Make.Label("[Logic - Easy: Success] Yes, this is the disk you clicked twice already.", colour: Theme.TextOff).At(4, 0, 0, 6);
        list.Children.Insert(list.Children.IndexOf(card) + 1, egg.Line);
    }

    private void ShowMenu(UIElement at)
    {
        var menu = new ContextMenu { PlacementTarget = at };
        foreach (var b in buttons)
        {
            var item = new MenuItem { Header = Make.Label(b.Text), IsEnabled = b.IsEnabled };
            item.Click += (_, _) => b.Press();
            menu.Items.Add(item);
        }
        menu.IsOpen = menu.Items.Count > 0;
    }

    private Drawn Map(Disk d, bool off)
    {
        var hits = new Dictionary<int, Rect>();
        var map = new Drawn(54, (g, on) => PaintMap(on, g, d, hits));
        int? Hit(MouseEventArgs e) => hits.Where(h => h.Value.Contains(e.GetPosition(map))).Select(h => (int?)h.Key).FirstOrDefault();
        map.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (off) return;
            var hit = Hit(e);
            if (selDisk == d.Number && selPart == hit) Choose(null, null);
            else Choose(d.Number, hit);
        };
        map.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (off) return;
            Choose(d.Number, Hit(e));
            ShowMenu(map);
        };
        return map;
    }

    private void PaintMap(Drawn map, DrawingContext g, Disk disk, Dictionary<int, Rect> hits)
    {
        hits.Clear();
        if (disk.Size <= 0) return;
        var (W, H) = (Math.Floor(map.ActualWidth), map.ActualHeight);
        const double trackTop = 2, trackH = 18, spineY = trackTop + trackH + 12, labelY = spineY + 3;
        var scale = W / disk.Size;

        var segs = new List<(bool Free, long Offset, long Size, string Label, string Role, Partition? Part)>();
        long cursor = 0;
        foreach (var p in disk.Partitions.OrderBy(p => p.Offset))
        {
            if (p.Offset - cursor > 1 << 20) segs.Add((true, cursor, p.Offset - cursor, "free " + Words.Size(p.Offset - cursor), "", null));
            var name = p.Label.Length > 0 ? p.Label : p.Foreign ? p.Id!.Short : p.FileSystem.Length > 0 ? p.FileSystem : p.Id?.Short ?? p.Type;
            var label = ((p.Letter.Length > 0 ? p.Letter + ":" : "") + " " + name).Trim();
            if (label.Length == 0) label = "partition " + p.Number;
            if (p.FreeText.Length > 0) label += ", " + p.FreeText;
            segs.Add((false, p.Offset, p.Size, label, p.Foreign ? p.Id!.Role : "", p));
            cursor = p.Offset + p.Size;
        }
        if (disk.Size - cursor > 1 << 20 && !(disk.Id is not null && disk.Partitions.Count == 0)) segs.Add((true, cursor, disk.Size - cursor, "free " + Words.Size(disk.Size - cursor), "", null));
        if (segs.Count == 0) segs.Add(disk.Id is { } id ? (false, 0, disk.Size, "whole disk: " + id.Short, id.Role, null) : (true, 0, disk.Size, "unallocated", "", null));

        var light = Theme.IsLight;
        var (line, text) = light ? (Theme.LineSoft, Theme.Text) : (Theme.Line, Theme.TextDim);
        g.Fill(line, new(0, spineY, W, 1));
        var lastRight = -1.0;
        foreach (var s in segs)
        {
            var x = Math.Floor(s.Offset * scale);
            var w = Math.Max(3, Math.Floor(s.Size * scale));
            if (x + w > W) w = Math.Max(1, W - x);
            var sel = s.Part is not null && selDisk == disk.Number && selPart == s.Part.Number;
            var box = new Rect(x, trackTop, w, trackH);
            if (!s.Free)
            {
                if (s.Part is not null) hits[s.Part.Number] = new(x, 0, w, H);
                var kind = s.Part is null ? Theme.SlateRise : DiskCard.PartColour(s.Part);
                g.Fill(Theme.Clear(kind, (light, sel) switch { (true, true) => 220, (true, false) => 150, (false, true) => 130, _ => 70 }), box);
                g.Frame(sel ? Theme.Amber : light ? Theme.Mix(kind, Brushes.Black, 0.3) : kind, box, sel ? 2 : 1);
                if (s.Role.Length > 0)
                {
                    g.Fill(Theme.Amber, new(x, trackTop, Math.Min(3, w), trackH));
                    if (w >= 26) g.DrawImage(Icons.Get("role-" + s.Role), new(x + 7, trackTop + 2, 14, 14));
                }
            }
            else g.DrawRectangle(null, new(line, 1) { DashStyle = DashStyles.Dash }, new(x + 0.5, trackTop + 0.5, Math.Max(1, w - 1), trackH - 1));
            // The line down to the spine, and the label under it: left out when it would run into the one before.
            var mid = Math.Floor(x + w / 2);
            g.Fill(sel ? Theme.Amber : line, new(mid, trackTop + trackH, 1, spineY - trackTop - trackH));
            var words = Paint.Words(RodaLanguage.Text(s.Label), Theme.Credit, sel ? Theme.Amber : text, map);
            var lx = Math.Max(0, Math.Min(mid - words.Width / 2, W - words.Width));
            if (lx <= lastRight && !sel) continue;
            g.DrawText(words, new(lx, labelY));
            lastRight = lx + words.Width + 6;
        }
    }

    // ---------------------------------------------------------------- the selection and its buttons

    private void SelectionChanged()
    {
        foreach (var (n, c) in cards)
        {
            c.Strip!.InvalidateVisual();
            if (c.Chosen != WholeChosen(n)) c.Chosen = WholeChosen(n);
        }
        actions.Children.Clear();
        buttons.Clear();
        whyNotes.Clear();
        ShowInfo(null);
        if (Chosen is not { } d)
        {
            detail.Text = "Nothing selected. Click a partition, or a disk's card (or its free space) for whole-disk actions; the buttons below open the other disk tools with that disk.";
            HubGroup(null, "");
            return;
        }
        var model = d.Model.Length > 0 ? d.Model : "(no name)";
        if (ChosenPart is { } p)
        {
            detail.Text = $"Disk {d.Number}, partition {p.Number} ({model}):  {(p.Letter.Length > 0 ? p.Letter + ":" : "(no letter)")}  {Words.Size(p.Size)}  {p.FsText}" + (p.LabelText.Length > 0 ? $" \"{p.LabelText}\"" : "") + (p.IsActive ? "  active" : "") + (p.FreeText.Length > 0 ? $"  ({RodaLanguage.Text(p.FreeText)})" : "");
            if (p.Foreign) ShowInfo(p.Id); else if (p.Id is { Uuid.Length: > 0 }) ShowInfo(p.Id, uuidOnly: true);
            Heading("This partition");
            PartitionActions(d, p);
            HubGroup(d, "Open another tool with disk " + d.Number);
        }
        else
        {
            detail.Text = $"Disk {d.Number} selected (whole disk): {model}, {Words.Size(d.Size)}, {(d.Style.Length > 0 ? d.Style : "no table")}" + (d.LargestFree > 1 << 20 ? "   free: " + Words.Size(d.LargestFree) : "");
            ShowInfo(d.Id);
            Heading("This disk");
            DiskActions(d);
            HubGroup(d, "Open another tool with this disk");
        }
        // Why the greyed buttons are greyed.
        var why = whyNotes.Where(n => n.Line.Length == 0).GroupBy(n => n.Why).Select(g => string.Join(", ", g.Select(n => n.Name)) + ": " + g.Key).Concat(whyNotes.Where(n => n.Line.Length > 0).Select(n => n.Line)).ToList();
        if (why.Count > 0) detail.Text += "\r\n" + string.Join("\r\n", why);
        // Later: the bar below has grown by then.
        if (cards.TryGetValue(d.Number, out var card)) Dispatcher.BeginInvoke(card.BringIntoView, DispatcherPriority.Loaded);
    }

    private void ShowInfo(FsId? id, bool uuidOnly = false)
    {
        info.Child = id is null || uuidOnly ? null : new Row("role-" + id.Role, id.InfoLine, Theme.Amber);
        uuid.Text = "UUID " + id?.Uuid;
        uuid.Show(id is { Uuid.Length: > 0 });
    }

    private void Heading(string text)
    {
        actions.Children.Add(Make.Label(text, dim: true, font: Theme.UiBold).At(0, actions.Children.Count > 0 ? 6 : 0, 0, 0));
        actions.Children.Add(group = new());
    }

    private void HubGroup(Disk? d, string heading)
    {
        Heading(d is null ? "Open another tool with a disk (choose a disk first)" : heading);
        foreach (var e in Hub.For(d, stick, isPe)) Button(e.Tool.Text, e.Tool.Icon, () => OpenTool(e.Tool.Name, d!), why: e.Why, line: e.Line, danger: e.Tool.Name == "footgun");
    }

    /// <param name="why">Greyed before the click; the reason goes under the selection line.</param>
    private void Button(string text, string icon, Action click, bool off = false, string why = "", string line = "", bool danger = false)
    {
        var dead = off || why.Length > 0;
        var b = new LookButton(text, icon, click, dead ? Theme.TextDim : danger ? Theme.Bad : Theme.Amber) { MinWidth = 150, Margin = new(0, 3, 8, 3), IsEnabled = !dead };
        if (danger && !dead) b.Edge = Theme.Bad;
        if (why.Length > 0) b.ToolTip = why;
        if (why.Length > 0 && why != "Choose a disk first") whyNotes.Add(new(text.TrimEnd('.'), why, line));
        buttons.Add(b);
        group.Children.Add(b);
    }

    /// <summary>False while a change runs: nothing on the page can be pressed.</summary>
    private void Open(bool open)
    {
        foreach (UIElement c in Children) c.IsEnabled = open || c == bottom;
        actions.IsEnabled = open;
        (owner.Cursor, owner.ForceCursor) = (open ? null : Cursors.Wait, !open);
    }

    // ---------------------------------------------------------------- the other tools

    private void OpenTool(string tool, Disk d)
    {
        var (name, number) = (Words.Tool(tool), d.Number.ToString(CultureInfo.InvariantCulture));
        string[] args;
        var said = $"{name} is open with disk {number} chosen. Disk Generalmajor reads the disks again when it closes.";
        if (tool == "diskspace")
        {
            var roots = Hub.ContentRoots(d, selDisk == d.Number ? selPart : null);
            if (roots.Count == 0) { Say(Hub.NoLetter, false); return; }
            if (storage.IsTest) { Say($"Test disks: Disk space is not opened (it would show {string.Join(' ', roots)})."); return; }
            args = ["--tool", tool, "--drive", string.Join(',', roots.Select(r => r.TrimEnd('\\')))];
            said = Hub.ContentText(d.Number, roots);
        }
        else
        {
            if (storage.IsTest) { Say($"Test disks: {name} is not opened (it would get disk {number})."); return; }
            args = ["--tool", tool, "--disk", number, "--key", d.KeyArg, "--from", "disk-general"];
        }
        try
        {
            var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
            if (p is not null && tool != "diskspace") watch.Add((p, tool));
            Say(said, true);
        }
        catch (System.ComponentModel.Win32Exception e) { Say($"{name} did not start: {e.Message}", false); }
    }

    // ---------------------------------------------------------------- changes

    /// <summary>False, and says why, when a change to this disk cannot be made now.</summary>
    private bool MayChange(Disk? d = null)
    {
        if (!admin) { Say("You need administrator rights to change disks. Press Restart as administrator.", false); return false; }
        if (d is not null && Changes.InUseRefusal(d) is { Length: > 0 } no) { Say(no, false); return false; }
        return true;
    }

    /// <summary>Runs one change off the window's thread. The window waits for it: nothing in it can be pressed, and it cannot be closed.</summary>
    private async void Do(Disk d, Partition? p, string what, string ok, Action work, string table = "", Func<string>? okText = null, bool dropPart = false)
    {
        Busy = true;
        Say("Working on disk " + d.Number + ". Do not switch the PC off.");
        Open(false);
        (bool Ok, string Text) r;
        try
        {
            r = await Task.Run(() => table.Length > 0 ? changes.RunTable(d, p, what, table, ok, work) : changes.Run(d, p, what, ok, work));
        }
        catch (Exception e) { r = (false, "Failed: " + e.Message); }
        Busy = false;
        Open(true);
        if (r.Ok)
        {
            if (dropPart) selPart = null;
            Say(okText?.Invoke() is { Length: > 0 } better ? better : r.Text, true);
            await Reload();
        }
        else Say(okText is null ? r.Text : Regex.Replace(r.Text, "^Failed: ", ""), false);
    }

    private IReadOnlyList<string> BackupDirs()
    {
        var all = new List<string>();
        if (!storage.IsTest && Stick.Letters().FirstOrDefault() is { } l) all.Add(l + @":\ianitorpe\partbackups");
        if (backupDir.Length > 0) all.Add(backupDir);
        return all;
    }

    private string BackupLine(Disk d) => PartBackup.FolderFor(d, BackupDirs()) is { Length: > 0 } dir ? $"The partition table is saved first, to {dir}." : "The partition table is saved first, to a folder you pick on another disk.";

    private string PickBackupDir(Disk d)
    {
        var mine = d.Letters.ToHashSet();
        while (true)
        {
            var p = Ask.Folder(owner, "Where should the partition-table backups go?", $"Pick a folder on a drive that is not on disk {d.Number}, the disk being changed.");
            if (p is null) return "";
            if (!mine.Contains(p[..1].ToUpperInvariant())) return backupDir = p;
            Ask.Confirm(owner, "Pick another drive", [$"That folder is on {p[..1].ToUpperInvariant()}:, which is on disk {d.Number}, the disk being changed. Pick a folder on another drive."], ok: "OK");
        }
    }

    /// <summary>Called off the window's thread, before a change to the table.</summary>
    private (bool Go, string Note) BackUpTable(Disk d, string reason)
    {
        var why = "No folder was chosen for it.";
        // The letters as they are now: one can have moved since the disks were read.
        var now = storage.Again(d.Number) ?? d;
        var dir = PartBackup.FolderFor(now, BackupDirs());
        if (dir.Length == 0) dir = Dispatcher.Invoke(() => PickBackupDir(now));
        if (dir.Length > 0)
        {
            // Test disks have nothing to read but their own image file.
            if (storage.IsTest && d.ImagePath.Length == 0) return (true, "");
            var r = PartBackup.Save(PartBackup.Target.Of(d), dir, reason);
            if (r.Ok) return (true, $"Table saved ({Path.GetFileName(r.Folder)}).");
            why = Regex.Replace(r.Message, @"^Partition table NOT saved:\s*", "");
        }
        var go = Dispatcher.Invoke(() => Ask.Confirm(owner, "No backup of the partition table",
            [$"Disk {d.Number}: the partition table could not be saved ({why.TrimEnd('.')}).", d.Line, "Without a saved copy there is no way back: you cannot put the old table back if something goes wrong."], ok: "Continue without backup", cancelDefault: true));
        return go ? (true, "No table backup.") : (false, "");
    }

    private IEnumerable<string> StickLine(Disk d, Partition? p = null) => stick.Warning(d, p) is { Length: > 0 } w ? [w] : [];

    private void DiskActions(Disk d)
    {
        var n = d.Number;
        string Why(string action) => Hub.ActionWhy(d, action, stick);
        if (d.IsOffline)
            Button("Bring online", "power", () => { if (MayChange(d)) Do(d, null, "online", $"Disk {n} brought online.", () => storage.SetOffline(n, false)); }, why: Why("online"));
        else
            Button("Take offline", "power", () =>
            {
                if (MayChange(d) && Ask.Confirm(owner, "Take disk offline", [$"Disk {n} ({d.Name}, {Words.Size(d.Size)}) will go offline.", "Its drive letters disappear, and programs using it lose access, until you bring it online again. No files are changed.", .. StickLine(d)]))
                    Do(d, null, "offline", $"Disk {n} taken offline.", () => storage.SetOffline(n, true));
            }, why: Why("offline"));
        if (d.IsReadOnly)
            Button("Clear read-only", "unlock", () => { if (MayChange(d)) Do(d, null, "readonly", $"Disk {n} is now writable.", () => storage.SetReadOnly(n, false)); }, why: Why("clearro"));
        else
            Button("Set read-only", "lock", () => { if (MayChange(d)) Do(d, null, "readonly", $"Disk {n} set read-only.", () => storage.SetReadOnly(n, true)); }, why: Why("readonly"));
        if (d.IsRaw)
            foreach (var style in new[] { "GPT", "MBR" })
                Button("Initialise " + style, "table", () =>
                {
                    if (MayChange(d) && Ask.Confirm(owner, $"Initialise disk ({style})",
                        [
                            $"Disk {n} ({d.Name}, {Words.Size(d.Size)}) will get a new, empty {style} partition table.", "Use this only on a new or wiped disk. If the disk held files, they become much harder to get back.", "Windows finds no readable partition table on this disk now, so there is usually no old table to put back afterwards.",
                            .. d.ForeignLines(), BackupLine(d), "Type the disk number to confirm.",
                        ], n.ToString(CultureInfo.InvariantCulture), "Initialise"))
                        Do(d, null, "init", $"Disk {n} initialised as {style}.", () => storage.Initialise(n, style == "GPT"), "Initialise " + style);
                }, why: Why("init"));
        Button("New partition", "plus", () =>
        {
            if (MayChange(d) && Ask.Confirm(owner, "New partition",
                [$"A new partition will fill the largest free space on disk {n} ({Words.Size(d.LargestFree)}).", d.Line, "It will be formatted NTFS and given the next free drive letter.", "If you want files back from a deleted partition in that free space, press Cancel: the format overwrites a part of them.", .. StickLine(d), BackupLine(d), "Type the disk number to confirm."], n.ToString(CultureInfo.InvariantCulture), "Create"))
                Do(d, null, "newpart", $"New partition created on disk {n}.", () => storage.NewPartition(n), "New partition");
        }, off: d.IsRaw || d.LargestFree <= 10 << 20, why: Why("newpart"));
        Button("Restore partition table...", "recover", () => RestoreTable(d), why: Why("restore"));
    }

    private void RestoreTable(Disk d)
    {
        if (!MayChange(d)) return;
        var n = d.Number;
        if (stick.Where(d) == "stick") { Say("Not restored: this disk is the IanitorPE stick.", false); return; }
        var dirs = BackupDirs();
        if (dirs.Count == 0)
        {
            // With no stick, the folder of an earlier run has to be shown.
            if (Ask.Folder(owner, "Where are the partition-table backups?", "No IanitorPE stick found. Pick the folder where the backups were saved.") is not { } p) return;
            backupDir = p;
            dirs = BackupDirs();
        }
        var all = PartBackup.For(d, dirs);
        if (all.Count == 0) { Say($"No table backups of disk {n} in {string.Join(", ", dirs)}.", false); return; }
        var at = Ask.Choose(owner, "Restore the partition table", $"Restore the partition table of disk {n}", d.Line + ". Backups of this disk, newest first:", all.Select(b => b.Text).ToList());
        if (at < 0) return;
        var pick = all[at];
        var noSerial = d.ImagePath.Length == 0 && d.Serial.Trim().Length == 0;
        var type = noSerial ? (d.Size / (double)(1 << 30)).ToString("0.00", CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture);
        string[] last = noSerial
            ? [$"This disk reports no serial. The backup is of a {pick.Model}, {type} GB. Only the newest backup of that model and size can be used.", $"To restore its table onto disk {n}, type its size in GB as shown."]
            : ["Type the disk number to confirm."];
        if (!Ask.Confirm(owner, "Restore partition table",
            [
                $"The partition table of disk {n} will be put back as it was: {pick.Text}.", d.Line,
                "WARNING: this writes the partition table only. Partitions made since that backup disappear from the table (their files stay on the disk until something overwrites them).",
                "It does not bring back files that a format erased, and it does not undo a resize.",
                "The disk goes offline while it is written, then comes back.", "The table as it is now is saved first, next to that backup.", .. last,
            ], type, "Restore")) return;
        var said = "";
        Do(d, null, "restore", $"Partition table of disk {n} restored from {Path.GetFileName(pick.Folder)}.", () =>
        {
            var r = PartBackup.Restore(pick.Folder, PartBackup.Target.Of(d), storage, noSerial);
            if (!r.Ok) throw new StorageException(r.Message);
            said = r.Message;
        }, okText: () => said, dropPart: true);
    }

    private void PartitionActions(Disk d, Partition p)
    {
        var why = Hub.ActionWhy(d, "partwrite", stick);
        var (n, at) = (d.Number, p.Number);
        // What is typed to confirm: the letter, or the number of one without a letter.
        var target = p.Letter.Length > 0 ? p.Letter : at.ToString(CultureInfo.InvariantCulture);
        if (p.Letter.Length > 0 && p.FileSystem.Length > 0 && p.Letter != "X")
        {
            Button("Check disk", "check", () => { if (MayChange()) StartChkdsk(d, p, false); });
            Button("Repair disk...", "wrench", () =>
            {
                if (!MayChange(d) || !Ask.Confirm(owner, "Repair file system",
                    [
                        $"chkdsk will REPAIR {p.Letter}: (chkdsk /f /x).", d.Line, p.Line, "The volume is taken offline while it runs; programs using it lose access.",
                        "A repair cannot be undone. It can move damaged files into the folder FOUND.000, or cut them short. Copy the files you need to another disk first.", $"Type \"{p.Letter}\" to confirm.",
                    ], p.Letter, "Repair")) return;
                StartChkdsk(d, p, true);
            }, why: why);
        }
        if (p.Letter.Length > 0)
        {
            Button("Change letter", "letter", () =>
            {
                if (!MayChange(d) || Ask.Text(owner, "Change drive letter", $"New letter for partition {at} (one letter, D-Z):", p.Letter) is not { Length: > 0 } v) return;
                if (Letter(v) is not { } l) { Say("Type one letter from D to Z.", false); return; }
                Do(d, p, "letter", $"Letter changed to {l}:", () => storage.SetLetter(n, at, p.Letter, l));
            }, why: why);
            Button("Remove letter", "letter", () =>
            {
                if (MayChange(d) && Ask.Confirm(owner, "Remove drive letter", [$"Partition {at} ({p.Letter}:) on disk {n} will lose its drive letter.", d.Line, "The files stay, but File Explorer and other programs no longer find them there. To give it a letter again, press Assign letter."]))
                    Do(d, p, "letter", "Drive letter removed.", () => storage.SetLetter(n, at, p.Letter, ""));
            }, why: why);
        }
        else
            Button("Assign letter", "letter", () =>
            {
                if (!MayChange(d) || Ask.Text(owner, "Assign drive letter", $"Letter for partition {at} (one letter, D-Z), or blank for next free:") is not { } v) return;
                if (v.Trim().Length == 0) Do(d, p, "letter", "Next free drive letter assigned.", () => storage.SetLetter(n, at, "", null));
                else if (Letter(v) is { } l) Do(d, p, "letter", $"Letter {l}: assigned.", () => storage.SetLetter(n, at, "", l));
                else Say("Type one letter from D to Z, or leave it empty.", false);
            }, why: why);
        Button("Format...", "format", () => FormatPartition(d, p, target), why: why);
        Button("Resize...", "resize", () => ResizePartition(d, p, target), why: why);
        if (d.Style == "MBR" && !p.IsActive)
            Button("Set active", "flag", () =>
            {
                if (MayChange(d) && Ask.Confirm(owner, "Set partition active", [$"Partition {at} on disk {n} will be marked active.", d.Line, "A PC that starts in BIOS mode starts from the active partition. If this partition holds no start files, the PC does not start from this disk. To undo it, set the old partition active again.", BackupLine(d), "Type the disk number to confirm."], n.ToString(CultureInfo.InvariantCulture), "Set active"))
                    Do(d, p, "active", $"Partition {at} set active.", () => storage.SetActive(n, at), $"Set partition {at} active");
            }, why: why);
        Button("Delete...", "delete", () =>
        {
            if (!MayChange(d)) return;
            var lines = new List<string>
            {
                $"Delete {(p.Letter.Length > 0 ? $"{p.Letter}: (partition {at})" : "partition " + at)}{(p.Label.Length > 0 ? $" \"{p.Label}\"" : "")} on disk {n} ({Words.Size(p.Size)}).", d.Line, p.Line,
                "You lose the partition and all its files; the space becomes unallocated.",
                "The only way back is Restore partition table..., with the table that is saved first. It can bring the files back only while nothing else has been written to that space.",
            };
            lines.AddRange(StartLine(d, p, "deleting"));
            lines.AddRange([.. StickLine(d, p), .. d.ForeignLines(p), BackupLine(d), $"Type \"{target}\" to confirm."]);
            if (Ask.Confirm(owner, "Delete partition", lines, target, "Delete")) Do(d, p, "delete", $"Partition {at} deleted.", () => storage.Delete(n, at), "Delete partition " + at, dropPart: true);
        }, why: why);
    }

    /// <summary>A warning when the PC, or a Windows on this disk, may need the partition to start.</summary>
    private static IEnumerable<string> StartLine(Disk d, Partition p, string doing) =>
        d.IsBoot || d.IsSystem || p.IsActive || Regex.IsMatch(p.Type, "System|Reserved|Recovery") ? [$"WARNING: this is a system, boot or recovery partition, or it is on the disk that Windows runs from. After {doing} it, the PC can fail to start."] : [];

    private static string? Letter(string text) => text.Trim().TrimEnd(':').ToUpperInvariant() is [>= 'D' and <= 'Z'] l ? l : null;

    private void FormatPartition(Disk d, Partition p, string target)
    {
        if (!MayChange(d)) return;
        if (Ask.Text(owner, "Format partition", "File system (NTFS for Windows, exFAT for USB sticks used with other devices, FAT32 for old devices):", "NTFS") is not { Length: > 0 } asked) return;
        var fs = asked.Trim().ToUpperInvariant();
        if (fs is not ("NTFS" or "EXFAT" or "FAT32")) { Say("Choose NTFS, exFAT or FAT32.", false); return; }
        // Ianitor went on when the label question was cancelled; here Cancel stops.
        if (Ask.Text(owner, "Format partition", "Volume label (optional):", p.Label) is not { } label) return;
        var what = p.Letter.Length > 0 ? p.Letter + ":" : "partition " + p.Number;
        if (Ask.Confirm(owner, "Format partition",
            [$"Format {what} on disk {d.Number} as {fs}.", d.Line, p.Line, "Every file on this partition will be erased. This cannot be undone, and no backup is made.", "Programs that have files open on it lose them, with anything not saved yet: close them first.", .. StartLine(d, p, "formatting"), .. StickLine(d, p), .. d.ForeignLines(p), $"Type \"{target}\" to confirm."], target, "Format"))
            Do(d, p, "format", $"Formatted {what} as {fs}.", () => storage.Format(d.Number, p.Number, fs == "EXFAT" ? "exFAT" : fs, label));
    }

    private async void ResizePartition(Disk d, Partition p, string target)
    {
        if (!MayChange(d)) return;
        Say("Asking Windows how small and how large this partition can be...");
        actions.IsEnabled = false;
        (long Min, long Max)? limits;
        try { limits = await Task.Run(() => storage.SupportedSize(d.Number, p.Number)); }
        finally { actions.IsEnabled = true; }
        if (gone || Busy) return;
        Say("");
        var range = limits is { } r ? $" Smallest possible: {Words.Size(r.Min)}, largest: {Words.Size(r.Max)}." : "";
        if (Ask.Text(owner, "Resize partition", $"New size in GB for partition {p.Number} (now {Words.Size(p.Size)}).{range}") is not { Length: > 0 } v) return;
        // A comma or a dot, whatever this PC uses.
        if (!double.TryParse(v.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) || !(gb > 0 && gb < 1 << 23)) { Say("Give the new size as a number of GB.", false); return; }
        var bytes = (long)(gb * (1 << 30));
        if (limits is { } l && bytes < l.Min)
        {
            Ask.Confirm(owner, "Shrink blocked by files",
                [$"Smallest possible size here: {Words.Size(l.Min)}. Windows system files (pagefile.sys, hiberfil.sys, restore points) block anything smaller. To go smaller, start the installed Windows, turn off its page file, hibernation and System Restore for this drive, restart it, and shrink the partition there."], ok: "OK");
            Say($"Not resized: the smallest possible size is {Words.Size(l.Min)}.", false);
            return;
        }
        if (Ask.Confirm(owner, "Resize partition",
            [
                $"Partition {p.Number} on disk {d.Number} will be resized to about {Words.Size(bytes)}.", d.Line, p.Line, "Copy the files you need to another disk first: a resize that fails can lose every file on this partition. The saved partition table does not bring files back.", "Do not switch the PC off while this runs.",
                .. StickLine(d, p), .. d.ForeignLines(p), BackupLine(d), $"Type \"{target}\" to confirm.",
            ], target, "Resize"))
            Do(d, p, "resize", $"Partition {p.Number} resized.", () => storage.Resize(d.Number, p.Number, bytes), "Resize partition " + p.Number);
    }

    // ---------------------------------------------------------------- chkdsk

    private void StartChkdsk(Disk d, Partition p, bool repair)
    {
        if (chk is not null) { Say("A disk check is already running. Wait for it to finish.", false); return; }
        if (storage.IsTest) { Say("Test disks: nothing was checked.", false); return; }
        if (changes.Same(d, p) is { Length: > 0 } stop) { Say(stop, false); return; }
        try { chk = Chkdsk.Run(p.Letter, repair, Pc.LogDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Say("Could not start chkdsk: " + e.Message, false); return; }
        if (repair)
        {
            // The note goes with chkdsk itself, which carries on when this window closes.
            try { InUse.Set("disk-general", d, Words.Doing("chkdsk"), true, chk.Process.Id); chk.NotedDisk = d.Number; } catch (IOException) { }
        }
        lastLog = chk.Log;
        runNote.Text = chk.Repair ? "A repair cannot be stopped safely: let it finish, and do not switch the PC off. You can close this window; chkdsk carries on and still writes its log." : "Read-only: nothing on the disk is changed. You can stop it at any time.";
        (runText.Text, runText.Foreground) = ($"chkdsk {p.Letter}: starting...", Theme.Text);
        runBar.Show(0);
        runStop.Show(!chk.Repair);
        runLog.Show(false);
        run.Show(true);
        Say("");
        chkTimer.Start();
    }

    private void ShowRaw(string text)
    {
        if (!raw.IsVisible) return;
        var t = Regex.Replace(text, "\r?\n", "\r\n");
        if (raw.Text.Length == t.Length) return;
        raw.Text = t;
        raw.ScrollToEnd();
    }

    private void ChkdskTick()
    {
        if (chk is not { } c) { chkTimer.Stop(); return; }
        var text = Chkdsk.Read(c.Log);
        var took = DateTime.Now - c.Start;
        var time = $"{(int)took.TotalMinutes}:{took.Seconds:00}";
        ShowRaw(text);
        if (!c.Process.HasExited)
        {
            var (pct, stage) = Chkdsk.State(text);
            runText.Text = string.Join("  -  ", new[] { $"chkdsk {c.Letter}: {(c.Repair ? "REPAIR" : "check only")}", stage.Length > 0 ? stage : "starting", pct >= 0 ? pct + "%" : "", "running " + time }.Where(x => x.Length > 0));
            runBar.Show(Math.Max(0, pct) / 100.0);
            return;
        }
        chkTimer.Stop();
        text = Chkdsk.Read(c.Log);
        ShowRaw(text);
        var (verdict, kind) = c.Verdict(text);
        (runText.Text, runText.Foreground) = ($"{verdict}  (took {time})", kind switch { "good" => Theme.Good, "bad" => Theme.Bad, "warn" => Theme.Warn, _ => Theme.Text });
        if (!c.Stopped) runBar.Show(1);
        runNote.Text = "Log: " + c.Log;
        runStop.Show(false);
        runLog.Show(true);
        if (c.NotedDisk >= 0) InUse.Clear("disk-general", c.NotedDisk, c.Process.Id);
        chk = null;
    }

    private void SwitchRaw()
    {
        var shown = !raw.IsVisible;
        raw.Show(shown);
        runRaw.Text = shown ? "Hide chkdsk's own output" : "Show chkdsk's own output";
        if (!shown) return;
        raw.Text = "";
        if (lastLog.Length > 0) ShowRaw(Chkdsk.Read(lastLog));
    }

    private void OpenLog()
    {
        if (!File.Exists(lastLog)) { Say("The log is not there any more.", false); return; }
        try { Process.Start(new ProcessStartInfo("notepad.exe", [lastLog]) { UseShellExecute = false }); } catch (System.ComponentModel.Win32Exception e) { Say("Could not open the log: " + e.Message, false); }
    }

    private void Save()
    {
        if (Ask.SaveAs(owner, "Save disk report", $"ianitor-disks-{DateTime.Now:yyyyMMdd-HHmmss}.txt") is not { } file) return;
        try { File.WriteAllText(file, Report.Disks(disks)); Say("Saved to " + file, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Could not save: " + e.Message, false); }
    }
}
