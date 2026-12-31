using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Generalmajor.Engine;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>What one card shows and does.</summary>
internal sealed class CardOptions
{
    /// <summary>Default: "Disk N   model   size".</summary>
    public string Title = "", KindLine = "", Badge = "";

    public bool IdLine = true;

    /// <summary>The tool's own dim lines, its amber ones and its red ones.</summary>
    public IReadOnlyList<string> Lines = [], Warn = [], Danger = [];

    /// <summary>Why it cannot be used: the card is greyed.</summary>
    public string Why = "";

    public string WindowsLine = "";
    public bool Chosen;
    public SolidColorBrush? Accent;
    public IReadOnlyList<LookButton> Buttons = [];

    /// <summary>The tool's own strip instead of the bar.</summary>
    public FrameworkElement? Strip;

    /// <summary>Drawn over the bar.</summary>
    public Action<DrawingContext, Drawn>? StripPaint;

    public Func<Partition, string>? PartText;

    /// <summary>A click on a card that can be used.</summary>
    public Action? Click;
}

/// <summary>A disk, a volume or an image, as every disk tool shows it.</summary>
internal sealed class DiskCard : EdgeBox
{
    private readonly SolidColorBrush accent;
    private readonly bool off;
    private bool chosen;

    public Disk Disk { get; } = new();

    /// <summary>The bar with the partitions.</summary>
    public FrameworkElement? Strip { get; }

    public bool Chosen
    {
        get => chosen;
        set
        {
            chosen = value;
            Background = value ? ChosenBack(accent) : Theme.SlateRise;
            if (value) Edge(accent, 6, round: true);
            else if (off) Edge(Theme.Bad, 5);
            else Edge(Theme.Line, 3);
        }
    }

    private static SolidColorBrush ChosenBack(SolidColorBrush accent) => Theme.IsLight && accent == Theme.Amber ? Theme.SlateSel : Theme.Mix(Theme.SlateRise, accent, Theme.IsLight ? 0.25 : 0.22);

    private DiskCard(string badge, string title, SolidColorBrush accent, bool off) : base(Theme.Line)
    {
        (this.accent, this.off) = (accent, off);
        var picture = Icons.Badge(badge, off ? Theme.TextFaint : accent);
        DockPanel.SetDock(picture, Dock.Left);
        Add(new DockPanel { Children = { picture, Make.Label(title, font: Theme.UiBold, colour: off ? Theme.TextOff : Theme.Text).At(10, 0, 0, 0) } });
    }

    /// <summary>A volume or an image.</summary>
    public DiskCard(string badge, string title, string lines, SolidColorBrush accent, bool chosen, Action click) : this(badge, title, accent, false)
    {
        Add(Make.Label(lines, dim: true).At(62, 2, 0, 0));
        Chosen = chosen;
        Clicks(click, title);
    }

    public DiskCard(Disk disk, CardOptions o) : this(o.Badge.Length > 0 ? o.Badge : disk.Kind.Badge, o.Title.Length > 0 ? o.Title : $"Disk {disk.Number}   {disk.Model}   {Words.Size(disk.Size)}", o.Accent ?? Theme.Amber, o.Why.Length > 0)
    {
        Disk = disk;
        Add(Make.Label(o.KindLine.Length > 0 ? o.KindLine : disk.Kind.Label, dim: true).At(62, 2, 0, 6));

        if (o.Strip is not null) Strip = o.Strip;
        else
        {
            Strip = new Drawn(28, (g, on) => { StripPaint(g, on, disk, off, o.PartText); o.StripPaint?.Invoke(g, on); });
            Tips(Strip, x => StripTip(Strip.ActualWidth, disk, x, o.PartText));
        }
        Add(Strip).Margin = new(0, 0, 0, 6);

        var dim = o.Lines.Where(x => x.Length > 0).ToList();
        if (o.IdLine) dim.Insert(0, disk.IdLine);
        if (dim.Count > 0) Add(Make.Label(string.Join("\r\n", dim), dim: true).At(0, 0, 0, 2));
        if (o.WindowsLine.Length > 0) Add(Make.Label(o.WindowsLine, colour: off ? Theme.TextOff : Theme.Text).At(0, 0, 0, 2));
        foreach (var line in o.Warn.Where(x => x.Length > 0)) Add(new Row("warn", line, Theme.Warn));
        foreach (var line in o.Danger.Where(x => x.Length > 0)) Add(new Row("warn", line, Theme.Bad));
        if (off && o.Why.Length > 0) Add(Make.Label(o.Why, colour: Theme.Bad));
        if (o.Buttons.Count > 0) Buttons([.. o.Buttons]);
        Chosen = o.Chosen;
        if (!off && o.Click is not null) Clicks(o.Click, $"Disk {disk.Number}, {disk.Model}, {Words.Size(disk.Size)}");
    }

    /// <summary>A tip that goes by where the pointer is.</summary>
    public static void Tips(FrameworkElement on, Func<double, string> tip)
    {
        var said = "";
        ToolTipService.SetInitialShowDelay(on, 250);
        on.MouseMove += (_, e) =>
        {
            var now = tip(e.GetPosition(on).X);
            if (now == said) return;
            said = now;
            on.ToolTip = now.Length > 0 ? now : null;
        };
    }

