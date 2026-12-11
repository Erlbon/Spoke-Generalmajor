using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace Generalmajor.App;

// Ianitor's look, ported measure for measure from IanitorTheme.ps1, IanitorCommon.ps1 and IanitorDisks.ps1. The design is
// its author's: keep it as it is there, and make anything new in the same way.

internal enum RodaTheme { Dark, Light, Glass, MetalLight, MetalDark }

/// <summary>The theme picked in Roda's settings. Dark and Light are Ianitor's palettes; the others are from Roda's theme files.</summary>
internal static class Theme
{
    // Slate, SlateDark, SlateRise, SlateSel, Line, LineSoft, Amber, AmberDim, Gold, WhiteWarm, Text, TextDim, TextFaint, TextOff, Good, Info, Warn, Bad, other data
    private static readonly Dictionary<RodaTheme, int[]> palettes = new()
    {
        [RodaTheme.Dark] = [0x171C27, 0x121722, 0x1E2535, 0x2A3344, 0x313B4F, 0x4A566E, 0xE8A33D, 0xB8812F, 0xF6C76A, 0xFFF6E2, 0xE6E9EF, 0x8A93A3, 0x5A6678, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xD9776B, 0xA098C8],
        [RodaTheme.Light] = [0xFFFFFF, 0xEEF0F5, 0xF5F6FA, 0xECDFBD, 0xD9DDE7, 0xB9BFCC, 0x8A6410, 0x6F500C, 0x7A580E, 0x12161F, 0x1D2330, 0x636B7D, 0x9AA1B0, 0x9AA1B0, 0x2E7D46, 0x1F6E86, 0x8A6410, 0xB3382C, 0x6A5F9E],
        [RodaTheme.Glass] = [0x1C212C, 0x14171F, 0x262C3A, 0x303848, 0x4A5468, 0x5E6A80, 0xD4A94F, 0xA8863E, 0xE8C878, 0xF4F6FA, 0xF4F6FA, 0xB8C0D0, 0x8A94A8, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xD9776B, 0xA098C8],
        [RodaTheme.MetalLight] = [0xF0F1F3, 0xD9DCE1, 0xE9EBEE, 0xC9D3DF, 0x8E949C, 0x787F88, 0x3C5F86, 0x2E4A6A, 0x34527A, 0x1D2330, 0x1D2330, 0x5A616C, 0x8E949C, 0x8E949C, 0x26703D, 0x1F6E86, 0x7A570C, 0xA83226, 0x6A5F9E],
        [RodaTheme.MetalDark] = [0x2C3036, 0x24282D, 0x3A3F46, 0x4A5058, 0x5D636C, 0x747B85, 0x8FB4DE, 0x6E93BC, 0xB5CFEB, 0xE8EAEE, 0xE8EAEE, 0xA9AFB8, 0x7A828D, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xE58B7F, 0xA098C8],
    };

    private static readonly string settings = Environment.GetEnvironmentVariable("GENERALMAJOR_RODA_SETTINGS") is { Length: > 0 } test ? test
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roda", "settings.json");

    private static DateTime readAt;

    public static RodaTheme Current { get; private set; } = Read() ?? RodaTheme.Dark;

    private static Color C(int i) => Color.FromArgb(unchecked((int)0xFF000000) | palettes[Current][i]);

    public static bool IsLight => Current is RodaTheme.Light or RodaTheme.MetalLight;

    public static Color Slate => C(0);
    public static Color SlateDark => C(1);
    public static Color SlateRise => C(2);
    public static Color SlateSel => C(3);
    public static Color Line => C(4);
    public static Color LineSoft => C(5);
    public static Color Amber => C(6);
    public static Color AmberDim => C(7);
    public static Color Gold => C(8);
    public static Color WhiteWarm => C(9);
    public static Color Text => C(10);
    public static Color TextDim => C(11);
    public static Color TextFaint => C(12);
    public static Color TextOff => C(13);
    public static Color Good => C(14);
    public static Color Info => C(15);
    public static Color Warn => C(16);
    public static Color Bad => C(17);

    /// <summary>A data partition that is not NTFS.</summary>
    public static Color DataOther => C(18);

    public static readonly Font Ui = new("Calibri", 11), UiBold = new("Calibri", 11, FontStyle.Bold), Head = new("Calibri", 16, FontStyle.Bold), Mono = new("Consolas", 11), Credit = new("Calibri", 9);

    /// <summary>True when Roda's theme has changed since the last look.</summary>
    public static bool Changed()
    {
        if (Read() is not { } now || now == Current) return false;
        Current = now;
        return true;
    }

