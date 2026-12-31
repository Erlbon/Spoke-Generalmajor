using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Generalmajor.Engine;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>What fills a disk: a map of its folders, and lists beside it. It only reads.</summary>
internal sealed class DiskSpaceWindow : ToolWindow, IPictures
{
    private readonly Launch launch;
    private readonly bool test;
    private readonly SpaceNode top = SpaceNode.ThisPc();
    private readonly SpaceWalk walk;
    private readonly CancellationTokenSource stop = new();
    private readonly string dossier = SpacePrograms.Dossier, explorer = SpacePrograms.Explorer, winDirStat = SpacePrograms.WinDirStat;
    private Task reading = Task.CompletedTask;
    private double seconds;
    private bool gone;
    private string note = "";

    private WrapPanel bar = null!, crumb = null!;
    private LookButton back = null!, up = null!, files = null!, save = null!, wds = null!, colour = null!, find = null!, stopButton = null!;
    private TextBox findBox = null!;
    private TextBlock foot = null!;
    private SpaceMap map = null!;
    private SpaceSide side = null!;

    public SpaceNode Now => walk.Now;

    /// <summary>The disk has been read.</summary>
    public bool Done { get; private set; }

    /// <summary>Until then: what the map says instead.</summary>
    public string Message { get; private set; } = "Starting ...";

    /// <summary>Why there is nothing to show.</summary>
    public string Nothing => note.Length > 0 ? note : "Nothing was read here.";

    public bool ByKind { get; private set; }

    /// <summary>What Find found, or the files of one kind.</summary>
    public SpacePick? Pick { get; private set; }

    public string NowName => Now.IsTop ? "This PC" : Now.ShowName;

    public DiskSpaceWindow(Launch launch) : base("Disk space", 1040, 660, "diskspace")
    {
        this.launch = launch;
        test = launch.Fake.Length > 0;
        walk = new(top);
        (MinWidth, MinHeight) = (720, 480);
        PreviewKeyDown += Shortcut;
        Build();
        ContentRendered += async (_, _) => await (reading = Read());
        // Roda's theme picked anew: the same window in its colours.
        var themeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        themeTimer.Tick += (_, _) =>
        {
            if (!IsFree || !Theme.Changed()) return;
            var typed = findBox.Text;
            Recolour();
            Build();
            findBox.Text = typed;
        };
        if (!OffScreen) themeTimer.Start();
        Closed += (_, _) =>
        {
            gone = true;
            stop.Cancel();
            themeTimer.Stop();
        };
    }

    // ---------------------------------------------------------------- the window

    private static LookButton Button(string text, string icon, string tip, Action click) => new(text, icon, click, Theme.Amber) { ToolTip = tip, Margin = new(0, 3, 6, 3) };

    private void Build()
    {
        back = Button("Back", "back", "Back to where you were before (Backspace)", () => { walk.Back(); Moved(); });
        up = Button("Up", "up", "To the folder above (Alt+Up)", () => { if (walk.Up is { } t) Go(t); });
        files = dossier.Length > 0 ? Button("Open in Dossier", "folder", "Open this folder in Dossier, the file manager", () => Open(dossier, $"\"{Now.Path.TrimEnd('\\')}\\.\"", "Dossier"))
            : explorer.Length > 0 ? Button("Open in Explorer", "folder", "Open this folder in Explorer, the file manager", () => Open(explorer, SpacePrograms.Argument(Now), "Explorer"))
            : Button("Open in Dossier", "folder", "Dossier is not on this stick", () => { });
        save = Button("Save list", "save", "Save the folders and files under this folder as a text file or a CSV for a spreadsheet (Ctrl+S)", SaveList);
        wds = Button("Open in WinDirStat", "space", winDirStat.Length > 0 ? "Open this folder in WinDirStat (it can delete files; it asks first)" : "WinDirStat is not on this PC",
            () => Open(winDirStat, Now.IsTop ? string.Join(' ', top.Kids.Select(SpacePrograms.Argument)) : SpacePrograms.Argument(Now), "WinDirStat"));
        colour = Button(ByKind ? "Colour: kinds" : "Colour: folders", "colour", "Switch the colours of the blocks between folders and kinds of file", () =>
        {
            ByKind = !ByKind;
            colour.Text = ByKind ? "Colour: kinds" : "Colour: folders";
            Redraw();
        });
        findBox = Make.Input("", 150).At(6, 3, 6, 3);
        findBox.VerticalAlignment = VerticalAlignment.Center;
        findBox.ToolTip = "A part of a name: folders and files of 1 MB and more under this folder (Enter finds)";
        findBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Find();
            else if (e.Key == Key.Escape) { findBox.Text = ""; SetPick(null); }
            else return;
            e.Handled = true;
        };
        find = Button("Find", "find", "Find folders and files under this folder whose name holds the text (Enter)", Find);
        bar = Make.Flow(back, up, files, save, wds, colour, findBox, find).At(8, 5, 8, 2);
        crumb = new() { Margin = new(14, 0, 14, 6) };
        var head = new StackPanel { Background = Theme.SlateDark, Children = { bar, crumb } };

