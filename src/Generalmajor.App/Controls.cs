using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>Drawing that keeps thin lines sharp at every scale.</summary>
internal static class Paint
{
    public static void Fill(this DrawingContext g, Brush brush, Rect r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        g.PushGuidelineSet(new([r.Left, r.Right], [r.Top, r.Bottom]));
        g.DrawRectangle(brush, null, r);
        g.Pop();
    }

    public static void Frame(this DrawingContext g, Brush brush, Rect r, double thick = 1)
    {
        g.Fill(brush, new(r.X, r.Y, r.Width, thick));
        g.Fill(brush, new(r.X, r.Bottom - thick, r.Width, thick));
        g.Fill(brush, new(r.X, r.Y, thick, r.Height));
        g.Fill(brush, new(r.Right - thick, r.Y, thick, r.Height));
    }

    public static FormattedText Words(string text, Face font, Brush brush, Visual on, double width = 0, bool wrap = false, TextAlignment align = TextAlignment.Left)
    {
        var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(font.Family, FontStyles.Normal, font.Weight, FontStretches.Normal), font.Size, brush,
            VisualTreeHelper.GetDpi(on).PixelsPerDip);
        if (width <= 0) return t;
        (t.MaxTextWidth, t.TextAlignment) = (width, align);
        if (!wrap) (t.MaxLineCount, t.Trimming) = (1, TextTrimming.CharacterEllipsis);
        return t;
    }

    /// <summary>In the middle of the field's height: one line, or with <paramref name="wrap"/> as many as it takes.</summary>
    public static void Write(this DrawingContext g, string text, Face font, Rect r, Brush brush, Visual on, TextAlignment align = TextAlignment.Left, bool wrap = false)
    {
        if (text.Length == 0 || r.Width <= 0) return;
        var t = Words(text, font, brush, on, r.Width, wrap, align);
        g.DrawText(t, new(r.X, r.Y + (r.Height - t.Height) / 2));
    }
}

/// <summary>One of Roda's buttons, with a small picture before its words.</summary>
internal sealed class LookButton : Button
{
    private readonly TextBlock words = new() { VerticalAlignment = VerticalAlignment.Center };