    private static RodaTheme Named(string? saved) => saved?.Trim().ToLowerInvariant() switch
    {
        "light" or "ianitor light" => RodaTheme.Light, "glass" => RodaTheme.Glass, "metal light" => RodaTheme.MetalLight, "metal dark" => RodaTheme.MetalDark, _ => RodaTheme.Dark,
    };

    /// <summary>Null when nothing new can be said.</summary>
    private static RodaTheme? Read()
    {
        if (Environment.GetEnvironmentVariable("IANITOR_THEME") is { Length: > 0 } wanted) return Named(wanted);
        try
        {
            if (!File.Exists(settings)) return RodaTheme.Dark;
            var written = File.GetLastWriteTimeUtc(settings);
            if (written == readAt) return null;
            // Shared with everything: Roda must always be able to write it.
            using var file = new StreamReader(new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            using var d = JsonDocument.Parse(file.ReadToEnd(), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (d.RootElement.ValueKind != JsonValueKind.Object) return null;
            readAt = written;
            return Named(d.RootElement.TryGetProperty("Theme", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static Color Mix(Color a, Color b, double part) => Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * part), (int)Math.Round(a.G + (b.G - a.G) * part), (int)Math.Round(a.B + (b.B - a.B) * part));
}

/// <summary>The line drawings, on a 16 by 16 field.</summary>
internal static class Icons
{
    private static readonly Dictionary<(string, int, int), Image> made = [];

    public static Image Get(string kind, Color? colour = null, int size = 16)
    {
        var c = colour ?? Theme.Amber;
        return made.TryGetValue((kind, size, c.ToArgb()), out var i) ? i : made[(kind, size, c.ToArgb())] = Draw(kind, size, c);
    }

    private static Bitmap Draw(string kind, int size, Color colour)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 16f, size / 16f);
        using var pen = new Pen(colour, 1.4f) { LineJoin = LineJoin.Round };
        using var br = new SolidBrush(colour);
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        void R(float x, float y, float w, float h) => g.DrawRectangle(pen, x, y, w, h);
        PointF[] folder = [new(1.5f, 3.5f), new(6, 3.5f), new(7.5f, 5), new(14.5f, 5), new(14.5f, 13.5f), new(1.5f, 13.5f)];
        switch (kind)
        {
            case "copy": R(1.5f, 2.5f, 9, 6); R(5.5f, 7.5f, 9, 6); g.FillEllipse(br, 11, 10, 2, 2); break;
            case "check": R(1.5f, 1.5f, 13, 13); g.DrawLines(pen, [new(4, 8.5f), new(7, 11.5f), new PointF(12, 4.5f)]); break;
            case "find": { g.DrawEllipse(pen, 1.5f, 1.5f, 9, 9); using var p2 = new Pen(colour, 2.2f); g.DrawLine(p2, 9.5f, 9.5f, 14.5f, 14.5f); break; }
            case "recover": g.DrawArc(pen, 2.5f, 2.5f, 11, 11, 200, 290); g.FillPolygon(br, [new(0.5f, 4), new(5.5f, 4.5f), new PointF(2.5f, 9)]); break;
            case "wipe": R(1.5f, 4.5f, 13, 8); L(3, 14.5f, 13, 2.5f); break;
            case "space": R(1.5f, 1.5f, 13, 13); L(8.5f, 1.5f, 8.5f, 14.5f); L(8.5f, 7.5f, 14.5f, 7.5f); L(11.5f, 7.5f, 11.5f, 14.5f); break;
            case "power": g.DrawArc(pen, 2.5f, 3, 11, 11, -50, 280); L(8, 1.5f, 8, 7.5f); break;
            case "lock": R(3.5f, 7.5f, 9, 6.5f); g.DrawArc(pen, 5, 2, 6, 7, 180, 180); break;
            case "unlock": R(3.5f, 7.5f, 9, 6.5f); g.DrawArc(pen, 5, 2, 6, 7, 180, 130); break;
            case "plus": R(1.5f, 1.5f, 13, 13); L(8, 4.5f, 8, 11.5f); L(4.5f, 8, 11.5f, 8); break;
            case "table": R(1.5f, 2.5f, 13, 11); L(1.5f, 6.5f, 14.5f, 6.5f); L(6, 6.5f, 6, 13.5f); break;
            case "wrench": L(3, 13, 9, 7); g.DrawEllipse(pen, 8, 1.5f, 6, 6); break;
            case "letter": { R(1.5f, 3.5f, 13, 9); using var f = new Font("Calibri", 7, FontStyle.Bold); g.DrawString("C:", f, br, 2.5f, 3.2f); break; }
            case "format": R(1.5f, 3.5f, 13, 9); L(4, 6, 12, 6); L(4, 9, 9, 9); break;
            case "resize": L(1.5f, 8, 14.5f, 8); L(1.5f, 4.5f, 1.5f, 11.5f); L(14.5f, 4.5f, 14.5f, 11.5f); L(1.5f, 8, 4.5f, 5.5f); L(1.5f, 8, 4.5f, 10.5f); L(14.5f, 8, 11.5f, 5.5f); L(14.5f, 8, 11.5f, 10.5f); break;
            case "flag": L(3.5f, 1.5f, 3.5f, 14.5f); g.FillPolygon(br, [new(3.5f, 2), new(13, 5), new PointF(3.5f, 8.5f)]); break;
            case "delete": R(3.5f, 5, 9, 9.5f); L(2, 4, 14, 4); L(6, 2, 10, 2); L(6.5f, 7.5f, 6.5f, 12); L(9.5f, 7.5f, 9.5f, 12); break;
            case "close": L(3.5f, 3.5f, 12.5f, 12.5f); L(12.5f, 3.5f, 3.5f, 12.5f); break;
            case "send": R(1.5f, 3.5f, 13, 9); g.DrawLines(pen, [new(1.5f, 4), new(8, 9), new PointF(14.5f, 4)]); break;
            case "save": R(2, 2, 12, 12); R(5, 2, 6, 4); R(4.5f, 9, 7, 5); break;
            case "disk": R(1.5f, 4, 13, 8); g.FillEllipse(br, 11, 7, 2, 2); L(3.5f, 8, 8, 8); break;
            case "warn": g.DrawPolygon(pen, [new(8, 1.5f), new(15, 14.5f), new PointF(1, 14.5f)]); L(8, 6, 8, 10); g.FillEllipse(br, 7.2f, 11.4f, 1.6f, 1.6f); break;
            case "change": L(2, 5, 13, 5); L(10, 2, 13, 5); L(10, 8, 13, 5); L(14, 11, 3, 11); L(6, 8, 3, 11); L(6, 14, 3, 11); break;
            case "drive": R(1.5f, 4.5f, 13, 8); L(1.5f, 9.5f, 14.5f, 9.5f); g.FillEllipse(br, 11, 10.4f, 1.8f, 1.8f); break;
            case "folder": g.DrawPolygon(pen, folder); break;
            case "new": g.DrawPolygon(pen, folder); L(8, 7, 8, 12); L(5.5f, 9.5f, 10.5f, 9.5f); break;
            case "ok": g.DrawEllipse(pen, 1.5f, 1.5f, 13, 13); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            // new in this program
            case "shield": g.DrawPolygon(pen, [new(8, 1.5f), new(14, 3.5f), new(13, 9.5f), new(8, 14.5f), new(3, 9.5f), new PointF(2, 3.5f)]); g.DrawLines(pen, [new(5.5f, 8), new(7.5f, 10), new PointF(10.5f, 6)]); break;
            case "stop": R(3.5f, 3.5f, 9, 9); break;
            case "log": R(3, 1.5f, 10, 13); L(5.5f, 5, 10.5f, 5); L(5.5f, 8, 10.5f, 8); L(5.5f, 11, 8.5f, 11); break;
            default: R(1.5f, 4, 13, 8); g.FillEllipse(br, 11, 7, 2, 2); L(3.5f, 8, 8, 8); break;
        }
        return bmp;
    }

    /// <summary>What a partition is: a file system (a disk), encrypted (a padlock), swap (two arrows), or part of a set (three bars).</summary>
    public static void Role(Graphics g, string role, float x, float y, float size, Color colour)
    {
        var k = size / 16f;
        var old = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(x, y);
        g.ScaleTransform(k, k);
        using var pen = new Pen(colour, Math.Max(1.1f, 1.3f * k) / k) { LineJoin = LineJoin.Round };
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        switch (role)
        {
            case "crypt": g.DrawRectangle(pen, 3, 7, 10, 7.5f); g.DrawArc(pen, 5, 1.5f, 6, 8, 180, 180); L(5, 5.5f, 5, 7); L(11, 5.5f, 11, 7); break;
            case "swap": L(2, 5, 13, 5); L(13, 5, 10, 2); L(14, 11, 3, 11); L(3, 11, 6, 14); break;
            case "member": foreach (var v in new[] { 1.5f, 6.5f, 11.5f }) g.DrawRectangle(pen, 1.5f, v, 13, 3); break;
            default: g.DrawEllipse(pen, 2, 1.5f, 12, 4); L(2, 3.5f, 2, 12.5f); L(14, 3.5f, 14, 12.5f); g.DrawArc(pen, 2, 10.5f, 12, 4, 0, 180); break;
        }
        g.Restore(old);
    }

    /// <summary>"NVMe", "USB" ... in a rounded box.</summary>
    public static void Badge(Graphics g, string text, RectangleF r, Color colour)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, 6, 6, 180, 90);
        path.AddArc(r.Right - 6, r.Y, 6, 6, 270, 90);
        path.AddArc(r.Right - 6, r.Bottom - 6, 6, 6, 0, 90);
        path.AddArc(r.X, r.Bottom - 6, 6, 6, 90, 90);
        path.CloseFigure();
        using var pen = new Pen(colour, 1.5f);
        g.DrawPath(pen, path);
        using var f = new Font("Segoe UI", 9, FontStyle.Bold);
        using var b = new SolidBrush(colour);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.DrawString(text, f, b, r, sf);
    }
}