        foot = Make.Label("", dim: true, font: Theme.Small);
        var footBar = new Border { Child = foot, BorderBrush = Theme.Line, BorderThickness = new(0, 1, 0, 0), Padding = new(10, 5, 10, 5), SnapsToDevicePixels = true };

        stopButton = new("Stop", "stop") { ToolTip = "Stop reading, and show what has been read so far", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 100, 0, 0), IsEnabled = !stop.IsCancellationRequested };
        stopButton.Show(!Done);
        stopButton.Click += (_, _) =>
        {
            stop.Cancel();
            stopButton.IsEnabled = false;
            Say("Stopping ...");
        };
        (map, side) = (new(this) { Margin = new(0, 0, 8, 0) }, new(this));
        var body = new Grid { Margin = new(8), ColumnDefinitions = { new() { Width = new(70, GridUnitType.Star) }, new() { Width = new(30, GridUnitType.Star) } }, Children = { map, stopButton, side } };
        Grid.SetColumn(side, 1);

        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(footBar, Dock.Bottom);
        Body = new DockPanel { Children = { head, footBar, body } };
        Moved();
    }

    private void Redraw()
    {
        map.InvalidateVisual();
        side.InvalidateVisual();
    }

    private void Say(string message)
    {
        Message = message;
        map.InvalidateVisual();
    }

    private void Note(string text)
    {
        note = text;
        foot.Text = "Reads only: nothing in this window can delete."
            + (!Done ? "" : test ? " Read from a saved gdu list." : $" Scanned by Generalmajor in {Math.Max(1, Math.Round(seconds)).ToString(CultureInfo.InvariantCulture)} s.")
            + (note.Length > 0 ? "  " + note : "");
    }

    private string CrumbText(SpaceNode n) => n.IsTop ? "This PC" : n.Parent is { IsTop: false } ? n.ShowName : test ? $"{n.ShowName} ({Words.Size(n.Size)} used)" : SpaceDrives.Text(n);

    /// <summary>The path, the buttons, the foot, the map and the lists, after a move.</summary>
    private void Moved()
    {
        crumb.Children.Clear();
        var trail = walk.Trail;
        foreach (var n in trail)
        {
            var l = n == trail[^1] ? Make.Label(CrumbText(n), font: Theme.UiBold, colour: Theme.Amber) : Make.Label(CrumbText(n), dim: true);
            RodaLanguage.SetKeep(l, n.Parent is { IsTop: false });
            crumb.Children.Add(l);
            if (n == trail[^1]) break;
            l.Cursor = Cursors.Hand;
            l.MouseLeftButtonUp += (_, _) => Go(n);
            l.ToolTip = RodaLanguage.Text("Go back to " + l.Text);
            crumb.Children.Add(Make.Label("  >  ", dim: true));
        }

        back.IsEnabled = Done && walk.CanBack;
        up.IsEnabled = Done && walk.Up is not null;
        colour.IsEnabled = find.IsEnabled = save.IsEnabled = Done;
        files.IsEnabled = Done && !Now.IsTop && (dossier.Length > 0 || explorer.Length > 0);
        wds.IsEnabled = winDirStat.Length > 0 && (Now.IsTop ? top.Kids.Count > 0 : Done);
        Note(note);
        Redraw();
    }

    public void Go(SpaceNode to)
    {
        walk.Go(to);
        Moved();
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        var (key, alt, control) = (e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers.HasFlag(ModifierKeys.Alt), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        // Typing in the Find box.
        if (findBox.IsKeyboardFocused && !control && !alt) return;
        if (key == Key.Back || alt && key == Key.Left) back.Press();
        else if (alt && key == Key.Up) up.Press();
        else if (control && key == Key.S) save.Press();
        else if (control && key == Key.F) { findBox.Focus(); findBox.SelectAll(); }
        else return;
        e.Handled = true;
    }

    // ---------------------------------------------------------------- Find, a kind's files, the saved list, the other programs

    public void SetPick(SpacePick? pick)
    {
        Pick = pick;
        Redraw();
    }

    private void Find()
    {
        if (!Done) return;
        var t = findBox.Text.Trim();
        if (t.Length == 0) { SetPick(null); return; }
        var hits = Now.Find(t);
        SetPick(new($"Found {hits.Count}{(hits.Count >= 200 ? "+" : "")}: \"{t}\" in {NowName}", Now, hits, $"Nothing named \"{t}\" here. Files under 1 MB are only counted, never named, so they cannot be found."));
    }

    public void ShowKind(string kind) => SetPick(new($"{kind} in {NowName}", Now, Now.FilesOf(kind), $"No {kind.ToLowerInvariant()} file of 1 MB or more here: they are all in Small files."));

    private void SaveList()
    {
        if (Ask.SaveAs(this, "Save the list", SpaceList.FileName(Now), "Text file (*.txt)|*.txt|CSV for a spreadsheet (*.csv)|*.csv",
            Stick.Letters().FirstOrDefault() is { } l ? l + @":\" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) is not { } file) return;
        try
        {
            SpaceList.Save(Now, file);
            Note("The list is saved: " + file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Note("The list was NOT saved: " + e.Message); }
    }

    private void Open(string program, string line, string name)
    {
        if (test) { Note($"(test: {name} is not started; it would get {line})"); return; }
        try { Process.Start(new ProcessStartInfo(program, line) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program) })?.Dispose(); }
        catch (Win32Exception e) { Note($"{name} did not start: {e.Message}"); }
    }

    // ---------------------------------------------------------------- reading

    private async Task Read()
    {
        if (launch.State == "reading") { Say("Reading C: ... 12 s\r\nA full disk takes a minute or so; nothing on it is changed."); return; }
        var clock = Stopwatch.StartNew();
        var notes = new List<string>();
        if (test) foreach (var f in launch.Fake.Split(',')) top.AddDrive(GduList.Read(f, top));
        else
        {
            // A picture reads no drive: only a folder it is told.
            var roots = SpaceDrives.Roots(launch.Drive).Where(r => !OffScreen || r.Length > 3).ToList();
            if (roots.Count == 0) notes.Add("No drive with a letter to read.");
            foreach (var root in roots)
            {
                if (stop.IsCancellationRequested) break;
                var since = clock.Elapsed;
                var used = await Task.Run(() => SpaceDrives.Used(root));
                var reader = new SpaceReader(root, top, used, stop.Token);
                var run = reader.Run();
                while (await Task.WhenAny(run, Task.Delay(150)) != run)
                {
                    if (gone) return;
                    if (!stop.IsCancellationRequested) Say($"Reading {root.TrimEnd('\\')} ... {Math.Round((clock.Elapsed - since).TotalSeconds).ToString(CultureInfo.InvariantCulture)} s\r\nA full disk takes a minute or so; nothing on it is changed.");
                }
                await run;
                if (gone) return;
                if (reader.Error.Length == 0) top.AddDrive(reader.Root);
                if (SpaceDrives.Missed(root, reader.Error, reader.Unread, stop.IsCancellationRequested ? 0 : used - reader.Root.Size, Pc.IsAdmin) is { Length: > 0 } missed) notes.Add(missed);
            }
            if (stop.IsCancellationRequested) notes.Insert(0, "Stopped before all was read: the sizes here are only a part.");
        }
        if (gone) return;
        seconds = clock.Elapsed.TotalSeconds;
        Done = true;
        stopButton.Show(false);
        note = string.Join(' ', notes);
        walk.Go(walk.Home, false);
        Moved();
    }

    /// <summary>"open=C:\Users;find=clip;kind=Videos;colour=kinds;press=Up" or "reading".</summary>
    async Task IPictures.Prepare(Launch launch)
    {
        await reading;
        foreach (var s in launch.State.Split(';'))
        {
            var (what, value) = s.IndexOf('=') is > 0 and var at ? (s[..at], s[(at + 1)..]) : (s, "");
            switch (what)
            {
                case "open" when top.At(value) is { } n: walk.Go(n, false); Moved(); break;
                case "colour": colour.Press(); break;
                case "find": findBox.Text = value; find.Press(); break;
                case "kind": ShowKind(value); break;
                // Not Save list: it asks where.
                case "press" when bar.Children.OfType<LookButton>().FirstOrDefault(b => b.Text == value) is { } b && b != save && test: b.Press(); break;
            }
        }
        await Task.Delay(100);
    }
}
