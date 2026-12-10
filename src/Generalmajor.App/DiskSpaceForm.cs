using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>What fills a disk: a map of its folders, and lists beside it. It only reads.</summary>
internal sealed class DiskSpaceForm : ToolForm, IPictures
{
    private readonly Launch launch;
    private readonly bool test;
    private readonly SpaceNode top = SpaceNode.ThisPc();
    private readonly SpaceWalk walk;
    private readonly CancellationTokenSource stop = new();
    private readonly System.Windows.Forms.Timer themeTimer = new() { Interval = 2000 };
    private readonly ToolTip tips = new() { InitialDelay = 300, ReshowDelay = 100, AutoPopDelay = 15000 };
    private readonly string dossier = SpacePrograms.Dossier, explorer = SpacePrograms.Explorer, winDirStat = SpacePrograms.WinDirStat;
    private Task reading = Task.CompletedTask;
    private double seconds;
    private string note = "";

    private FlowLayoutPanel bar = null!, crumb = null!;
    private RoundButton back = null!, up = null!, files = null!, save = null!, wds = null!, colour = null!, find = null!, stopButton = null!;
    private TextBox findBox = null!;
    private Label foot = null!;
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

    public DiskSpaceForm(Launch launch) : base("Disk space", 1040, 660, "diskspace")
    {
        this.launch = launch;
        test = launch.Fake.Length > 0;
        walk = new(top);
        MinimumSize = new(720, 480);
        KeyPreview = true;
        KeyDown += Shortcut;
        Build();
        Shown += async (_, _) => await (reading = Read());
        FormClosed += (_, _) =>
        {
            stop.Cancel();
            themeTimer.Dispose();
        };
        // Roda's theme picked anew: the same window in its colours.
        themeTimer.Tick += (_, _) =>
        {
            if (!CanFocus || !Theme.Changed()) return;
            var typed = findBox.Text;
            Make.Clear(Controls);
            (BackColor, ForeColor) = (Theme.Slate, Theme.Text);
            Build();
            findBox.Text = typed;
        };
        if (!OffScreen) themeTimer.Start();
    }

    // ---------------------------------------------------------------- the window

