using System.Drawing.Drawing2D;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Litmus's own drawings, on the same 16 by 16 field.</summary>
internal static class LitmusIcons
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
        void Ring() => g.DrawEllipse(pen, 1.5f, 1.5f, 13, 13);
        switch (kind)
        {
            case "size": R(1, 5, 14, 6); foreach (var x in new[] { 4, 7, 10, 13 }) L(x, 5, x, 8); break;
            case "probe": g.FillPolygon(br, [new(9, 1), new(3, 9), new(7.5f, 9), new(6, 15), new(13, 6.5f), new(8.5f, 6.5f), new PointF(10, 1)]); break;
            case "fill": foreach (var y in new[] { 2, 6.5f, 11 }) R(2, y, 12, 3); g.FillRectangle(br, 2, 11, 12, 3); break;
            case "ok": Ring(); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "bad": Ring(); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "warn": g.DrawPolygon(pen, [new(8, 1.5f), new(15, 14.5f), new PointF(1, 14.5f)]); L(8, 6, 8, 10); g.FillEllipse(br, 7.2f, 11.4f, 1.6f, 1.6f); break;
            case "info": Ring(); L(8, 7, 8, 12); g.FillEllipse(br, 7.2f, 3.8f, 1.6f, 1.6f); break;
            case "clock": Ring(); L(8, 4, 8, 8); L(8, 8, 11, 10); break;
            case "speed": g.DrawArc(pen, 1.5f, 3, 13, 13, 180, 180); L(8, 9.5f, 12, 5); g.FillEllipse(br, 6.8f, 8.3f, 2.4f, 2.4f); break;
            case "save": R(2, 2, 12, 12); R(5, 2, 6, 4); R(4.5f, 9, 7, 5); break;
            case "refresh": g.DrawArc(pen, 2.5f, 2.5f, 11, 11, 30, 290); L(13.5f, 2.5f, 13.5f, 6.5f); L(13.5f, 6.5f, 9.5f, 6.5f); break;
            case "stop": g.FillRectangle(br, 3, 3, 10, 10); break;
            case "fix": R(1.5f, 1.5f, 13, 13); L(8, 4.5f, 8, 11.5f); L(4.5f, 8, 11.5f, 8); break;
            case "undo": g.DrawArc(pen, 3, 4, 10, 9, 270, 220); L(8, 4, 3.5f, 4); L(3.5f, 4, 5.5f, 1.5f); L(3.5f, 4, 5.5f, 6.5f); break;
            case "close": L(3, 3, 13, 13); L(13, 3, 3, 13); break;
        }
        return bmp;
    }
}

/// <summary>An icon and a line of text.</summary>
internal sealed class LitmusRow : Panel
{
    private readonly Label label;

    public LitmusRow(string icon, string text, int width, Color? colour = null, Color? iconColour = null, bool bold = false)
    {
        (BackColor, Margin) = (Theme.SlateRise, new(0, 2, 0, 2));
        label = Make.Label(text);
        if (bold) label.Font = Theme.UiBold;
        if (colour is { } c) label.ForeColor = c;
        (label.MaximumSize, label.Location) = (new(width - 26, 0), new(26, 0));
        Size = new(width, Wanted(width));
        Controls.AddRange(new PictureBox { Size = new(18, 18), Location = new(0, 1), Image = LitmusIcons.Get(icon, iconColour ?? colour) }, label);
    }

    private int Wanted(int width) => Math.Max(20, Make.HeightAt(label, width - 26) + 2);

    /// <summary>The text; the row grows with it.</summary>
    public string Said
    {
        get => label.Text;
        set
        {
            if (label.Text == value) return;
            label.Text = value;
            if (Wanted(Width) is var h && Height != h) Height = h;
        }
    }
}

/// <summary>The rows of a running job: built once, then only the words and the bar change, so that nothing flashes.</summary>
internal sealed class LitmusLive
{
    private readonly Canvas bar;
    private readonly LitmusRow main, time;
    private readonly LitmusRow? speed;
    private double part = -1;
    private int tick;

    public LitmusLive(FlowLayoutPanel card, int width, bool filling)
    {
        bar = new() { Size = new(Math.Min(520, width - 26), 12), BackColor = Theme.SlateDark, Margin = new(26, 6, 0, 4) };
        main = new("clock", " ", width);
        speed = filling ? new("speed", " ", width) : null;
        time = new("info", " ", width, Theme.TextDim);
        bar.Paint += (_, e) =>
        {
            if (part >= 0) { Make.Fill(e.Graphics, Theme.Amber, 0, 0, (int)(bar.Width * Math.Min(1.0, part)), bar.Height); return; }
            // Nothing counted yet: a block that moves, so that something is seen to happen.
            var block = bar.Width / 5;
            Make.Fill(e.Graphics, Theme.Amber, tick * (bar.Width / 12) % (bar.Width + block) - block, 0, block, bar.Height);
        };
        card.Controls.Add(bar);
        card.Controls.Add(main);
        if (speed is not null) card.Controls.Add(speed);
        card.Controls.Add(time);
    }

    public void Show(LitmusStatus? s, DateTime start)
    {
        tick++;
        var phase = s is { Phase.Length: > 0 } ? s.Phase : speed is not null ? "Starting the fill test" : "Starting the probe";
        var said = s?.Message ?? "";
        if (speed is not null)
        {
            var percent = Math.Clamp(s?.Percent ?? 0, 0, 100);
            part = phase.Contains("Writing") || phase.Contains("Reading") ? percent / 100.0 : -1;
            main.Said = phase + (said.Length > 0 ? ": " + said : "") + (part >= 0 ? $"  ({percent} %)" : "");
            speed.Said = $"Writes at {LitmusReport.Speed(s?.WriteMBs ?? 0)}, reads at {LitmusReport.Speed(s?.ReadMBs ?? 0)}";
        }
        else
        {
            part = s is { Of: > 0 } ? Math.Min(0.97, s.Done / (double)s.Of) : -1;
            main.Said = phase + (s is { Of: > 0 } ? $": place {s.Done} of about {s.Of}" : "") + (said.Length > 0 ? ". " + said : "");
        }
        var quiet = s is null ? 0 : (DateTime.Now - s.Updated).TotalSeconds;
        time.Said = "Running for " + LitmusReport.Duration((DateTime.Now - start).TotalSeconds)
            + (quiet > 60 ? $". No word from the check for {LitmusReport.Duration(quiet)}; if it stays like this, press Close twice to stop it." : "");
        bar.Invalidate();
    }
}