    /// <param name="iconColour">Null: amber.</param>
    public LookButton(string text, string icon = "", Action? click = null, Brush? iconColour = null, Face? font = null)
    {
        words.Text = text;
        (font ?? Theme.Ui).On(words);
        words.ClearValue(TextBlock.FontWeightProperty); // the button's own style sets it
        var inside = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon.Length > 0)
        {
            var picture = Icons.Picture(icon, iconColour, 16);
            picture.Margin = new(0, 0, 8, 0);
            inside.Children.Add(picture);
        }
        inside.Children.Add(words);
        (Content, MinHeight, Margin) = (inside, 32, new(0, 4, 10, 4));
        SetResourceReference(StyleProperty, "RodaButton");
        ToolTipService.SetShowOnDisabled(this, true);
        if (click is not null) Click += (_, _) => click();
    }

    public string Text { get => words.Text; set => words.Text = value; }

    /// <summary>The one to press now.</summary>
    public bool Hot { set => SetResourceReference(StyleProperty, value ? "RodaButtonHot" : "RodaButton"); }

    /// <summary>One of a set of views, flat until it is <see cref="Chosen"/>.</summary>
    public bool View { set => SetResourceReference(StyleProperty, value ? "RodaSegment" : "RodaButton"); }

    public bool Chosen
    {
        set
        {
            Tag = value ? "sel" : null;
            FontWeight = value ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    public Brush Edge { set => BorderBrush = value; }

    /// <summary>What it does cannot be undone, and it can be pressed now: red words and a red edge.</summary>
    public bool Danger
    {
        set
        {
            if (value) (Foreground, BorderBrush) = (Theme.Bad, Theme.Bad);
            else { ClearValue(ForegroundProperty); ClearValue(BorderBrushProperty); }
        }
    }

    /// <summary>Filled in the theme's red: a button that stops something must be found at a glance.</summary>
    public bool Loud
    {
        set
        {
            Resources.Clear();
            if (!value) { ClearValue(ForegroundProperty); ClearValue(FontWeightProperty); return; }
            // Under the pointer and pressed it stays red, a little lighter and darker.
            foreach (var (key, more) in new[] { ("RodaBarRise", 0f), ("MenuHeaderButtonRaised", 0.05f), ("MenuHeaderButtonSunken", -0.05f) })
                Resources[key] = Palette.Plain(Color.Add(Theme.Bad.Color, Color.FromScRgb(0, more, more, more)));
            (Foreground, FontWeight) = (Theme.IsLight ? Brushes.White : Theme.SlateDark, FontWeights.SemiBold);
        }
    }

    /// <summary>As a click, when it can be pressed.</summary>
    public void Press() { if (IsEnabled) OnClick(); }
}

/// <summary>An icon beside its words, which wrap.</summary>
internal sealed class Row : DockPanel
{
    public TextBlock Words { get; }

    /// <param name="iconColour">Null: as the text, or amber.</param>
    public Row(string icon, string text, Brush? colour = null, Brush? iconColour = null, bool bold = false, double indent = 0)
    {
        Margin = new(indent, 3, 0, 3);
        UIElement picture = icon.Length > 0 ? Icons.Picture(icon, iconColour ?? colour) : new Border { Width = 18 };
        ((FrameworkElement)picture).VerticalAlignment = VerticalAlignment.Top;
        Children.Add(picture);
        Words = Make.Label(text, font: bold ? Theme.UiBold : Theme.Ui, colour: colour);
        Words.Margin = new(8, 0, 0, 0);
        Children.Add(Words);
    }

    public string Said { get => Words.Text; set => Words.Text = value; }
}

/// <summary>A box with cut corners and a coloured left edge.</summary>
internal class EdgeBox : DecoBorder
{
    private readonly Rectangle edge = new() { HorizontalAlignment = HorizontalAlignment.Left };

    public StackPanel Items { get; } = new();

    public EdgeBox(Brush edge, double width = 3)
    {
        Items.Margin = new(16, 9, 14, 11);
        (CornerRadius, ClipContent, Background, Margin) = (new(6), true, Theme.SlateRise, new(0, 0, 0, 10));
        Child = new Grid { Children = { this.edge, Items } };
        Edge(edge, width);
    }

    /// <summary>Its left edge, and round it a thin line or, with <paramref name="round"/>, a thick one in the same colour.</summary>
    public void Edge(Brush brush, double width, bool round = false)
    {
        (edge.Fill, edge.Width) = (brush, width);
        // The padding keeps the content where it is.
        (BorderBrush, BorderThickness, Padding) = (round ? brush : Theme.Line, new(round ? 2 : 1), new(round ? 0 : 1));
    }

    public T Add<T>(T e) where T : UIElement
    {
        Items.Children.Add(e);
        return e;
    }

    public WrapPanel Buttons(params UIElement[] all)
    {
        var f = Add(Make.Flow(all));
        f.Margin = new(0, 4, 0, 0);
        return f;
    }

    /// <summary>The whole box acts as a button.</summary>
    protected void Clicks(Action click, string name)
    {
        // After the click: the list may be built again.
        void Later() => Dispatcher.BeginInvoke(click);
        Cursor = Cursors.Hand;
        AutomationProperties.SetName(this, name);
        MouseLeftButtonUp += (_, e) => { if (!e.Handled) Later(); };
    }
}

/// <summary>One step of a page: a title, and what belongs to it.</summary>
internal sealed class Card : EdgeBox
{
    /// <param name="off">The step is not there yet.</param>
    public Card(string icon, string title, bool off = false) : base(off ? Theme.Line : Theme.Amber)
    {
        var h = Add(new Row(icon, title, off ? Theme.TextDim : Theme.WhiteWarm, off ? Theme.TextDim : Theme.Amber, bold: true));
        AutomationProperties.SetHeadingLevel(h.Words, AutomationHeadingLevel.Level2);
    }
}

/// <summary>A disk's picture that its card draws.</summary>
internal class Drawn(double height, Action<DrawingContext, Drawn> paint) : FrameworkElement
{
    protected override Size MeasureOverride(Size room) => new(0, height);

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRectangle(Theme.SlateDark, null, new(RenderSize));
        paint(g, this);
    }
}