/// <summary>A panel that does not flicker.</summary>
internal class Canvas : Panel
{
    public Canvas() => DoubleBuffered = true;
}

internal sealed class CanvasFlow : FlowLayoutPanel
{
    public CanvasFlow() => DoubleBuffered = true;
}

/// <summary>Ianitor's button: flat, 8 px round corners; with no edge, and faint, while it is off.</summary>
internal sealed class RoundButton : Button
{
    /// <summary>The keyboard's place shows in the button's own edge.</summary>
    protected override bool ShowFocusCues => false;

    public override void NotifyDefault(bool value) => base.NotifyDefault(false);

    public RoundButton(string text, int width = 100, int height = 28, string icon = "", Color? iconColour = null)
    {
        Text = text;
        Size = new(width, height);
        Font = Theme.Ui;
        FlatStyle = FlatStyle.Flat;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        BackColor = Theme.SlateRise;
        ForeColor = Theme.Text;
        FlatAppearance.BorderSize = 0;
        FlatAppearance.MouseOverBackColor = Theme.SlateSel;
        FlatAppearance.MouseDownBackColor = Theme.SlateDark;
        if (icon.Length > 0) SetIcon(icon, iconColour);
    }

    /// <summary>The border; none for a tab.</summary>
    public Color? Edge { get; set { field = value; Invalidate(); } } = Theme.Line;

