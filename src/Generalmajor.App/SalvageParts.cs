using System.Drawing.Drawing2D;

namespace Generalmajor.App;

/// <summary>Salvage's own line drawings, on a 16 by 16 field.</summary>
internal static class SalvageIcons
{
    private static readonly Dictionary<(string, int), Image> made = [];

    public static Image Get(string kind, Color? colour = null)
    {
        var c = colour ?? Theme.Amber;
        return made.TryGetValue((kind, c.ToArgb()), out var i) ? i : made[(kind, c.ToArgb())] = Draw(kind, c);
    }

    private static Bitmap Draw(string kind, Color colour)
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(colour, 1.4f) { LineJoin = LineJoin.Round };
        using var br = new SolidBrush(colour);
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        void R(float x, float y, float w, float h) => g.DrawRectangle(pen, x, y, w, h);
        void E(float x, float y, float w, float h) => g.DrawEllipse(pen, x, y, w, h);
        void Dot(float x, float y, float d) => g.FillEllipse(br, x, y, d, d);
        void Arc(float x, float y, float w, float h, float from, float sweep) => g.DrawArc(pen, x, y, w, h, from, sweep);
        static PointF[] P(params float[] xy) => [.. xy.Chunk(2).Select(p => new PointF(p[0], p[1]))];
        var folder = P(1.5f, 3.5f, 6, 3.5f, 7.5f, 5, 14.5f, 5, 14.5f, 13.5f, 1.5f, 13.5f);
        switch (kind)
        {
            case "disk": R(1.5f, 3.5f, 13, 9); L(1.5f, 9.5f, 14.5f, 9.5f); Dot(11, 10.4f, 1.8f); break;
            case "image": g.DrawPolygon(pen, P(3, 1.5f, 10, 1.5f, 13, 4.5f, 13, 14.5f, 3, 14.5f)); E(5.5f, 7, 5, 5); break;
            case "search": E(2, 2, 8.5f, 8.5f); L(9.5f, 9.5f, 14, 14); break;
            case "folder": g.DrawPolygon(pen, folder); break;
            case "lost": g.DrawPolygon(pen, folder); Arc(6, 6.5f, 4, 3.5f, 180, 220); Dot(7.4f, 11.2f, 1.4f); break;
            case "file": g.DrawPolygon(pen, P(3.5f, 1.5f, 9.5f, 1.5f, 12.5f, 4.5f, 12.5f, 14.5f, 3.5f, 14.5f)); L(5.5f, 8, 10.5f, 8); L(5.5f, 11, 10.5f, 11); break;
            case "picture": R(1.5f, 2.5f, 13, 11); g.DrawLines(pen, P(2, 12.5f, 6, 7.5f, 9, 10.5f, 11, 8.5f, 14, 12)); Dot(10, 4.5f, 2.2f); break;
            case "video": R(1.5f, 4, 9.5f, 8); g.DrawPolygon(pen, P(11, 7, 14.5f, 5, 14.5f, 11, 11, 9)); break;
            case "other": R(2, 5, 12, 9); g.DrawPolygon(pen, P(2, 5, 5, 2, 11, 2, 14, 5)); L(8, 2, 8, 5); break;
            case "all": foreach (var y in new[] { 3, 7.5f, 12 }) { Dot(1.5f, y - 1, 2.2f); L(5.5f, y, 14.5f, y); } break;
            case "carve": L(3, 13, 10, 6); Arc(6, 1.5f, 9, 9, 200, 140); break;
            case "save": R(2, 2, 12, 12); R(5, 2, 6, 4); R(4.5f, 9, 7, 5); break;
            case "ok": E(1.5f, 1.5f, 13, 13); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "bad": E(1.5f, 1.5f, 13, 13); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "warn": g.DrawPolygon(pen, P(8, 1.5f, 15, 14.5f, 1, 14.5f)); L(8, 6, 8, 10); Dot(7.2f, 11.4f, 1.6f); break;
            case "info": E(1.5f, 1.5f, 13, 13); L(8, 7, 8, 12); Dot(7.2f, 3.8f, 1.6f); break;
            case "clock": E(1.5f, 1.5f, 13, 13); L(8, 4, 8, 8); L(8, 8, 11, 10); break;
            case "refresh": Arc(2.5f, 2.5f, 11, 11, 30, 290); L(13.5f, 2.5f, 13.5f, 6.5f); L(13.5f, 6.5f, 9.5f, 6.5f); break;
            case "stop": g.FillRectangle(br, 3, 3, 10, 10); break;
            case "play": g.FillPolygon(br, P(4, 2.5f, 13, 8, 4, 13.5f)); break;
            case "tick": R(2, 2, 12, 12); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "untick": R(2, 2, 12, 12); break;
            case "copy": R(1.5f, 4.5f, 9, 10); g.DrawLines(pen, P(5, 4.5f, 5, 1.5f, 14.5f, 1.5f, 14.5f, 11.5f, 10.5f, 11.5f)); break;
        }
        return bmp;
    }
}

/// <summary>An icon and a line of text, which wraps.</summary>
internal sealed class SalvageRow : Panel
{
    private readonly Label label;

    /// <param name="iconColour">Null: as the text, or amber.</param>
    public SalvageRow(string icon, string text, int width, Color? colour = null, Color? iconColour = null, bool bold = false)
    {
        (BackColor, Margin, Width) = (Theme.SlateRise, new(0, 2, 0, 2), width);
        label = Make.Label(text);
        if (bold) label.Font = Theme.UiBold;
        if (colour is { } c) label.ForeColor = c;
        (label.MaximumSize, label.Location) = (new(width - 26, 0), new(26, 0));
        Controls.AddRange(new PictureBox { Size = new(18, 18), Location = new(0, 1), Image = SalvageIcons.Get(icon, iconColour ?? colour) }, label);
        Fit();
    }

    public string Said { get => label.Text; set { label.Text = value; Fit(); } }

    private void Fit() => Height = Math.Max(20, Make.HeightAt(label, Width - 26) + 2);
}

/// <summary>A progress bar in the palette.</summary>
internal sealed class SalvageBar : Panel
{
    private readonly Panel fill = new() { BackColor = Theme.Amber, Height = 12 };

    public SalvageBar(double percent, int width)
    {
        (Size, BackColor, Margin) = (new(Math.Min(560, width - 26), 12), Theme.SlateDark, new(26, 6, 0, 4));
        Controls.Add(fill);
        Percent = percent;
    }

    public double Percent { set => fill.Width = (int)Math.Round(Width * Math.Clamp(value, 0, 100) / 100); }
}

/// <summary>One step of the page: an amber left edge, dim while the step is not there yet.</summary>
internal sealed class SalvageCard : FlowLayoutPanel
{
    private readonly bool off;

    public SalvageCard(string title, string icon, int width, bool off = false)
    {
        this.off = off;
        (FlowDirection, WrapContents, AutoSize, AutoSizeMode) = (FlowDirection.TopDown, false, true, AutoSizeMode.GrowAndShrink);
        (BackColor, Padding, Margin, MinimumSize) = (Theme.SlateRise, new(14, 8, 12, 10), new(0, 0, 0, 10), new(width, 0));
        Controls.Add(new SalvageRow(icon, title, width - 28, off ? Theme.TextDim : Theme.WhiteWarm, off ? Theme.TextDim : Theme.Amber, bold: true));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Make.Fill(e.Graphics, off ? Theme.Line : Theme.Amber, 0, 0, 3, Height);
    }
}
