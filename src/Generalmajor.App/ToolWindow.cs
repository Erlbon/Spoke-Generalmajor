using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Generalmajor.App;

/// <summary>Every window of the program.</summary>
internal class ToolWindow : Window
{
    /// <summary>Set while pictures are drawn: every window then opens far off screen and out of the taskbar.</summary>
    public static bool OffScreen { get; set; }

    private readonly DockPanel all = new();
    private readonly TextBlock errorText = Make.Label("", colour: Brushes.White);
    private readonly Border errorBar = new() { Background = Theme.Bad, Padding = new(10, 6, 10, 6), Cursor = Cursors.Hand };
    private bool ends;

    public ToolWindow(string title, double width, double height, string icon = "Generalmajor")
    {
        var room = SystemParameters.WorkArea;
        (Title, Width, Height, MinWidth, MinHeight) = (title, Math.Min(width + 2, room.Width - 16), Math.Min(height + 40, room.Height - 16), 420, 320);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(StyleProperty, "RodaWindow");
        Theme.Ui.On(this);
        using (var s = typeof(ToolWindow).Assembly.GetManifestResourceStream(icon + ".ico")!) Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        errorBar.Child = errorText;
        errorBar.MouseLeftButtonUp += (_, _) => errorBar.Show(false);
        errorBar.Show(false);
        DockPanel.SetDock(errorBar, Dock.Bottom);
        all.Children.Add(errorBar);
        Content = all;
        Recolour();
        if (OffScreen) (WindowStartupLocation, Left, Top, ShowInTaskbar, ShowActivated) = (WindowStartupLocation.Manual, -20000, -20000, false, false);
    }

    /// <summary>A small fixed dialog, as high as what is in it.</summary>
    public static ToolWindow Dialog(string title, double width, string icon = "Generalmajor")
    {
        var d = new ToolWindow(title, width, 100, icon) { MinHeight = 0, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        if (!OffScreen) d.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        return d;
    }

    /// <summary>What the window shows.</summary>
    protected internal UIElement Body
    {
        set
        {
            if (all.Children.Count > 1) all.Children.RemoveAt(1);
            all.Children.Add(value);
        }
    }

    protected void Recolour() => (Background, all.Background, Foreground) = (Theme.Slate, Theme.Slate, Theme.Text);

    /// <summary>False: the window stays. It asks the user itself, except when Windows is shutting down.</summary>
    protected virtual bool MayClose(bool windowsEnds) => true;

    /// <summary>Windows is shutting down or signing out. False: this window holds it back.</summary>
    public bool WindowsEnds() => ends = MayClose(true);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ends && !MayClose(false)) e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>No question is open over the window.</summary>
    public bool IsFree => IsVisible && IsWindowEnabled(new WindowInteropHelper(this).Handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);

    /// <summary>An error in a click or a timer: logged, and shown in a bar at the window's foot. The window goes on.</summary>
    public void ShowError(Exception e)
    {
        var log = Generalmajor.Engine.Pc.Log("generalmajor-errors.txt", e.ToString());
        errorText.Text = $"Unexpected error: {e.Message}. You can keep working. The details are in {log}. (Click this bar to hide it.)";
        errorBar.Show(true);
    }

    public void SavePicture(string path)
    {
        Settle();
        var picture = new RenderTargetBitmap((int)all.ActualWidth, (int)all.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        picture.Render(all);
        using var file = File.Create(path);
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
    }

    /// <summary>Waits until everything that is shown is laid out.</summary>
    public void Settle() => Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}

/// <summary>A page that scrolls as one, with a bar at the foot for the footnote and Close.</summary>
internal sealed class ScrollPage
{
    private readonly ToolWindow window;
    private readonly DockPanel foot = new() { Margin = new(22, 10, 26, 12) };

    public ScrollViewer Root { get; }

    public StackPanel Items { get; } = new() { Margin = new(20, 14, 20, 4) };

    public ScrollPage(ToolWindow window)
    {
        this.window = window;
        Root = Make.Scroll(Items);
        DockPanel.SetDock(foot, Dock.Bottom);
        window.Body = new DockPanel { Children = { foot, Root } };
    }

    /// <summary>The footnote and Close, with <paramref name="before"/> on the left. What stands between [ and ] runs <paramref name="onLink"/>.</summary>
    public LookButton AddFoot(string credit, Action? onLink = null, UIElement? before = null)
    {
        var close = new LookButton("Close", click: window.Close) { MinWidth = 110, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(24, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        DockPanel.SetDock(close, Dock.Right);
        foot.Children.Add(close);
        if (before is not null) foot.Children.Add(before);
        if (onLink is null) foot.Children.Add(Make.Credit(credit));
        else
        {
            var name = credit[(credit.IndexOf('[') + 1)..credit.IndexOf(']')];
            var l = new LinkText(credit, _ => onLink(), (name, ""));
            Theme.Credit.On(l);
            foot.Children.Add(l);
        }
        return close;
    }

    public T Add<T>(T e) where T : UIElement
    {
        Items.Children.Add(e);
        return e;
    }
}
