using System.Drawing.Drawing2D;

namespace Generalmajor.App;

/// <summary>Viper's own drawings: its logo and its icons, on a 16 by 16 field.</summary>
internal static class ViperIcons
{
    private static readonly Dictionary<(string, int, int), Image> made = [];

    public static Image Get(string kind, Color? colour = null, int size = 16)
    {
        var c = colour ?? Theme.Amber;
        return made.TryGetValue((kind, size, c.ToArgb()), out var i) ? i : made[(kind, size, c.ToArgb())] = kind == "wipe" ? Logo(size) : Draw(kind, size, c);
    }

    /// <summary>The amber disc with the snake's head on it, drawn eight times larger and scaled down.</summary>
    private static Bitmap Logo(int size)
    {
        using var big = new Bitmap(8 * size, 8 * size);
        using (var g = Graphics.FromImage(big))
        {
            (g.SmoothingMode, g.PixelOffsetMode) = (SmoothingMode.AntiAlias, PixelOffsetMode.HighQuality);
            g.ScaleTransform(big.Width / 100f, big.Width / 100f);
            static Color C(int rgb) => Color.FromArgb(unchecked((int)0xFF000000) | rgb);
            using var dark = new SolidBrush(C(0x171C27));
            g.FillRectangle(dark, 0, 0, 100, 100);
            const float cx = 50, cy = 69, r = 30;
            using var disc = new LinearGradientBrush(new PointF(0, cy - r), new PointF(0, cy + r), C(0xF6C76A), C(0xE8A33D));
            using var amber = new SolidBrush(C(0xF6C76A));
            g.FillEllipse(disc, cx - r, cy - r, 2 * r, 2 * r);
            g.FillEllipse(dark, cx - 7, cy - 7, 14, 14);
            g.FillEllipse(amber, cx - 4.8f, cy - 4.8f, 9.6f, 9.6f);
            g.FillEllipse(dark, cx - 2.4f, cy - 2.4f, 4.8f, 4.8f);
            // The head from the front: points across and down, scaled and set at the top of the disc.
            const float s = 1.35f, top = 10;
            static PointF[] At(params float[] f) => Enumerable.Range(0, f.Length / 2).Select(i => new PointF(cx + f[2 * i] * s, top + f[2 * i + 1] * s)).ToArray();
            g.FillPolygon(dark, At(-22, 8, -12, -4, 12, -4, 22, 8, 16, 27, 7, 37, -7, 37, -16, 27));
            using var head = new LinearGradientBrush(new PointF(0, top), new PointF(0, top + 33 * s), C(0x48F0D4), C(0x1AAEB8));
            g.FillPolygon(head, At(-18, 8, -10, 0, 10, 0, 18, 8, 13, 24, 5, 33, -5, 33, -13, 24));
            foreach (var side in new[] { -1, 1 })
            {
                g.FillEllipse(dark, cx + (side * 8.5f - 3.2f) * s, top + 8 * s, 6.4f * s, 8.5f * s);
                g.FillEllipse(amber, cx + (side * 8.5f - 1.4f) * s, top + 10.5f * s, 2.8f * s, 4.4f * s);
            }
            g.FillEllipse(dark, cx - 4.2f * s, top + 26 * s, 2.2f * s, 2.6f * s);
            g.FillEllipse(dark, cx + 2 * s, top + 26 * s, 2.2f * s, 2.6f * s);
        }
        var bmp = new Bitmap(size, size);
        using var g2 = Graphics.FromImage(bmp);
        (g2.InterpolationMode, g2.PixelOffsetMode) = (InterpolationMode.HighQualityBicubic, PixelOffsetMode.HighQuality);
        g2.DrawImage(big, 0, 0, size, size);
        return bmp;
    }