    public void SetIcon(string icon, Color? colour = null)
    {
        Image = Icons.Get(icon, colour);
        ImageAlign = ContentAlignment.MiddleLeft;
        TextImageRelation = TextImageRelation.ImageBeforeText;
        Padding = new(4, 0, 4, 0);
    }

    public static GraphicsPath Round(float x, float y, float w, float h, float radius = 8)
    {
        var p = new GraphicsPath();
        var d = Math.Min(2 * radius, Math.Min(w, h));
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 4 || Height < 4) return;
        using var path = Round(0, 0, Width, Height);
        var old = Region;
        Region = new(path);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        if (!Enabled) { PaintOff(g); return; }
        var edge = Focused && base.ShowFocusCues ? Theme.Text : Edge;
        if (edge is not { } c) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(c, 1);
        using var path = Round(0.5f, 0.5f, Width - 1, Height - 1);
        g.DrawPath(pen, path);
    }

    /// <summary>WinForms' own greyed text is nearly invisible on slate.</summary>
    private void PaintOff(Graphics g)
    {
        using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
        var r = new Rectangle(Padding.Left + 3, Padding.Top + 2, Width - Padding.Left - 5, Height - Padding.Vertical - 4);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (Text.Contains('\n') ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
        if (Image is { } i)
        {
            var m = new ColorMatrix { Matrix33 = 0.35f };
            for (var a = 0; a < 3; a++) for (var c = 0; c < 3; c++) m[a, c] = 0.33f;
            using var ia = new ImageAttributes();
            ia.SetColorMatrix(m);
            g.DrawImage(i, new Rectangle(r.Left, r.Top + (r.Height - i.Height) / 2, i.Width, i.Height), 0, 0, i.Width, i.Height, GraphicsUnit.Pixel, ia);
            r = new(r.Left + i.Width + 4, r.Top, r.Width - i.Width - 4, r.Height);
        }
        else flags |= TextFormatFlags.HorizontalCenter;
        TextRenderer.DrawText(g, Text, Font, r, Theme.TextFaint, flags);
    }
}

internal static class Make
{
    public static Label Label(string text, bool dim = false, bool mono = false, bool heading = false) => new()
    {
        Text = text, UseMnemonic = false, AutoSize = true, BackColor = Color.Transparent, Font = mono ? Theme.Mono : heading ? Theme.UiBold : Theme.Ui,
        ForeColor = dim ? Theme.TextDim : heading ? Theme.WhiteWarm : Theme.Text,
    };

    public static Label Header(string text) => new() { Text = text, UseMnemonic = false, AutoSize = true, BackColor = Color.Transparent, Font = Theme.Head, ForeColor = Theme.Amber };

    public static Label Credit(string text)
    {
        var l = Label(text, dim: true);
        l.Font = Theme.Credit;
        return l;
    }

