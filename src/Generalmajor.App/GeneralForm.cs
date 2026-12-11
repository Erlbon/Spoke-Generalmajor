using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Disk Generalmajor: its pages, and About.</summary>
internal sealed class GeneralForm : ToolForm
{
    private readonly Launch launch;
    private readonly Dictionary<string, RoundButton> tabs = [];
    private readonly Dictionary<string, Control> pages = [];
    private readonly System.Windows.Forms.Timer themeTimer = new() { Interval = 2000 }, iconTimer = new() { Interval = 1000 };
    private readonly WindowIcon icon = new();
    private string current;

    public DisksPanel Disks { get; private set; } = null!;

    public GeneralForm(Launch launch) : base("Disk Generalmajor", 760, Math.Max(600, Math.Min(960, (Screen.PrimaryScreen?.WorkingArea.Height ?? 1040) - 56)))
    {
        this.launch = launch;
        current = launch.Tab is "Health" or "About" ? launch.Tab : "Disks";
        MinimumSize = new(640, 480);
        Build(launch.Disk, launch.Key);
        // Roda's theme picked anew: the same pages in its colours.
        themeTimer.Tick += (_, _) =>
        {
            if (Disks.Busy || Disks.Checking || !CanFocus || !Theme.Changed()) return;
            var (disk, part) = Disks.Selected;
            foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
            (BackColor, ForeColor) = (Theme.Slate, Theme.Text);
            Build(-1, "");
            Disks.Choose(disk, part);
        };
        // The icon follows Windows' light or dark setting, within a second.
        HandleCreated += (_, _) => icon.Follow(this, again: true);
        iconTimer.Tick += (_, _) => icon.Follow(this);
        if (!OffScreen) (themeTimer.Enabled, iconTimer.Enabled) = (true, true);
        FormClosing += (_, e) =>
        {
            if (!Disks.Busy) return;
            e.Cancel = true;
            Disks.Say("The change is still running. Wait until it has finished.", false);
        };
        FormClosed += (_, _) =>
        {
            themeTimer.Dispose();
            iconTimer.Dispose();
        };
    }

    private void Build(int disk, string key)
    {
        var strip = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Theme.SlateDark };
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Slate };
        Controls.AddRange(strip, content);
        content.BringToFront();
        Disks = new(this, launch.Storage, disk, key, launch.From);
        (pages["Disks"], pages["Health"], pages["About"]) = (Disks, new HealthPanel(this, launch.Storage), new AboutPanel());
        content.Controls.AddRange(pages["Disks"], pages["Health"], pages["About"]);
        foreach (var (name, text, x) in new[] { ("Disks", "Disks", 12), ("Health", "Disk health", 148), ("About", "About", 284) })
        {
            var b = new RoundButton(text, 130, 32) { Location = new(x, 6), Edge = null };
            b.Click += (_, _) => ShowPage(name);
            strip.Controls.Add(tabs[name] = b);
        }
        ShowPage(current);
    }

    public void ShowPage(string name)
    {
        current = name;
        foreach (var (k, p) in pages) p.Visible = k == name;
        pages[name].BringToFront();
        foreach (var (k, b) in tabs) (b.BackColor, b.ForeColor, b.Font) = k == name ? (Theme.SlateSel, Theme.Amber, Theme.UiBold) : (Theme.SlateRise, Theme.Text, Theme.Ui);
    }
}