/// <summary>How far a job is. Nothing counted yet: a block that moves, so that something is seen to happen.</summary>
internal sealed class Bar : FrameworkElement
{
    private double part;
    private int tick;

    public Bar(double part = 0) => (this.part, Height, Margin, HorizontalAlignment) = (part, 12, new(26, 6, 0, 6), HorizontalAlignment.Left);

    protected override Size MeasureOverride(Size room) => new(Math.Min(room.Width, 620), 12);

    /// <summary>From 0 to 1; below 0 when it is not known.</summary>
    public void Show(double now)
    {
        part = now;
        tick++;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext g)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        g.Fill(Theme.SlateDark, new(0, 0, w, h));
        g.PushClip(new RectangleGeometry(new(0, 0, w, h)));
        var block = w / 5;
        g.Fill(Theme.Amber, part < 0 ? new(tick * (w / 12) % (w + block) - block, 0, block, h) : new(0, 0, w * Math.Min(1, part), h));
        g.Pop();
    }
}

internal static class Make
{
    public static TextBlock Label(string text, bool dim = false, Face? font = null, Brush? colour = null)
    {
        var l = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = colour ?? (dim ? Theme.TextDim : Theme.Text) };
        (font ?? Theme.Ui).On(l);
        return l;
    }

    public static TextBlock Heading(string text) => Label(text, font: Theme.UiBold, colour: Theme.WhiteWarm);

    public static TextBlock Header(string text)
    {
        var l = Label(text, font: Theme.Head, colour: Theme.Amber);
        AutomationProperties.SetHeadingLevel(l, AutomationHeadingLevel.Level1);
        return l;
    }

    public static TextBlock Credit(string text) => Label(text, dim: true, font: Theme.Credit);

    public static T At<T>(this T e, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        e.Margin = new(left, top, right, bottom);
        return e;
    }

    public static TextBox Input(string text, double width)
    {
        var b = new TextBox { Text = text, Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        Theme.Ui.On(b);
        return b;
    }

    public static CheckBox Tick(string text, bool on, Action<bool> changed, bool bold = false, Brush? colour = null)
    {
        var b = new CheckBox { Content = Label(text, font: bold ? Theme.UiBold : Theme.Ui, colour: colour), IsChecked = on };
        AutomationProperties.SetName(b, text);
        b.Checked += (_, _) => changed(true);
        b.Unchecked += (_, _) => changed(false);
        return b;
    }

    public static LookButton Button(string text, string icon, Action click, Brush? iconColour = null, bool on = true) => new(text, icon, click, iconColour) { IsEnabled = on };

    public static WrapPanel Flow(params UIElement[] inside)
    {
        var f = new WrapPanel();
        foreach (var i in inside) f.Children.Add(i);
        return f;
    }

    /// <summary>The words on the left and the rest on the right.</summary>
    public static DockPanel Beside(UIElement left, FrameworkElement right)
    {
        DockPanel.SetDock(right, Dock.Right);
        right.VerticalAlignment = VerticalAlignment.Top;
        return new() { Children = { right, left } };
    }

    /// <summary>A page that scrolls.</summary>
    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, Background = Theme.Slate, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>Scrolls to it, once it is laid out.</summary>
    public static void IntoView(this FrameworkElement e) => e.Dispatcher.BeginInvoke(e.BringIntoView, DispatcherPriority.Loaded);

    /// <summary>Everything of one kind that is somewhere inside.</summary>
    public static IEnumerable<T> All<T>(this DependencyObject inside) => LogicalTreeHelper.GetChildren(inside).OfType<DependencyObject>().SelectMany(x => x is T t ? x.All<T>().Prepend(t) : x.All<T>());

    public static void Show(this UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
}