    public static PictureBox Icon(string kind, Color colour, int x, int y) => new() { Size = new(16, 16), Location = new(x, y), Image = Icons.Get(kind, colour), BackColor = Color.Transparent };

    public static TextBox Input(string text, int width) => new() { Text = text, Width = width, BackColor = Theme.SlateRise, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };

    /// <summary>The bordered panel of one item, with a thin amber left edge.</summary>
    public static Panel Card(int width, int height)
    {
        var p = new Canvas { Size = new(width, height), BackColor = Theme.SlateRise, Padding = new(12, 8, 12, 8) };
        p.Paint += (_, e) => Fill(e.Graphics, Theme.Amber, 0, 0, 3, p.Height);
        return p;
    }

    public static void Fill(Graphics g, Color c, int x, int y, int w, int h)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, x, y, w, h);
    }

    /// <summary>The height a wrapping label needs at a width.</summary>
    public static int HeightAt(Control c, int width) => c.GetPreferredSize(new(width, 0)).Height;

    public static void Clear(Control.ControlCollection all)
    {
        var old = all.Cast<Control>().ToList();
        all.Clear();
        foreach (var c in old) c.Dispose();
    }

    public static void Icon(Form form, string name)
    {
        using var s = typeof(Make).Assembly.GetManifestResourceStream(name + ".ico") ?? typeof(Make).Assembly.GetManifestResourceStream("Generalmajor.ico");
        if (s is not null) form.Icon = new(s);
    }
}

/// <summary>Every window of the program.</summary>
internal class ToolForm : Form
{
    /// <summary>Set while pictures are drawn: every window then opens far off screen, transparent and out of the taskbar.</summary>
    public static bool OffScreen { get; set; }

    private Label? errorBar;

    public ToolForm(string title, int width, int height, string icon = "Generalmajor")
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new(0, 0, 1920, 1080);
        if (wa is { Width: >= 480, Height: >= 360 }) (width, height) = (Math.Min(width, wa.Width - 16), Math.Min(height, wa.Height - 40));
        ClientSize = new(width, height);
        (BackColor, ForeColor, Font) = (Theme.Slate, Theme.Text, Theme.Ui);
        MinimumSize = new(420, 320);
        Make.Icon(this, icon);
        if (!OffScreen) return;
        (StartPosition, Location, ShowInTaskbar, Opacity) = (FormStartPosition.Manual, new(-20000, -20000), false, 0);
        Shown += (_, _) => Location = new(-20000, -20000);
    }

    /// <summary>No window of a test takes the keyboard either.</summary>
    protected override bool ShowWithoutActivation => OffScreen;

    /// <summary>A small fixed dialog.</summary>
    public static ToolForm Dialog(string title, int width, int height) => new(title, width, height)
    {
        MinimumSize = Size.Empty, ClientSize = new(width, height), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = OffScreen ? FormStartPosition.Manual : FormStartPosition.CenterParent,
    };

    /// <summary>An error in a click or a timer: logged, and shown in a bar at the window's foot. The window goes on.</summary>
    public void ShowError(Exception e)
    {
        var log = Generalmajor.Engine.Pc.Log("generalmajor-errors.txt", e.ToString());
        if (errorBar is null or { IsDisposed: true })
        {
            errorBar = new() { UseMnemonic = false, BackColor = Theme.Bad, ForeColor = Color.White, Padding = new(10, 6, 10, 6), Cursor = Cursors.Hand, Dock = DockStyle.Bottom };
            errorBar.Click += (_, _) => errorBar.Visible = false;
            Controls.Add(errorBar);
        }
        errorBar.Text = $"Unexpected error: {e.Message}. You can keep working. The details are in {log}. (Click this bar to hide it.)";
        errorBar.Height = Math.Max(34, TextRenderer.MeasureText(errorBar.Text, errorBar.Font, new(Math.Max(200, ClientSize.Width) - 20, 0), TextFormatFlags.WordBreak).Height + 14);
        errorBar.Visible = true;
    }

    public void SavePicture(string path)
    {
        using var b = new Bitmap(Width, Height);
        DrawToBitmap(b, new(Point.Empty, Size));
        b.Save(path, ImageFormat.Png);
    }
}

/// <summary>A page that scrolls as one, with a bar at the foot for the footnote and Close.</summary>
internal sealed class ScrollPage
{
    private readonly Form form;

    public Panel Root { get; } = new Canvas { Dock = DockStyle.Fill, BackColor = Theme.Slate, AutoScroll = true };

    public Panel Foot { get; } = new() { Dock = DockStyle.Bottom, Height = 92, BackColor = Theme.Slate };

    public ScrollPage(Form form)
    {
        this.form = form;
        form.Controls.Add(Foot);
        form.Controls.Add(Root);
        Root.BringToFront();
    }

