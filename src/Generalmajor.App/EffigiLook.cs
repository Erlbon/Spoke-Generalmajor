using System.Drawing.Drawing2D;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Effigi's own drawings and building blocks.</summary>
internal static class EffigiLook
{
    private static readonly Dictionary<(string, int), Image> icons = [];

    /// <summary>The logo's teal, for the To disk; a darker one that reads on white.</summary>
    public static Color Teal => Theme.IsLight ? Color.FromArgb(0x12, 0x7A, 0x75) : Color.FromArgb(0x31, 0xD0, 0xC6);

    public static Color Accent(bool isOld) => isOld ? Theme.Amber : Teal;

    public static Image Icon(string kind, Color? colour = null)
    {
        var c = colour ?? Theme.Amber;
        return icons.TryGetValue((kind, c.ToArgb()), out var i) ? i : icons[(kind, c.ToArgb())] = Draw(kind, c);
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
            case "disk": R(1.5f, 4, 13, 8); g.FillEllipse(br, 11, 7, 2, 2); L(3.5f, 8, 8, 8); break;
            case "copy": R(1.5f, 1.5f, 8, 9); R(6.5f, 5.5f, 8, 9); break;
            case "go": g.FillPolygon(br, [new(4, 2), new(13, 8), new PointF(4, 14)]); break;
            case "next": L(2, 8, 13, 8); L(9, 4, 13, 8); L(9, 12, 13, 8); break;
            case "back": L(14, 8, 3, 8); L(7, 4, 3, 8); L(7, 12, 3, 8); break;
            case "ok": Ring(); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "bad": Ring(); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "warn": g.DrawPolygon(pen, [new(8, 1.5f), new(15, 14.5f), new PointF(1, 14.5f)]); L(8, 6, 8, 10); g.FillEllipse(br, 7.2f, 11.4f, 1.6f, 1.6f); break;
            case "info": Ring(); L(8, 7, 8, 12); g.FillEllipse(br, 7.2f, 3.8f, 1.6f, 1.6f); break;
            case "clock": Ring(); L(8, 4, 8, 8); L(8, 8, 11, 10); break;
            case "stop": g.FillRectangle(br, 3, 3, 10, 10); break;
            case "refresh": g.DrawArc(pen, 2.5f, 2.5f, 11, 11, 30, 290); L(13.5f, 2.5f, 13.5f, 6.5f); L(13.5f, 6.5f, 9.5f, 6.5f); break;
            case "fresh": R(2.5f, 1.5f, 11, 13); L(8, 5, 8, 11); L(5, 8, 11, 8); break;
            case "folder": g.DrawPolygon(pen, [new(1.5f, 4), new(6, 4), new(7.5f, 5.5f), new(14.5f, 5.5f), new(14.5f, 13), new PointF(1.5f, 13)]); break;
            case "log": R(3, 1.5f, 10, 13); foreach (var y in new[] { 5, 8, 11 }) L(5, y, 11, y); break;
            case "key": g.DrawEllipse(pen, 1.5f, 5, 6, 6); L(7.5f, 8, 14.5f, 8); L(12, 8, 12, 11); break;
            case "snow":
                foreach (var a in new[] { 0, 60, 120 })
                {
                    var (c, s) = ((float)(6.5 * Math.Cos(a * Math.PI / 180)), (float)(6.5 * Math.Sin(a * Math.PI / 180)));
                    L(8 - c, 8 - s, 8 + c, 8 + s);
                }
                break;
        }
        return bmp;
    }

    public static RoundButton Button(string text, string icon = "", Color? colour = null, int height = 32, bool primary = false)
    {
        var b = new RoundButton(text, TextRenderer.MeasureText(text, Theme.Ui).Width + 52, height);
        if (primary)
        {
            (b.BackColor, b.ForeColor, b.Edge, b.FlatAppearance.MouseOverBackColor) = (Theme.Amber, Theme.Slate, Theme.Amber, Theme.AmberDim);
            colour ??= Theme.Slate;
        }
        if (icon.Length > 0) (b.Image, b.ImageAlign, b.TextImageRelation) = (Icon(icon, colour), ContentAlignment.MiddleLeft, TextImageRelation.ImageBeforeText);
        (b.Padding, b.Margin) = (new(6, 0, 6, 0), new(0, 4, 8, 4));
        return b;
    }

    /// <summary>The square choice buttons: which kind of thing a column holds, and which kind of file is made.</summary>
    public sealed class Choice : Button
    {
        public Choice(string text, int height)
        {
            (Text, Height, Width, UseMnemonic) = (text, height, TextRenderer.MeasureText(text, Theme.Ui).Width + 18, false);
            (FlatStyle, Font, Margin) = (FlatStyle.Flat, Theme.Ui, Padding.Empty);
            FlatAppearance.BorderColor = Theme.Line;
        }

        public void Show(bool on, bool can, Color accent)
        {
            (BackColor, ForeColor, Enabled) = (on ? accent : Theme.SlateRise, on ? Theme.Slate : can ? Theme.Text : Theme.TextFaint, can);
            FlatAppearance.MouseOverBackColor = BackColor;
            Cursor = can ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Enabled) return;
            // WinForms draws the words of a button that is off in a colour that cannot be read here.
            Make.Fill(e.Graphics, BackColor, 1, 1, Width - 2, Height - 2);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    public static Label Dim(string text, int width, Point at)
    {
        var l = Make.Label(text, dim: true);
        (l.MaximumSize, l.Location) = (new(width, 0), at);
        return l;
    }

    /// <summary>An icon and words that wrap.</summary>
    public sealed class Row : Panel
    {
        private readonly Label words;

        public Row(string icon, string text, int width, Color? colour = null, Color? iconColour = null, bool bold = false)
        {
            (BackColor, Margin, Width) = (Theme.SlateRise, new(0, 2, 0, 2), width);
            var pic = new PictureBox { Size = new(18, 18), Location = new(0, 1) };
            if (icon.Length > 0) pic.Image = Icon(icon, iconColour ?? colour);
            words = Make.Label(text);
            if (bold) words.Font = Theme.UiBold;
            if (colour is { } c) words.ForeColor = c;
            (words.MaximumSize, words.Location) = (new(width - 26, 0), new(26, 0));
            Controls.AddRange(pic, words);
            Height = Math.Max(20, Make.HeightAt(words, width - 26) + 2);
        }

        public void Say(string text)
        {
            if (words.Text == text) return;
            words.Text = text;
            Height = Math.Max(20, Make.HeightAt(words, Width - 26) + 2);
        }
    }

    public static string Duration(TimeSpan t)
    {
        var s = (int)Math.Max(0, t.TotalSeconds);
        return s < 60 ? s + " s" : s < 3600 ? $"{s / 60} min {s % 60} s" : $"{s / 3600} h {s % 3600 / 60} min";
    }

    /// <summary>A volume or an image as a card, in the disk cards' style.</summary>
    public static Canvas SmallCard(string badge, string title, string lines, bool isOld, bool chosen, int width, Action click)
    {
        var accent = Accent(isOld);
        var c = new Canvas { Width = width, BackColor = chosen ? DiskCard.ChosenBack(accent) : Theme.SlateRise };
        c.Paint += (_, e) =>
        {
            if (!chosen) { Make.Fill(e.Graphics, Theme.Line, 0, 0, 3, c.Height); return; }
            Make.Fill(e.Graphics, accent, 0, 0, 6, c.Height);
            using var pen = new Pen(accent, 2);
            e.Graphics.DrawRectangle(pen, 1, 1, c.Width - 2, c.Height - 2);
        };
        var pic = new Canvas { Size = new(52, 22), Location = new(14, 8), BackColor = Color.Transparent };
        pic.Paint += (_, e) => Icons.Badge(e.Graphics, badge, new(1, 1, 50, 20), accent);
        var t = Make.Label(title, heading: true);
        (t.MaximumSize, t.Location) = (new(width - 90, 0), new(74, 8));
        c.Controls.AddRange(pic, t);
        var l = Dim(lines, width - 88, new(74, Math.Max(34, t.Bottom + 2)));
        c.Controls.Add(l);
        c.Height = l.Bottom + 10;
        foreach (var x in c.Controls.Cast<Control>().Prepend(c))
        {
            x.Cursor = Cursors.Hand;
            // After the click: the list is built again.
            x.Click += (_, _) => { if (c.IsHandleCreated) c.FindForm()?.BeginInvoke(click); };
        }
        return c;
    }

    /// <summary>One thick arrow from the From column to the To column.</summary>
    public static void Arrow(Control c, Graphics g, string words)
    {
        if (c.Width < 30) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = c.Width, y = Math.Min(Math.Max(60, c.Height / 2f), 150), x = w - 6, head = Math.Min(26, w * 0.45f);
        using (var b = new SolidBrush(Theme.Amber)) g.FillPolygon(b, [new(6, y - 9), new(x - head, y - 9), new(x - head, y - 22), new(x, y), new(x - head, y + 22), new(x - head, y + 9), new PointF(6, y + 9)]);
        using var f = new Font("Segoe UI", 8.5f);
        using var t = new SolidBrush(Theme.TextDim);
        using var sf = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString(words, f, t, new RectangleF(0, y + 26, w, 20), sf);
    }

    /// <summary>The copy drawn along the foot of the From disk's bar: copied green, unreadable red, still to copy grey.</summary>
    public static void CopyStrip(Control c, Graphics g, long size, IReadOnlyList<EffigiRun> domain, IReadOnlyList<EffigiRun> good, IReadOnlyList<EffigiRun> bad)
    {
        if (size <= 0) return;
        var (scale, y) = (c.ClientSize.Width / (double)size, c.ClientSize.Height - 7);
        void Draw(IReadOnlyList<EffigiRun> runs, Color colour)
        {
            using var b = new SolidBrush(colour);
            var done = -1;
            foreach (var r in runs)
            {
                var (x, w) = ((int)(r.Start * scale), Math.Max(1, (int)(r.Length * scale)));
                if (x + w <= done) continue;
                g.FillRectangle(b, x, y, w, 6);
                done = x + w;
            }
        }
        Draw(domain, Theme.TextFaint);
        Draw(EffigiRun.Common(good, domain), Theme.Good);
        Draw(EffigiRun.Common(bad, domain), Theme.Bad);
    }
}