/// <summary>The Disk health page (SMART).</summary>
internal sealed class HealthPanel : Panel
{
    private const string NeedsAdmin = "Temperature, hours of use and wear can be read only in IanitorPE, or in a window started as administrator.";
    private readonly FlowLayoutPanel list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(14, 2, 4, 4), BackColor = Theme.Slate };
    private readonly Label status = Make.Label("", dim: true);
    private readonly IStorage storage;

    public HealthPanel(Form owner, IStorage storage)
    {
        this.storage = storage;
        (Dock, BackColor, Size) = (DockStyle.Fill, Theme.Slate, new(760, 600));
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 76, BackColor = Theme.Slate };
        (status.MaximumSize, status.Location) = (new(700, 0), new(22, 6));
        var credit = Make.Credit("Health data comes from Windows itself (the Storage API). Nothing is changed.");
        (credit.MaximumSize, credit.Location) = (new(710, 0), new(22, 34));
        bottom.Controls.AddRange(status, credit);

        var top = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Theme.Slate };
        var header = Make.Header("Disk health (SMART)");
        header.Location = new(20, 14);
        var sub = Make.Label("Disk condition. " + NeedsAdmin, dim: true);
        (sub.MaximumSize, sub.Location) = (new(710, 0), new(22, 44));
        // On the top bar itself: beside it, as in Ianitor, they were hidden behind it.
        var refresh = new RoundButton("Refresh", 100, 28, "recover") { Location = new(500, 14), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var save = new RoundButton("Save report...", 130, 28, "save") { Location = new(608, 14), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        top.Width = 760;
        top.Controls.AddRange(header, sub, refresh, save);
        Controls.AddRange(bottom, top, list);
        list.BringToFront();

        refresh.Click += (_, _) => { Show(storage.Health()); (status.Text, status.ForeColor) = ($"Read again at {DateTime.Now:HH:mm}.", Theme.TextDim); };
        save.Click += (_, _) =>
        {
            if (Ask.SaveAs(owner, "Save disk health report", "disk-health.txt") is not { } file) return;
            try { File.WriteAllText(file, Report.Health(storage.Health())); (status.Text, status.ForeColor) = ("Saved to " + file, Theme.Good); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (status.Text, status.ForeColor) = ("Could not save the report. Pick another folder, or another drive.", Theme.Bad); }
        };
        Show(storage.Health());
    }

    private void Show(IReadOnlyList<DiskHealth> disks)
    {
        list.SuspendLayout();
        Make.Clear(list.Controls);
        if (disks.Count == 0) list.Controls.Add(Make.Label("No disks found.", dim: true));
        foreach (var h in disks)
        {
            var card = Make.Card(664, 120);
            var title = Make.Label($"Disk {h.Number}   {(h.Name.Length > 0 ? h.Name : "Disk " + h.Number)}   {Report.HealthSize(h.Size)}   {h.Bus}", heading: true);
            (title.ForeColor, title.Location) = (Theme.Amber, new(14, 8));
            var state = Make.Label(h.Health, heading: true);
            (state.ForeColor, state.Location) = (h.Health switch { "Healthy" => Theme.Good, "Warning" => Theme.Warn, "Unhealthy" => Theme.Bad, _ => Theme.TextDim }, new(540, 8));
            card.Controls.AddRange(title, state);
            var y = 34;
            if (h.CountersOk)
            {
                var rows = new List<(string Text, Color Colour)>();
                if (h.Temp is { } t) rows.Add(($"Temperature:   {t} C", t >= 70 ? Theme.Bad : t >= 55 ? Theme.Warn : Theme.Text));
                if (h.PowerOnHours is { } p) rows.Add(($"Power on:      {Report.Hours(p)}", Theme.Text));
                if (h.Wear is { } w) rows.Add(($"Life used:     {w} %", w >= 90 ? Theme.Bad : w >= 70 ? Theme.Warn : Theme.Text));
                if (h.ReadErrors is { } r) rows.Add(($"Uncorrected errors (r/w): {r} / {h.WriteErrors}", r + (h.WriteErrors ?? 0) > 0 ? Theme.Bad : Theme.Good));
                foreach (var (text, colour) in rows)
                {
                    var l = Make.Label(text, mono: true);
                    (l.Font, l.ForeColor, l.Location) = (new("Consolas", 10), colour, new(16, y));
                    card.Controls.Add(l);
                    y += 19;
                }
            }
            else
            {
                var l = Make.Label(NeedsAdmin, dim: true);
                (l.MaximumSize, l.Location) = (new(630, 0), new(16, y));
                card.Controls.Add(l);
                y += l.PreferredSize.Height + 4;
            }
            card.Height = y + 10;
            list.Controls.Add(card);
        }
        list.ResumeLayout();
    }
}