    /// <summary>A column of cards that grows to fit: the page scrolls.</summary>
    public static FlowLayoutPanel CardList(int y) => new CanvasFlow { Location = new(18, y), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Slate, Padding = new(0, 0, 0, 12) };

    /// <summary>The footnote and Close; the first <paramref name="link"/> in the footnote runs <paramref name="onLink"/>.</summary>
    public RoundButton AddFoot(string credit, string link = "", Action? onLink = null)
    {
        Label c;
        if (link.Length > 0 && onLink is not null && credit.IndexOf(link, StringComparison.Ordinal) is >= 0 and var at)
        {
            var l = new LinkLabel
            {
                Text = credit, UseMnemonic = false, AutoSize = true, BackColor = Color.Transparent, Font = Theme.Credit, ForeColor = Theme.TextDim, LinkArea = new(at, link.Length), LinkColor = Theme.Amber, ActiveLinkColor = Theme.Amber,
                VisitedLinkColor = Theme.Amber, LinkBehavior = LinkBehavior.HoverUnderline,
            };
            l.LinkClicked += (_, _) => onLink();
            c = l;
        }
        else c = Make.Credit(credit);
        c.Location = new(22, 10);
        var close = new RoundButton("Close", 110, 30);
        close.Click += (_, _) => form.Close();
        Foot.Controls.AddRange(c, close);
        void Place()
        {
            close.Location = new(Foot.ClientSize.Width - 136, Foot.ClientSize.Height - 42);
            c.MaximumSize = new(Math.Max(300, Foot.ClientSize.Width - 22 - 136 - 24), 0);
        }
        Place();
        Foot.Resize += (_, _) => Place();
        // The wheel goes to the focused control (Close): passed on to the page.
        void Wheel(object? s, MouseEventArgs e) => Root.AutoScrollPosition = new(0, Math.Max(0, -Root.AutoScrollPosition.Y - e.Delta));
        close.MouseWheel += Wheel;
        form.MouseWheel += Wheel;
        return close;
    }
}

/// <summary>The questions.</summary>
internal static class Ask
{
    /// <summary>Tests and pictures: draws each question here and answers it with "no", so that nothing runs.</summary>
    public static Action<ToolForm>? Picture { get; set; }

    private static bool Show(ToolForm d, IWin32Window? owner)
    {
        if (Picture is null) return d.ShowDialog(owner) == DialogResult.OK;
        d.Show();
        Application.DoEvents();
        Picture(d);
        return false;
    }

    private static (RoundButton Ok, RoundButton Cancel) Buttons(ToolForm d, string ok, int okX, int okW, int cancelX, int cancelW, int y, int h = 30)
    {
        var o = new RoundButton(ok, okW, h) { Location = new(okX, y), DialogResult = DialogResult.OK };
        var c = new RoundButton("Cancel", cancelW, h) { Location = new(cancelX, y), DialogResult = DialogResult.Cancel };
        d.Controls.AddRange(o, c);
        (d.AcceptButton, d.CancelButton) = (o, c);
        return (o, c);
    }

    /// <param name="type">What must be typed first, exactly.</param>
    public static bool Confirm(IWin32Window? owner, string title, IEnumerable<string> lines, string type = "", string ok = "Proceed", bool cancelDefault = false)
    {
        using var d = ToolForm.Dialog(title, 460, 240);
        var h = Make.Header(title);
        (h.Font, h.Location) = (Theme.UiBold, new(16, 14));
        d.Controls.Add(h);
        var y = 44;
        foreach (var line in lines)
        {
            var l = Make.Label(line);
            (l.MaximumSize, l.Location) = (new(428, 0), new(18, y));
            if (line.StartsWith("WARNING:", StringComparison.Ordinal) || line.StartsWith("To look first:", StringComparison.Ordinal) || line.StartsWith("Partition ", StringComparison.Ordinal) && line.Contains(": WARNING:")) l.ForeColor = Theme.Amber;
            else if (line.StartsWith("The partition table is saved first", StringComparison.Ordinal) || line.StartsWith("The table as it is now is saved first", StringComparison.Ordinal)) l.ForeColor = Theme.TextDim;
            d.Controls.Add(l);
            y += l.PreferredSize.Height + 4;
        }
        TextBox? box = null;
        if (type.Length > 0)
        {
            var p = Make.Label("To go ahead, type:  " + type);
            (p.ForeColor, p.Location) = (Theme.Gold, new(18, y + 6));
            d.Controls.Add(p);
            y += 30;
            box = Make.Input("", 220);
            box.Location = new(18, y + 4);
            d.Controls.Add(box);
            y += 36;
        }
        var at = Math.Max(y + 10, 190);
        var (o, c) = Buttons(d, ok, 222, 120, 350, 100, at);
        if (box is not null)
        {
            void Look() => (o.Enabled, o.ForeColor) = box.Text == type ? (true, Theme.Text) : (false, Theme.TextDim);
            box.TextChanged += (_, _) => Look();
            Look();
        }
        if (cancelDefault) (d.AcceptButton, d.ActiveControl) = (c, c);
        d.ClientSize = new(460, at + 48);
        return Show(d, owner);
    }

