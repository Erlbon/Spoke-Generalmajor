using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Generalmajor.Engine;
using Microsoft.Win32;

namespace Generalmajor.App;

/// <summary>
/// Disk Generalmajor's About page: an entry in a dictionary, then quiet lines, as every Spoke has it (Spoke-Sincere's
/// docs\SPOKE-TEMPLATE.md). The rest of the program keeps Ianitor's look.
/// </summary>
internal sealed class AboutPanel : Panel
{
    private readonly ToolTip tip = new();
    private readonly Label status = Make.Label("", dim: true);

    public AboutPanel()
    {
        (Dock, BackColor) = (DockStyle.Fill, Theme.Slate);
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(24, 14, 24, 8), BackColor = Theme.Slate };
        Controls.AddRange(list, new MadeBy(() => Open(Feedback.Erlbon)));
        list.BringToFront();
        void Add(Control c, int below)
        {
            c.Margin = new(0, 0, 0, below);
            list.Controls.Add(c);
        }
        var entry = new AboutEntry("gen·er·al·ma·jor", "noun, from Latin generalis and maior",
            "a general who commands a division of an army.",
            "a program that looks after the disks of a PC: their partitions, room, health, copies and lost files. It changes a disk only after you have confirmed it, and it does not go online.") { Width = 660 };
        Add(entry, 14);

