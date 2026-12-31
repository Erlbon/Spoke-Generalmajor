using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Generalmajor.App;

/// <summary>
/// The program's icon, dark or light as Windows is set. Windows has two settings: one for programs (the title bar) and
/// one for itself (the taskbar). The file, the Start menu and a pinned button have one fixed icon, the dark one.
/// </summary>
internal sealed class WindowIcon
{
    // The variable lets a test use a key of its own in place of the user's.
    private static readonly string key = Environment.GetEnvironmentVariable("GENERALMAJOR_WINDOWS_COLOURS") is { Length: > 0 } test ? test
        : @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly byte[] dark = Load("Generalmajor.ico"), light = Load("Generalmajor-light.ico");
    private static readonly Lazy<nint> darkBig = new(() => Handle(dark)), lightBig = new(() => Handle(light));

    private (bool Programs, bool Taskbar)? shown;

    private static byte[] Load(string name)
    {
        using var s = typeof(WindowIcon).Assembly.GetManifestResourceStream(name)!;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>One picture of the icon, for a page: that follows the page's own theme.</summary>
    public static ImageSource Picture(bool onLight, double size) =>
        new IconBitmapDecoder(new MemoryStream(onLight ? light : dark), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderBy(f => f.PixelWidth).First(f => f.PixelWidth >= size);

    /// <summary>Puts the right icons on the window, when they are not there already.</summary>
    public void Follow(Window window)
    {
        var now = (Programs: ProgramsAreLight, Taskbar: IsLight("SystemUsesLightTheme", false));
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || now == shown) return;
        shown = now;
        window.Icon = BitmapFrame.Create(new MemoryStream(now.Programs ? light : dark));
        // Window.Icon sets both; the large one, which the taskbar uses, goes by Windows' other setting.
        SendMessage(handle, WmSetIcon, IconBig, (now.Taskbar ? lightBig : darkBig).Value);
    }

    /// <summary>The icon at the taskbar's size, as a handle that Windows keeps for as long as the program runs.</summary>
    private static nint Handle(byte[] ico)
    {
        var want = GetSystemMetrics(SmCxIcon);
        var sizes = Enumerable.Range(0, BitConverter.ToUInt16(ico, 4)).Select(n => 6 + 16 * n)
            .Select(at => (Size: ico[at] == 0 ? 256 : ico[at], Length: BitConverter.ToInt32(ico, at + 8), At: BitConverter.ToInt32(ico, at + 12))).OrderBy(e => e.Size).ToList();
        var best = sizes.Find(e => e.Size >= want) is { Length: > 0 } found ? found : sizes[^1];
        return CreateIconFromResourceEx(ico[best.At..(best.At + best.Length)], best.Length, true, 0x00030000, want, want, 0);
    }

    public static bool ProgramsAreLight => IsLight("AppsUseLightTheme", true);

    private static bool IsLight(string name, bool otherwise)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue(name) is int v ? v != 0 : otherwise;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return otherwise; }
    }

    private const int WmSetIcon = 0x80, SmCxIcon = 11;
    private const nint IconBig = 1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint w, nint l);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern nint CreateIconFromResourceEx(byte[] bits, int length, bool icon, int version, int cx, int cy, int flags);
}
