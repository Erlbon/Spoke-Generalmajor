using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Disk Generalmajor: its pages, and About.</summary>
internal sealed class GeneralWindow : ToolWindow
{
    private readonly Launch launch;
    private readonly Dictionary<string, LookButton> tabs = [];
    private readonly Dictionary<string, UIElement> pages = [];
    private readonly WindowIcon icon = new();
    private string current;

    public DisksPage Disks { get; private set; } = null!;

    public GeneralWindow(Launch launch) : base("Disk Generalmajor", 760, Math.Clamp(SystemParameters.WorkArea.Height - 56, 600, 960))
    {
        this.launch = launch;
        current = launch.Tab is "Health" or "About" ? launch.Tab : "Disks";
        (MinWidth, MinHeight) = (656, 519);
        Build(launch.Disk, launch.Key);
        SourceInitialized += (_, _) => icon.Follow(this);
        if (OffScreen) return;
        // Roda's theme picked anew: the same pages in its colours.
        var themeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        themeTimer.Tick += (_, _) =>
        {
            if (Disks.Busy || Disks.Checking || !IsFree || !Theme.Changed()) return;
            var (disk, part) = Disks.Selected;
            Disks.StopTimers();
            Recolour();
            Build(-1, "");
            Disks.Choose(disk, part);
        };
        // The icon follows Windows' light or dark setting, within a second.
        var iconTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        iconTimer.Tick += (_, _) => icon.Follow(this);
        themeTimer.Start();
        iconTimer.Start();
        Closed += (_, _) => { themeTimer.Stop(); iconTimer.Stop(); };
    }

    protected override bool MayClose(bool windowsEnds)
    {
        if (!Disks.Busy) return true;
        Disks.Say("The change is still running. Wait until it has finished.", false);
        return false;
    }

    private void Build(int disk, string key)
    {
        Disks = new(this, launch.Storage, disk, key, launch.From);
        (pages["Disks"], pages["Health"], pages["About"]) = (Disks, new HealthPage(this, launch.Storage), new AboutPage());
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 6, 12, 5) };
        foreach (var (name, text) in new[] { ("Disks", "Disks"), ("Health", "Disk health"), ("About", "About") })
            strip.Children.Add(tabs[name] = new LookButton(text, click: () => ShowPage(name)) { View = true, MinWidth = 120, Margin = new(0, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Center });
        var bar = new Border { Child = strip, Background = Theme.SlateDark, BorderBrush = Theme.Line, BorderThickness = new(0, 0, 0, 1), SnapsToDevicePixels = true };
        var content = new Grid();
        foreach (var p in pages.Values) content.Children.Add(p);
        DockPanel.SetDock(bar, Dock.Top);
        Body = new DockPanel { Children = { bar, content } };
        ShowPage(current);
    }

    public void ShowPage(string name)
    {
        current = name;
        foreach (var (k, p) in pages) p.Show(k == name);
        foreach (var (k, b) in tabs) b.Chosen = k == name;
    }
}

/// <summary>The Disk health page (SMART).</summary>
internal sealed class HealthPage : DockPanel
{
    private const string NeedsAdmin = "Temperature, hours of use and wear can be read only in IanitorPE, or in a window started as administrator.";
    private readonly StackPanel list = new() { Margin = new(20, 4, 20, 4) };
    private readonly TextBlock status = Make.Label("", dim: true);

    public HealthPage(Window owner, IStorage storage)
    {
        void Say(string text, Brush colour) => (status.Text, status.Foreground) = (text, colour);
        var refresh = new LookButton("Refresh", "recover", () => { Show(storage.Health()); Say($"Read again at {DateTime.Now:HH:mm}.", Theme.TextDim); });
        var save = new LookButton("Save report...", "save", () =>
        {
            if (Ask.SaveAs(owner, "Save disk health report", "disk-health.txt") is not { } file) return;
            try { File.WriteAllText(file, Report.Health(storage.Health())); Say("Saved to " + file, Theme.Good); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Could not save the report. Pick another folder, or another drive.", Theme.Bad); }
        }) { Margin = new(0, 4, 0, 4) };
        var top = new StackPanel { Margin = new(20, 10, 20, 8) };
        top.Children.Add(Make.Beside(Make.Header("Disk health (SMART)").At(0, 4, 0, 0), Make.Flow(refresh, save)));
        top.Children.Add(Make.Label("Disk condition. " + NeedsAdmin, dim: true));
        SetDock(top, Dock.Top);
        var bottom = new StackPanel { Margin = new(22, 6, 22, 12), Children = { status, Make.Credit("Health data comes from Windows itself (the Storage API). Nothing is changed.").At(0, 6, 0, 0) } };
        SetDock(bottom, Dock.Bottom);
        Children.Add(top);
        Children.Add(bottom);
        Children.Add(Make.Scroll(list));
        Show(storage.Health());
    }

    private void Show(IReadOnlyList<DiskHealth> disks)
    {
        list.Children.Clear();
        if (disks.Count == 0) list.Children.Add(Make.Label("No disks found.", dim: true));
        foreach (var h in disks)
        {
            var card = new EdgeBox(Theme.Amber);
            card.Add(Make.Beside(Make.Label($"Disk {h.Number}   {(h.Name.Length > 0 ? h.Name : "Disk " + h.Number)}   {Report.HealthSize(h.Size)}   {h.Bus}", font: Theme.UiBold, colour: Theme.Amber),
                Make.Label(h.Health, font: Theme.UiBold, colour: h.Health switch { "Healthy" => Theme.Good, "Warning" => Theme.Warn, "Unhealthy" => Theme.Bad, _ => Theme.TextDim }).At(16, 0, 0, 0))).Margin = new(0, 0, 0, 6);
            void Line(string text, Brush colour) => card.Add(Make.Label(text, font: Theme.Mono, colour: colour).At(0, 1, 0, 1));
            if (h.CountersOk)
            {
                if (h.Temp is { } t) Line($"Temperature:   {t} C", t >= 70 ? Theme.Bad : t >= 55 ? Theme.Warn : Theme.Text);
                if (h.PowerOnHours is { } p) Line($"Power on:      {Report.Hours(p)}", Theme.Text);
                if (h.Wear is { } w) Line($"Life used:     {w} %", w >= 90 ? Theme.Bad : w >= 70 ? Theme.Warn : Theme.Text);
                if (h.ReadErrors is { } r) Line($"Uncorrected errors (r/w): {r} / {h.WriteErrors}", r + (h.WriteErrors ?? 0) > 0 ? Theme.Bad : Theme.Good);
            }
            else card.Add(Make.Label(NeedsAdmin, dim: true));
            list.Children.Add(card);
        }
    }
}