    /// <summary>Null: cancelled.</summary>
    public static string? Text(IWin32Window? owner, string title, string prompt, string text = "")
    {
        if (Picture is not null) return text;
        using var d = ToolForm.Dialog(title, 380, 150);
        var l = Make.Label(prompt);
        (l.MaximumSize, l.Location) = (new(348, 0), new(16, 16));
        d.Controls.Add(l);
        // A question of three lines (the resize limits) pushes the box down instead of running under it.
        var down = Math.Max(0, l.PreferredSize.Height - 40);
        var box = Make.Input(text, 200);
        box.Location = new(18, 60 + down);
        d.Controls.Add(box);
        Buttons(d, "OK", 150, 90, 252, 90, 104 + down, 28);
        d.ClientSize = new(380, 150 + down);
        return Show(d, owner) ? box.Text : null;
    }

    /// <summary>One of a list, the first ticked. -1: cancelled.</summary>
    public static int Choose(IWin32Window? owner, string title, string heading, string note, IReadOnlyList<string> items, string ok = "Next")
    {
        using var d = ToolForm.Dialog(title, 530, 240);
        var h = Make.Header(heading);
        (h.Font, h.Location) = (Theme.UiBold, new(16, 14));
        d.Controls.Add(h);
        var l = Make.Label(note, dim: true);
        (l.MaximumSize, l.Location) = (new(500, 0), new(18, 44));
        d.Controls.Add(l);
        var y = 54 + l.PreferredSize.Height;
        var radios = new List<RadioButton>();
        foreach (var t in items.Take(12))
        {
            var r = new RadioButton { Text = t, AutoSize = true, ForeColor = Theme.Text, Location = new(20, y), Checked = radios.Count == 0 };
            d.Controls.Add(r);
            radios.Add(r);
            y += 26;
        }
        if (items.Count > 12)
        {
            var m = Make.Label($"({items.Count - 12} older ones not shown)", dim: true);
            m.Location = new(20, y);
            d.Controls.Add(m);
            y += 24;
        }
        Buttons(d, ok, 282, 120, 410, 100, y + 12);
        d.ClientSize = new(530, y + 60);
        if (Picture is not null) { Show(d, owner); return 0; }
        return Show(d, owner) ? radios.FindIndex(r => r.Checked) : -1;
    }