    /// <summary>One colour for each kind of partition, in every tool.</summary>
    public static SolidColorBrush PartColour(Partition p) => p.Type.StartsWith("System", StringComparison.OrdinalIgnoreCase) || p.Type.Contains("EFI", StringComparison.OrdinalIgnoreCase) ? Theme.Info
        : p.Type.StartsWith("Reserved", StringComparison.OrdinalIgnoreCase) || p.Type.Contains("MSR", StringComparison.OrdinalIgnoreCase) ? Theme.TextDim
        : p.Type.StartsWith("Recovery", StringComparison.OrdinalIgnoreCase) ? Theme.Gold
        : p.FileSystem == "NTFS" ? Theme.Amber : Theme.DataOther;

    private static string PartText(Partition p)
    {
        var size = Words.Size(p.Size) + (p.FreeText.Length > 0 ? ", " + p.FreeText : "");
        var fs = p.FileSystem.Length > 0 ? p.FileSystem : p.Id?.Name ?? "";
        var t = string.Join(' ', new[] { p.Letter.Length > 0 ? p.Letter + ":" : "", p.Label.Trim(), fs }.Where(x => x.Length > 0));
        return (t.Length > 0 ? t : p.Type) + "  " + size;
    }

    private static string SegmentText(long size, Partition? p, Func<Partition, string>? text) => p is null ? "free " + Words.Size(size) : (text ?? PartText)(p);

    private static void StripPaint(DrawingContext g, Drawn on, Disk disk, bool off, Func<Partition, string>? partText)
    {
        var (w, h) = (on.ActualWidth, on.ActualHeight);
        if (disk.Size <= 0) return;
        var scale = w / disk.Size;
        if (disk.Partitions.Count == 0) g.Write(RodaLanguage.Text("Empty"), Theme.Credit, new(6, 0, Math.Max(0, w - 12), h), Theme.TextDim, on);
        foreach (var (offset, size, p) in disk.Segments())
        {
            var (x, pw) = (Math.Round(offset * scale), Math.Max(2, Math.Round(size * scale)));
            if (p is not null)
            {
                var colour = off ? Theme.TextFaint : PartColour(p);
                g.Fill(Theme.Clear(colour, 70), new(x, 0, pw, h));
                g.Frame(colour, new(x, 0, pw, h));
            }
            if (pw > 50) g.Write(RodaLanguage.Text(SegmentText(size, p, partText)), Theme.Credit, new(x + 6, 0, pw - 10, h - 6), off ? Theme.TextFaint : p is null ? Theme.TextDim : Theme.Text, on);
        }
    }

    private static string StripTip(double width, Disk disk, double x, Func<Partition, string>? partText)
    {
        if (disk.Size <= 0 || width <= 0) return "";
        var at = x * disk.Size / width;
        var hit = disk.Segments().Where(s => at >= s.Offset && at < s.Offset + s.Size).OrderBy(s => s.Size).ToList();
        return hit.Count == 0 ? "" : SegmentText(hit[0].Size, hit[0].Part, partText);
    }
}

/// <summary>The list of cards, with the one "Cannot be used:" list and the folded mode.</summary>
internal static class DiskList
{
    /// <param name="fold">1425A: only this disk, and "Change disk..." for the rest; -1 for all.</param>
    public static void Add(StackPanel list, IReadOnlyList<(Disk Disk, string Why)> items, Func<Disk, string, UIElement> card, string empty = "", int fold = -1, Action? unfold = null, string line = "", bool lineBad = false,
        Func<Disk, string, string>? offText = null)
    {
        if (line.Length > 0) list.Children.Add(Make.Label(line, colour: lineBad ? Theme.Bad : Theme.TextDim).At(4, 2, 4, 8));
        var usable = items.Where(i => i.Why.Length == 0).ToList();
        var off = items.Where(i => i.Why.Length > 0).ToList();
        var folded = fold >= 0 && usable.Concat(off).Any(i => i.Disk.Number == fold);
        if (folded) usable = [usable.Concat(off).First(i => i.Disk.Number == fold)];
        if (usable.Count == 0 && empty.Length > 0) list.Children.Add(Make.Label(empty, dim: true).At(4, 4, 4, 8));
        foreach (var (disk, why) in usable) list.Children.Add(card(disk, why));
        if (folded)
        {
            var b = new LookButton("Change disk...", "change") { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 10) };
            b.Click += (_, _) => { if (unfold is not null) b.Dispatcher.BeginInvoke(unfold); };
            list.Children.Add(b);
        }
        else if (off.Count > 0) list.Children.Add(Off(off, offText));
    }

    private static StackPanel Off(List<(Disk Disk, string Why)> off, Func<Disk, string, string>? offText)
    {
        var box = new StackPanel { Margin = new(4, 2, 4, 10) };
        box.Children.Add(Make.Label("Cannot be used:", dim: true).At(0, 0, 0, 4));
        foreach (var (d, reason) in off)
        {
            box.Children.Add(Make.Label(offText is null ? $"Disk {d.Number}  {d.Model} ({Words.Size(d.Size)})" : offText(d, reason)));
            if (offText is null)
                box.Children.Add(new Row(reason.StartsWith("In use:", StringComparison.Ordinal) || reason.Contains(" is wiping this disk") ? "warn" : "", reason, Theme.TextOff, Theme.Warn) { Margin = new(0) });
            ((FrameworkElement)box.Children[^1]).Margin = new(0, 0, 0, 7);
        }
        return box;
    }
}