        var send = new RoundButton("Send feedback...", 160, 30, "send");
        tip.SetToolTip(send, "Opens a public page on GitHub, with the version, Windows and the programs beside it filled in.\nNothing is sent until you send it there.");
        send.Click += (_, _) => Open(Feedback.Link(Feedback.About(Pc.IsAdmin, Path.Combine(AppContext.BaseDirectory, "tools"))));
        status.Margin = new(10, 7, 0, 0);
        var row = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Slate, WrapContents = false };
        row.Controls.AddRange(send, status);
        Add(row, 24);

        Add(new LinkText($"Version {Feedback.Version}, built {Feedback.BuildDate}   ·   Apache License 2.0   ·   [Generalmajor on GitHub]   ·   [Roda]", Open,
            ("Generalmajor on GitHub", Feedback.Project), ("Roda", Feedback.Roda)) { MaximumSize = new(660, 0) }, 8);
        Add(new LinkText("Ported from [Ianitor]. Built with [TestDisk and PhotoRec], [RecuperaBit], [Python], [qemu-img], [zstd], [xz], [libewf], [WinDirStat] and [.NET 10], which come with it.", Open,
            ("Ianitor", Feedback.Ianitor),
            ("TestDisk and PhotoRec", "https://www.cgsecurity.org/"),
            ("RecuperaBit", "https://github.com/Lazza/RecuperaBit"),
            ("Python", "https://www.python.org/"),
            ("qemu-img", "https://www.qemu.org/"),
            ("zstd", "https://github.com/facebook/zstd"),
            ("xz", "https://tukaani.org/xz/"),
            ("libewf", "https://github.com/libyal/libewf"),
            ("WinDirStat", "https://windirstat.net/"),
            (".NET 10", "https://dotnet.microsoft.com/")) { MaximumSize = new(660, 0) }, 18);
        list.Resize += (_, _) => entry.Width = Math.Clamp(list.ClientSize.Width - 48, 300, 900);
    }

    private void Open(string page)
    {
        if (ToolForm.OffScreen) return;
        try
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();
            status.Text = "";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            (status.Text, status.ForeColor) = ("No web browser opened. The page is " + (page.Length > 60 ? Feedback.Project : page), Theme.Bad);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tip.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The top of About, as an entry in a dictionary: the word, where it comes from, what it means, and what the program is.</summary>
internal sealed class AboutEntry : Canvas
{
    private const int IconSize = 48, Number = 30, Measure = 600;

    private static readonly Font wordFont = new("Georgia", 28, FontStyle.Bold), originFont = new("Georgia", 11.5f, FontStyle.Italic),
        meaningFont = new("Georgia", 12.5f), numberFont = new("Georgia", 12.5f, FontStyle.Bold);

    private const TextFormatFlags One = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine,
        Many = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

    private readonly string word, origin;
    private readonly string[] meanings;
    private readonly Bitmap icon = WindowIcon.Picture(Theme.IsLight, IconSize);

    /// <param name="word">With a raised dot between its syllables.</param>
    public AboutEntry(string word, string origin, params string[] meanings)
    {
        (this.word, this.origin, this.meanings) = (word, origin, meanings);
        BackColor = Theme.Slate;
        (AccessibleRole, AccessibleName) = (AccessibleRole.StaticText, $"{word.Replace("·", "")}, {origin}. {string.Join(" ", meanings)}");
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Height = Lay(null);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Lay(e.Graphics);
    }

    /// <summary>Draws the entry, or only measures it. Gives its height.</summary>
    private int Lay(Graphics? g)
    {
        var y = 8;
        g?.DrawImage(icon, Width - IconSize, y, IconSize, IconSize);
        int Line(string text, Font font, Color colour, int x, int top, int width, TextFormatFlags flags)
        {
            var h = TextRenderer.MeasureText(text, font, new Size(width, 10000), flags).Height;
            if (g is not null) TextRenderer.DrawText(g, text, font, new Rectangle(x, top, width, h), colour, flags);
            return h;
        }
        y += Line(word, wordFont, Theme.WhiteWarm, 0, y, Width - IconSize - 16, One);
        y += 2 + Line(origin, originFont, Theme.TextDim, 0, y + 2, Width - IconSize - 16, One);
        y += 22;
        for (var i = 0; i < meanings.Length; i++)
        {
            Line($"{i + 1}", numberFont, Theme.WhiteWarm, 0, y, Number, One);
            y += 10 + Line(meanings[i], meaningFont, Theme.Text, Number, y, Math.Clamp(Width - Number, 100, Measure), Many);
        }
        return y;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) icon.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Quiet text with links in it: what stands between [ and ] opens the page of that name.</summary>
internal sealed class LinkText : LinkLabel
{
    public LinkText(string text, Action<string> open, params (string Name, string Page)[] pages)
    {
        (AutoSize, UseMnemonic, BackColor, Font, ForeColor) = (true, false, Color.Transparent, Theme.Ui, Theme.TextDim);
        (LinkColor, VisitedLinkColor, ActiveLinkColor, LinkBehavior) = (Theme.Amber, Theme.Amber, Theme.WhiteWarm, LinkBehavior.HoverUnderline);
        Text = text.Replace("[", "").Replace("]", "");
        Links.Clear();
        for (int at = 0, taken = 0; (at = text.IndexOf('[', at)) >= 0; at++, taken += 2)
        {
            var name = text[(at + 1)..text.IndexOf(']', at)];
            Links.Add(at - taken, name.Length, pages.First(p => p.Name == name).Page);
        }
        LinkClicked += (_, e) => { if (e.Link?.LinkData is string page) open(page); };
    }
}

/// <summary>The bottom row of About, as in Erlbon's other programs: "made by erlbon" on the left, the mark in the corner.</summary>
internal sealed class MadeBy : Canvas
{
    private const int MarkSize = 28;

    // Spoke-Sincere's art\erlbon\erlbon-solid-black.svg, in its 100 x 100 units: one outline.
    private static readonly float[] mark =
    [
        25, 6.7f, 75, 6.7f, 96.5f, 44, 91, 50, 96.5f, 56, 75, 93.3f, 63.5f, 93.3f,
        63.5f, 79.3f, 67, 79.3f, 80, 57, 63.5f, 57, 63.5f, 43, 80, 43, 67, 20.7f,
        56.5f, 20.7f, 56.5f, 93.3f, 43.5f, 93.3f, 43.5f, 20.7f, 33, 20.7f, 20, 43, 36.5f, 43,
        36.5f, 57, 20, 57, 33, 79.3f, 36.5f, 79.3f, 36.5f, 93.3f, 25, 93.3f, 0, 50,
    ];

    private readonly Label text = Make.Label("made by erlbon");

    public MadeBy(Action open)
    {
        (Dock, Height, BackColor, AccessibleName) = (DockStyle.Bottom, 44, Theme.Slate, "Made by erlbon");
        (text.ForeColor, text.Location, text.Cursor) = (Theme.Amber, new(24, 12), Cursors.Hand);
        Controls.Add(text);
        text.Click += (_, _) => open();
        MouseClick += (_, e) => { if (Place.Contains(e.Location)) open(); };
        MouseMove += (_, e) => Cursor = Place.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
    }

    private Rectangle Place => new(Width - 24 - MarkSize, (Height - MarkSize) / 2, MarkSize, MarkSize);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(Theme.Line, 1);
        e.Graphics.DrawLine(line, 0, 0, Width, 0);
        using var path = new GraphicsPath();
        var scale = MarkSize / 100f;
        path.AddPolygon(mark.Chunk(2).Select(p => new PointF(Place.X + p[0] * scale, Place.Y + p[1] * scale)).ToArray());
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // The mark has two forms only: black on light, white on dark.
        e.Graphics.FillPath(Theme.IsLight ? Brushes.Black : Brushes.White, path);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }
}

/// <summary>
/// Disk Generalmajor's icon, dark or light as Windows is set. Windows has two settings: one for programs (the title bar)
/// and one for itself (the taskbar). The file, the Start menu and a pinned button have one fixed icon, the dark one.
/// </summary>
internal sealed class WindowIcon
{
    // The variable lets a test use a key of its own in place of the user's.
    private static readonly string key = Environment.GetEnvironmentVariable("GENERALMAJOR_WINDOWS_COLOURS") is { Length: > 0 } test ? test
        : @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly Icon dark = Load("Generalmajor.ico"), light = Load("Generalmajor-light.ico");

    private (bool Programs, bool Taskbar)? shown;

    private static Icon Load(string name)
    {
        using var s = typeof(WindowIcon).Assembly.GetManifestResourceStream(name);
        return new(s!);
    }

    /// <summary>One picture of the icon, for a page: that follows the page's own theme.</summary>
    public static Bitmap Picture(bool onLight, int size)
    {
        using var i = new Icon(onLight ? light : dark, size, size);
        return i.ToBitmap();
    }

    /// <summary>Puts the right icons on the window, when they are not there already.</summary>
    public void Follow(Form form, bool again = false)
    {
        var now = (Programs: IsLight("AppsUseLightTheme", true), Taskbar: IsLight("SystemUsesLightTheme", false));
        if (!form.IsHandleCreated || now == shown && !again) return;
        shown = now;
        form.Icon = now.Programs ? light : dark;
        // Form.Icon sets both; the large one, which the taskbar uses, goes by Windows' other setting.
        SendMessage(form.Handle, WmSetIcon, IconBig, (now.Taskbar ? light : dark).Handle);
    }

    private static bool IsLight(string name, bool otherwise)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue(name) is int v ? v != 0 : otherwise;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return otherwise; }
    }

    private const int WmSetIcon = 0x80;
    private const nint IconBig = 1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint w, nint l);
}