    /// <summary>Ianitor's own folder picker. Null: cancelled.</summary>
    public static string? Folder(IWin32Window? owner, string title, string note = "", string start = "", string no = "")
    {
        if (Picture is not null && no != "draw") return null;
        using var f = new ToolForm(title, 600, 540) { MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false };
        if (!ToolForm.OffScreen) f.StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        var h = Make.Label(title, heading: true);
        h.Location = new(14, 12);
        var n = Make.Label(note.Length > 0 ? note : "Choose a drive and a folder, or type the path. Press New folder to make a folder inside the one you chose.", dim: true);
        (n.MaximumSize, n.Location) = (new(570, 0), new(14, 36));
        var images = new ImageList { ImageSize = new(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        images.Images.Add("drive", Icons.Get("drive"));
        images.Images.Add("folder", Icons.Get("folder"));
        var tree = new TreeView
        {
            Location = new(14, 76), Size = new(572, 330), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.SlateDark, ForeColor = Theme.Text, LineColor = Theme.Line,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.Ui, ItemHeight = 22, HideSelection = false, ImageList = images, LabelEdit = true,
        };
        var pl = Make.Label("Folder:");
        (pl.Location, pl.Anchor) = (new(14, 419), AnchorStyles.Bottom | AnchorStyles.Left);
        var box = Make.Input("", 516);
        (box.Location, box.Anchor, box.BackColor, box.Font) = (new(70, 416), AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Theme.SlateDark, Theme.Ui);
        var msg = Make.Label("");
        (msg.ForeColor, msg.MaximumSize, msg.Location, msg.Anchor) = (Theme.Bad, new(570, 0), new(14, 448), AnchorStyles.Bottom | AnchorStyles.Left);
        var make = new RoundButton("New folder", 130, 32, "new") { Location = new(14, 494), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        var ok = new RoundButton("Use this folder", 160, 32, "ok") { Location = new(300, 494), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        var cancel = new RoundButton("Cancel", 110, 32, "close") { Location = new(476, 494), Anchor = AnchorStyles.Bottom | AnchorStyles.Right, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(h, n, tree, pl, box, msg, make, ok, cancel);
        (f.AcceptButton, f.CancelButton) = (ok, cancel);

        static TreeNode Node(string text, string path, string icon)
        {
            var t = new TreeNode(text) { Tag = path, ImageKey = icon, SelectedImageKey = icon };
            t.Nodes.Add("...");
            return t;
        }
        static void Kids(TreeNode t)
        {
            t.Nodes.Clear();
            try
            {
                foreach (var d in Directory.GetDirectories((string)t.Tag!).Order(StringComparer.OrdinalIgnoreCase))
                    if (Path.GetFileName(d) is var leaf && !leaf.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) && leaf != "System Volume Information") t.Nodes.Add(Node(leaf, d, "folder"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        static bool Unread(TreeNode t) => t.Nodes is [{ Tag: null }];

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                tree.Nodes.Add(Node($"{d.Name[..1]}:{(d.VolumeLabel.Length > 0 ? "  " + d.VolumeLabel : "")}  ({Math.Round(d.AvailableFreeSpace / (double)(1 << 30), 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} GB free)", d.Name, "drive"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        TreeNode? made = null;
        string? picked = null;
        tree.BeforeExpand += (_, e) => { if (Unread(e.Node!)) Kids(e.Node!); };
        tree.AfterSelect += (_, e) => (box.Text, msg.Text) = ((string)e.Node!.Tag!, "");
        // Only the folder just made may be renamed here.
        tree.BeforeLabelEdit += (_, e) => e.CancelEdit = e.Node != made;
        tree.AfterLabelEdit += (_, e) =>
        {
            if (e.Label is null) return;
            var name = e.Label.Trim();
            var old = (string)e.Node!.Tag!;
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { e.CancelEdit = true; msg.Text = @"A folder name cannot hold \ / : * ? "" < > |"; return; }
            var now = Path.Combine(Path.GetDirectoryName(old)!, name);
            if (now == old) return;
            try { Directory.Move(old, now); e.Node.Tag = now; (box.Text, msg.Text) = (now, ""); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { e.CancelEdit = true; msg.Text = "Could not rename it: " + x.Message; }
        };
        make.Click += (_, _) =>
        {
            if (tree.SelectedNode is not { Tag: string at } t) { msg.Text = "Choose the drive or folder where the new folder should go."; return; }
            var p = Path.Combine(at, "New folder");
            for (var i = 2; Directory.Exists(p); i++) p = Path.Combine(at, $"New folder ({i})");
            try { Directory.CreateDirectory(p); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { msg.Text = "Could not make a folder there: " + x.Message; return; }
            Kids(t);
            t.Expand();
            made = t.Nodes.Cast<TreeNode>().FirstOrDefault(k => (string?)k.Tag == p);
            if (made is not null) { tree.SelectedNode = made; made.BeginEdit(); }
            msg.Text = "";
        };
        ok.Click += (_, _) =>
        {
            var p = box.Text.Trim().Trim('"');
            if (p.Length == 0) { msg.Text = "Choose a folder, or type its path."; return; }
            if (p is [_, ':']) p += '\\';
            if (p is not [var l, ':', '\\', ..] || !char.IsAsciiLetter(l)) { msg.Text = @"Type the whole path, with the drive letter (for example E:\Recovered)."; return; }
            if (!Directory.Exists(p))
            {
                if (!Confirm(f, title, [$"The folder {p} does not exist. Create it?"], ok: "Create")) return;
                try { Directory.CreateDirectory(p); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { msg.Text = "Could not make it: " + x.Message; return; }
            }
            picked = Path.GetFullPath(p);
            f.Close();
        };
        f.Load += (_, _) =>
        {
            if (start.Length == 0 || !Directory.Exists(start) || tree.Nodes.Cast<TreeNode>().FirstOrDefault(t => start.StartsWith((string)t.Tag!, StringComparison.OrdinalIgnoreCase)) is not { } at) return;
            foreach (var part in start[((string)at.Tag!).Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Unread(at)) Kids(at);
                at.Expand();
                if (at.Nodes.Cast<TreeNode>().FirstOrDefault(k => k.Text.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next) break;
                at = next;
            }
            tree.SelectedNode = at;
            at.EnsureVisible();
            box.Text = start;
        };
        if (Picture is not null) { Show(f, owner); return null; }
        f.ShowDialog(owner);
        return picked;
    }

    /// <summary>Windows' own "save as". Null: cancelled.</summary>
    public static string? SaveAs(IWin32Window? owner, string title, string name, string filter = "Text file (*.txt)|*.txt")
    {
        using var d = new SaveFileDialog { Title = title, Filter = filter, FileName = name, RestoreDirectory = true };
        return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
    }
}