    private static Bitmap Draw(string kind, int size, Color colour)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        if (kind.StartsWith("role-", StringComparison.Ordinal))
        {
            Icons.Role(g, kind[5..], 0, 0, size, colour);
            return bmp;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var k = size / 16f;
        using var pen = new Pen(colour, Math.Max(1.2f, 1.4f * k)) { LineJoin = LineJoin.Round };
        using var br = new SolidBrush(colour);
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a * k, b * k, c * k, d * k);
        void R(float x, float y, float w, float h) => g.DrawRectangle(pen, x * k, y * k, w * k, h * k);
        void E(float x, float y, float w, float h) => g.DrawEllipse(pen, x * k, y * k, w * k, h * k);
        void Dot(float x, float y) => g.FillEllipse(br, x * k, y * k, 1.6f * k, 1.6f * k);
        void Box(float x, float y, float w, float h) => g.FillRectangle(br, x * k, y * k, w * k, h * k);
        void Arc(float x, float y, float w, float h, float from, float sweep) => g.DrawArc(pen, x * k, y * k, w * k, h * k, from, sweep);
        switch (kind)
        {
            case "disk": E(2, 1.5f, 12, 4); L(2, 3.5f, 2, 12.5f); L(14, 3.5f, 14, 12.5f); Arc(2, 10.5f, 12, 4, 0, 180); break;
            case "serial": foreach (var x in new[] { 2, 4, 5.5f, 8, 9.5f, 12, 14 }) L(x, 3, x, 13); break;
            case "method":
                E(4.5f, 4.5f, 7, 7);
                for (var a = 0; a < 360; a += 45)
                {
                    var (c, s) = ((float)Math.Cos(a * Math.PI / 180), (float)Math.Sin(a * Math.PI / 180));
                    L(8 + 4.2f * c, 8 + 4.2f * s, 8 + 7 * c, 8 + 7 * s);
                }
                break;
            case "check": E(2, 2, 8.5f, 8.5f); L(9.2f, 9.2f, 14, 14); break;
            case "warn": g.DrawPolygon(pen, [new(8 * k, 1.5f * k), new(15 * k, 14.5f * k), new PointF(1 * k, 14.5f * k)]); L(8, 6, 8, 10); Dot(7.2f, 11.4f); break;
            case "bad": E(1.5f, 1.5f, 13, 13); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "ok": E(1.5f, 1.5f, 13, 13); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "stop": Box(3, 3, 10, 10); break;
            case "log": R(3, 1.5f, 10, 13); foreach (var y in new[] { 5, 8, 11 }) L(5, y, 11, y); break;
            case "refresh": Arc(2.5f, 2.5f, 11, 11, 30, 290); L(13.5f, 2.5f, 13.5f, 6.5f); L(13.5f, 6.5f, 9.5f, 6.5f); break;
            case "clock": E(1.5f, 1.5f, 13, 13); L(8, 4, 8, 8); L(8, 8, 11, 10); break;
            case "usable": R(1.5f, 1.5f, 13, 13); L(8, 4.5f, 8, 11.5f); L(4.5f, 8, 11.5f, 8); break;
            case "hidden": pen.DashStyle = DashStyle.Dash; R(1.5f, 3, 13, 10); Box(10, 3, 4.5f, 10); break;
            case "info": E(1.5f, 1.5f, 13, 13); L(8, 7, 8, 12); Dot(7.2f, 3.8f); break;
            case "close": L(3, 3, 13, 13); L(13, 3, 3, 13); break;
            case "back": L(13.5f, 8, 3, 8); L(7.5f, 3.5f, 3, 8); L(3, 8, 7.5f, 12.5f); break;
        }
        return bmp;
    }
}

/// <summary>An icon beside its words, wrapping to the width.</summary>
internal sealed class ViperRow : Panel
{
    public Label Words { get; }

    public ViperRow(string icon, string text, int width, Color? colour = null, Font? font = null)
    {
        (BackColor, Margin) = (Theme.SlateRise, new(0, 2, 0, 2));
        Controls.Add(new PictureBox { Size = new(18, 18), Location = new(0, 2), SizeMode = PictureBoxSizeMode.CenterImage, Image = ViperIcons.Get(icon, colour) });
        Words = Make.Label(text);
        (Words.Location, Words.MaximumSize, Words.Font) = (new(24, 0), new(Math.Max(120, width - 26), 0), font ?? Theme.Ui);
        if (colour is { } c) Words.ForeColor = c;
        Controls.Add(Words);
        Size = new(width, Math.Max(22, Words.PreferredSize.Height + 2));
    }
}

internal static class ViperMake
{
    public static RoundButton Button(string text, string icon, Action click, int height = 32, Color? iconColour = null, int width = 0)
    {
        var b = new RoundButton(text, width > 0 ? width : TextRenderer.MeasureText(text, Theme.Ui).Width + 48, height)
        {
            Image = ViperIcons.Get(icon, iconColour), ImageAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText, Padding = new(6, 0, 6, 0), Margin = new(0, 4, 8, 4),
        };
        b.Click += (_, _) => click();
        return b;
    }

    public static FlowLayoutPanel Buttons(params Control[] all)
    {
        var f = new FlowLayoutPanel { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = new(0, 2, 0, 2) };
        f.Controls.AddRange(all);
        return f;
    }

    /// <summary>A card's rows take its colour when it is the chosen one. The bar and the code box keep theirs.</summary>
    public static void Back(Control c, Color colour)
    {
        if (c.BackColor == Theme.SlateRise) c.BackColor = colour;
        foreach (Control x in c.Controls) Back(x, colour);
    }

    /// <summary>A question with the words on its buttons.</summary>
    public static bool Question(Form owner, string title, string[] lines, string ok, string cancel = "Cancel")
    {
        using var d = ToolForm.Dialog(title, 480, 200);
        Make.Icon(d, "footgun");
        var y = 16;
        foreach (var line in lines)
        {
            var l = Make.Label(line);
            (l.MaximumSize, l.Location) = (new(440, 0), new(18, y));
            d.Controls.Add(l);
            y += l.PreferredSize.Height + 6;
        }
        var o = Button(ok, "ok", () => { });
        (o.Location, o.DialogResult) = (new(18, y + 10), DialogResult.OK);
        var c = Button(cancel, "close", () => { });
        (c.Location, c.DialogResult) = (new(o.Right + 10, y + 10), DialogResult.Cancel);
        d.Controls.AddRange(o, c);
        d.CancelButton = c;
        d.ClientSize = new(480, y + 60);
        if (Ask.Picture is not { } draw) return d.ShowDialog(owner) == DialogResult.OK;
        d.Show();
        Application.DoEvents();
        draw(d);
        return false;
    }
}