    private RoundButton Button(string text, string icon, string tip, Action click)
    {
        var b = new RoundButton(text, 10, 30)
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Image = SpaceIcons.Get(icon), ImageAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText,
            Padding = new(6, 0, 6, 0), Margin = new(0, 0, 6, 0),
        };
        tips.SetToolTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private void Build()
    {
        bar = new() { Dock = DockStyle.Top, Height = 46, BackColor = Theme.SlateDark, WrapContents = false, Padding = new(8, 8, 8, 0) };
        back = Button("Back", "back", "Back to where you were before (Backspace)", () => { walk.Back(); Moved(); });
        up = Button("Up", "up", "To the folder above (Alt+Up)", () => { if (walk.Up is { } t) Go(t); });
        files = dossier.Length > 0 ? Button("Open in Dossier", "folder", "Open this folder in Dossier, the file manager", () => Open(dossier, $"\"{Now.Path.TrimEnd('\\')}\\.\"", "Dossier"))
            : explorer.Length > 0 ? Button("Open in Explorer", "folder", "Open this folder in Explorer, the file manager", () => Open(explorer, SpacePrograms.Argument(Now), "Explorer"))
            : Button("Open in Dossier", "folder", "Dossier is not on this stick", () => { });
        save = Button("Save list", "save", "Save the folders and files under this folder as a text file or a CSV for a spreadsheet (Ctrl+S)", SaveList);
        wds = Button("Open in WinDirStat", "map", winDirStat.Length > 0 ? "Open this folder in WinDirStat (it can delete files; it asks first)" : "WinDirStat is not on this PC",
            () => Open(winDirStat, Now.IsTop ? string.Join(' ', top.Kids.Select(SpacePrograms.Argument)) : SpacePrograms.Argument(Now), "WinDirStat"));
        colour = Button(ByKind ? "Colour: kinds" : "Colour: folders", "colour", "Switch the colours of the blocks between folders and kinds of file", () =>
        {
            ByKind = !ByKind;
            colour.Text = ByKind ? "Colour: kinds" : "Colour: folders";
            Redraw();
        });
        findBox = Make.Input("", 150);
        (findBox.Font, findBox.Margin) = (Theme.Ui, new(6, 4, 4, 0));
        tips.SetToolTip(findBox, "A part of a name: folders and files of 1 MB and more under this folder (Enter finds)");
        findBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) Find();
            else if (e.KeyCode == Keys.Escape) { findBox.Text = ""; SetPick(null); }
            else return;
            e.Handled = e.SuppressKeyPress = true;
        };
        find = Button("Find", "find", "Find folders and files under this folder whose name holds the text (Enter)", Find);
        bar.Controls.AddRange(back, up, files, save, wds, colour, findBox, find);
        // Windows shows no tip on a greyed button: the bar behind it says why.
        bar.MouseMove += (_, e) =>
        {
            var why = bar.GetChildAtPoint(e.Location) is { Enabled: false } b ? tips.GetToolTip(b) : "";
            if (tips.GetToolTip(bar) != why) tips.SetToolTip(bar, why);
        };

        var crumbBar = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Theme.SlateDark };
        crumb = new() { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Location = new(14, 4) };
        crumbBar.Controls.Add(crumb);

        var footBar = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Theme.Slate };
        footBar.Paint += (_, e) => Make.Fill(e.Graphics, Theme.Line, 0, 0, footBar.Width, 1);
        foot = Make.Label("", dim: true);
        (foot.Location, foot.Font) = (new(10, 6), new("Calibri", 10));
        footBar.Controls.Add(foot);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Slate, Padding = new(8) };
        body.ColumnStyles.Add(new(SizeType.Percent, 70));
        body.ColumnStyles.Add(new(SizeType.Percent, 30));
        body.RowStyles.Add(new(SizeType.Percent, 100));
        map = new(this, tips) { Dock = DockStyle.Fill, BackColor = Theme.Slate, Margin = new(0, 0, 8, 0) };
        side = new(this, tips) { Dock = DockStyle.Fill, BackColor = Theme.Slate, Margin = new(0) };
        body.Controls.Add(map, 0, 0);
        body.Controls.Add(side, 1, 0);

        stopButton = new("Stop", 110, 30, "stop") { Visible = !Done, Enabled = !stop.IsCancellationRequested };
        tips.SetToolTip(stopButton, "Stop reading, and show what has been read so far");
        stopButton.Click += (_, _) =>
        {
            stop.Cancel();
            stopButton.Enabled = false;
            Say("Stopping ...");
        };
        map.Controls.Add(stopButton);
        map.Resize += (_, _) => stopButton.Location = new((map.Width - stopButton.Width) / 2, map.Height / 2 + 34);

        Controls.AddRange(body, footBar, crumbBar, bar);
        body.BringToFront();
        Moved();
    }

    private void Redraw()
    {
        map.Invalidate();
        side.Invalidate();
    }

    private void Say(string message)
    {
        Message = message;
        map.Invalidate();
    }

    private void Note(string text)
    {
        note = text;
        foot.Text = "Reads only: nothing in this window can delete."
            + (!Done ? "" : test ? " Read from a saved gdu list." : $" Scanned by Generalmajor in {Math.Max(1, Math.Round(seconds)).ToString(CultureInfo.InvariantCulture)} s.")
            + (note.Length > 0 ? "  " + note : "");
        tips.SetToolTip(foot, note);
    }

    private string CrumbText(SpaceNode n) => n.IsTop ? "This PC" : n.Parent is { IsTop: false } ? n.ShowName : test ? $"{n.ShowName} ({Words.Size(n.Size)} used)" : SpaceDrives.Text(n);

    /// <summary>The path, the buttons, the foot, the map and the lists, after a move.</summary>
    private void Moved()
    {
        crumb.SuspendLayout();
        Make.Clear(crumb.Controls);
        var trail = walk.Trail;
        foreach (var n in trail)
        {
            var l = Make.Label(CrumbText(n));
            l.Margin = new(0);
            crumb.Controls.Add(l);
            if (n == trail[^1]) { (l.ForeColor, l.Font) = (Theme.Amber, Theme.UiBold); break; }
            (l.ForeColor, l.Cursor) = (Theme.TextDim, Cursors.Hand);
            l.Click += (_, _) => Go(n);
            tips.SetToolTip(l, "Go back to " + l.Text);
            var sep = Make.Label(" > ", dim: true);
            sep.Margin = new(0);
            crumb.Controls.Add(sep);
        }
        crumb.ResumeLayout();

        back.Enabled = Done && walk.CanBack;
        up.Enabled = Done && walk.Up is not null;
        colour.Enabled = find.Enabled = save.Enabled = Done;
        files.Enabled = Done && !Now.IsTop && (dossier.Length > 0 || explorer.Length > 0);
        wds.Enabled = winDirStat.Length > 0 && (Now.IsTop ? top.Kids.Count > 0 : Done);
        Note(note);
        Redraw();
    }

    public void Go(SpaceNode to)
    {
        walk.Go(to);
        Moved();
    }

    private void Shortcut(object? sender, KeyEventArgs e)
    {
        // Typing in the Find box.
        if (findBox.Focused && !e.Control && !e.Alt) return;
        if (e.KeyCode == Keys.Back || e is { Alt: true, KeyCode: Keys.Left }) back.PerformClick();
        else if (e is { Alt: true, KeyCode: Keys.Up }) up.PerformClick();
        else if (e is { Control: true, KeyCode: Keys.S }) save.PerformClick();
        else if (e is { Control: true, KeyCode: Keys.F }) { findBox.Focus(); findBox.SelectAll(); }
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
        using var d = new SaveFileDialog
        {
            Title = "Save the list", FileName = SpaceList.FileName(Now), Filter = "Text file (*.txt)|*.txt|CSV for a spreadsheet (*.csv)|*.csv", RestoreDirectory = true,
            InitialDirectory = Stick.Letters().FirstOrDefault() is { } l ? l + @":\" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            SpaceList.Save(Now, d.FileName);
            Note("The list is saved: " + d.FileName);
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
                    if (IsDisposed) return;
                    if (!stop.IsCancellationRequested) Say($"Reading {root.TrimEnd('\\')} ... {Math.Round((clock.Elapsed - since).TotalSeconds).ToString(CultureInfo.InvariantCulture)} s\r\nA full disk takes a minute or so; nothing on it is changed.");
                }
                await run;
                if (IsDisposed) return;
                if (reader.Error.Length == 0) top.AddDrive(reader.Root);
                if (SpaceDrives.Missed(root, reader.Error, reader.Unread, stop.IsCancellationRequested ? 0 : used - reader.Root.Size, Pc.IsAdmin) is { Length: > 0 } missed) notes.Add(missed);
            }
            if (stop.IsCancellationRequested) notes.Insert(0, "Stopped before all was read: the sizes here are only a part.");
        }
        if (IsDisposed) return;
        seconds = clock.Elapsed.TotalSeconds;
        Done = true;
        stopButton.Visible = false;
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
                case "colour": colour.PerformClick(); break;
                case "find": findBox.Text = value; find.PerformClick(); break;
                case "kind": ShowKind(value); break;
                // Not Save list: it asks where.
                case "press" when bar.Controls.OfType<RoundButton>().FirstOrDefault(b => b.Text == value) is { } b && b != save && test: b.PerformClick(); break;
            }
        }
        await Task.Delay(100);
    }
}
