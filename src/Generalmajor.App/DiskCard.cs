using Generalmajor.Engine;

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
    public bool? Off { get; set; }
    public bool Chosen;
    public Color? Accent;
    public IReadOnlyList<Control> Buttons = [];

    /// <summary>The tool's own strip instead of the bar.</summary>
    public Control? Strip;

    /// <summary>Drawn over the bar.</summary>
    public Action<Control, Graphics>? StripPaint { get; set; }

    public Func<Partition, string>? PartText { get; set; }

    /// <summary>A click on a card that can be used.</summary>
    public Action? Click;
}

/// <summary>One disk, as every disk tool shows it.</summary>
internal sealed class DiskCard : Canvas
{
    private static readonly ToolTip tip = new() { InitialDelay = 250, ReshowDelay = 100 };
    private readonly Color accent;
    private bool chosen;

    public Disk Disk { get; }
    public bool Off { get; }
    public Control Strip { get; }

    public bool Chosen
    {
        get => chosen;
        set { chosen = value; BackColor = value ? ChosenBack(accent) : Theme.SlateRise; Invalidate(); }
    }

    public static Color ChosenBack(Color accent) => Theme.IsLight && accent == Theme.Amber ? Theme.SlateSel : Theme.Mix(Theme.SlateRise, accent, Theme.IsLight ? 0.25 : 0.22);

    public DiskCard(Disk disk, int width, CardOptions o)
    {
        Disk = disk;
        Off = o.Off ?? o.Why.Length > 0;
        accent = o.Accent ?? Theme.Amber;
        Width = width;
        Chosen = o.Chosen;
        var (badge, kind) = disk.Kind;
        if (o.Badge.Length > 0) badge = o.Badge;
        var pic = new Canvas { Size = new(52, 22), Location = new(14, 8), BackColor = Color.Transparent };
        pic.Paint += (_, e) => Icons.Badge(e.Graphics, badge, new(1, 1, 50, 20), Off ? Theme.TextFaint : accent);
        Controls.Add(pic);

        Label Put(Label l, int x, int y, int w)
        {
            (l.MaximumSize, l.Location) = (new(w, 0), new(x, y));
            Controls.Add(l);
            return l;
        }
        var text = Off ? Theme.TextOff : Theme.Text;
        var t = Make.Label(o.Title.Length > 0 ? o.Title : $"Disk {disk.Number}   {disk.Model}   {Words.Size(disk.Size)}", heading: true);
        t.ForeColor = text;
        Put(t, 74, 8, width - 90);
        var k = Put(Make.Label(o.KindLine.Length > 0 ? o.KindLine : kind, dim: true), 74, Math.Max(34, t.Bottom + 2), 0);
        var y = k.Bottom + 6;

        if (o.Strip is { } own)
        {
            (own.Location, own.Width) = (new(14, y), width - 28);
            Strip = own;
        }
        else
        {
            Strip = new Canvas { Location = new(14, y), Size = new(width - 28, 28) };
            Strip.Paint += (s, e) => { StripPaint((Control)s!, e.Graphics, disk, Off, o.PartText); o.StripPaint?.Invoke((Control)s!, e.Graphics); };
            var said = "";
            Strip.MouseMove += (_, e) =>
            {
                var now = StripTip(Strip, disk, e.X, o.PartText);
                if (now != said) tip.SetToolTip(Strip, said = now);
            };
        }
        Controls.Add(Strip);
        y = Strip.Bottom + 6;

        var dim = o.Lines.Where(x => x.Length > 0).ToList();
        if (o.IdLine) dim.Insert(0, disk.IdLine);
        if (dim.Count > 0) y = Put(Make.Label(string.Join("\r\n", dim), dim: true), 14, y, width - 28).Bottom + 2;
        if (o.WindowsLine.Length > 0)
        {
            var l = Make.Label(o.WindowsLine);
            l.ForeColor = text;
            y = Put(l, 14, y, width - 28).Bottom + 2;
        }
        foreach (var (line, colour) in o.Warn.Select(x => (x, Theme.Warn)).Concat(o.Danger.Select(x => (x, Theme.Bad))).Where(x => x.x.Length > 0))
        {
            Controls.Add(Make.Icon("warn", colour, 14, y + 2));
            var l = Make.Label(line);
            l.ForeColor = colour;
            y = Put(l, 36, y, width - 50).Bottom + 2;
        }
        if (Off && o.Why.Length > 0)
        {
            var l = Make.Label(o.Why);
            l.ForeColor = Theme.Bad;
            y = Put(l, 14, y, width - 28).Bottom + 2;
        }
        FlowLayoutPanel? row = null;
        if (o.Buttons.Count > 0)
        {
            row = new() { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent, MaximumSize = new(width - 28, 0), Location = new(14, y + 4) };
            row.Controls.AddRange([.. o.Buttons]);
            Controls.Add(row);
            y = row.Bottom + 2;
        }
        Height = y + 10;
        if (Off || o.Click is null) return;
        foreach (var c in Controls.Cast<Control>().Where(c => c != row && c != o.Strip).Prepend(this))
        {
            c.Cursor = Cursors.Hand;
            // After the click: the list may be built again.
            c.Click += (_, _) => { if (IsHandleCreated) FindForm()?.BeginInvoke(o.Click); };
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Chosen)
        {
            Make.Fill(e.Graphics, accent, 0, 0, 6, Height);
            using var pen = new Pen(accent, 2);
            e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
        }
        else Make.Fill(e.Graphics, Off ? Theme.Bad : Theme.Line, 0, 0, Off ? 5 : 3, Height);
    }

    /// <summary>One colour for each kind of partition, in every tool.</summary>
    public static Color PartColour(Partition p) => p.Type.StartsWith("System", StringComparison.OrdinalIgnoreCase) || p.Type.Contains("EFI", StringComparison.OrdinalIgnoreCase) ? Theme.Info
        : p.Type.StartsWith("Reserved", StringComparison.OrdinalIgnoreCase) || p.Type.Contains("MSR", StringComparison.OrdinalIgnoreCase) ? Theme.TextDim
        : p.Type.StartsWith("Recovery", StringComparison.OrdinalIgnoreCase) ? Theme.Gold
        : p.FileSystem == "NTFS" ? Theme.Amber : Theme.DataOther;

    public static string PartText(Partition p)
    {
        var size = Words.Size(p.Size) + (p.FreeText.Length > 0 ? ", " + p.FreeText : "");
        var fs = p.FileSystem.Length > 0 ? p.FileSystem : p.Id?.Name ?? "";
        var t = string.Join(' ', new[] { p.Letter.Length > 0 ? p.Letter + ":" : "", p.Label.Trim(), fs }.Where(x => x.Length > 0));
        return (t.Length > 0 ? t : p.Type) + "  " + size;
    }

    private static string SegmentText(long size, Partition? p, Func<Partition, string>? text) => p is null ? "free " + Words.Size(size) : (text ?? PartText)(p);

    public static void StripPaint(Control c, Graphics g, Disk disk, bool off, Func<Partition, string>? partText = null)
    {
        var (w, h) = (c.ClientSize.Width, c.ClientSize.Height);
        Make.Fill(g, Theme.SlateDark, 0, 0, w, h);
        if (disk.Size <= 0) return;
        var scale = w / (double)disk.Size;
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        using var font = new Font("Calibri", 9);
        if (disk.Partitions.Count == 0) TextRenderer.DrawText(g, "Empty", font, new Rectangle(4, 0, w - 8, h), Theme.TextDim, flags);
        foreach (var (offset, size, p) in disk.Segments())
        {
            var (x, pw) = ((int)Math.Round(offset * scale), Math.Max(2, (int)Math.Round(size * scale)));
            if (p is not null)
            {
                var colour = off ? Theme.TextFaint : PartColour(p);
                Make.Fill(g, Color.FromArgb(70, colour), x, 0, pw, h);
                using var pen = new Pen(colour, 1);
                g.DrawRectangle(pen, x, 0, Math.Max(1, pw - 1), h - 1);
            }
            if (pw > 50) TextRenderer.DrawText(g, SegmentText(size, p, partText), font, new Rectangle(x + 3, 0, pw - 6, h - 8), off ? Theme.TextFaint : p is null ? Theme.TextDim : Theme.Text, flags);
        }
    }

    private static string StripTip(Control c, Disk disk, int x, Func<Partition, string>? partText)
    {
        if (disk.Size <= 0 || c.ClientSize.Width <= 0) return "";
        var at = x * (double)disk.Size / c.ClientSize.Width;
        var hit = disk.Segments().Where(s => at >= s.Offset && at < s.Offset + s.Size).OrderBy(s => s.Size).ToList();
        return hit.Count == 0 ? "" : SegmentText(hit[0].Size, hit[0].Part, partText);
    }
}

/// <summary>The list of cards, with the one "Cannot be used:" list and the folded mode.</summary>
internal static class DiskList
{
    /// <summary>Adds to <paramref name="list"/> from <paramref name="y"/>, and gives the y under the last control.</summary>
    /// <param name="fold">1425A: only this disk, and "Change disk..." for the rest; -1 for all.</param>
    public static int Add(Panel list, int width, IReadOnlyList<(Disk Disk, string Why)> items, Func<Disk, string, Control> card, int y = 0, string empty = "", int fold = -1, Action? unfold = null, string line = "", bool lineBad = false,
        Func<Disk, string, string>? offText = null)
    {
        if (line.Length > 0)
        {
            var l = Make.Label(line);
            (l.ForeColor, l.MaximumSize, l.Location) = (lineBad ? Theme.Bad : Theme.TextDim, new(width - 8, 0), new(4, y + 2));
            list.Controls.Add(l);
            y = l.Bottom + 8;
        }
        var usable = items.Where(i => i.Why.Length == 0).ToList();
        var off = items.Where(i => i.Why.Length > 0).ToList();
        var folded = fold >= 0 && usable.Concat(off).Any(i => i.Disk.Number == fold);
        if (folded) usable = [usable.Concat(off).First(i => i.Disk.Number == fold)];
        if (usable.Count == 0 && empty.Length > 0)
        {
            var l = Make.Label(empty, dim: true);
            (l.MaximumSize, l.Location) = (new(width, 0), new(4, y + 4));
            list.Controls.Add(l);
            y = l.Bottom + 8;
        }
        foreach (var (disk, why) in usable)
        {
            var c = card(disk, why);
            c.Location = new(0, y);
            list.Controls.Add(c);
            y += c.Height + 8;
        }
        if (folded)
        {
            const string text = "Change disk...";
            var b = new RoundButton(text, TextRenderer.MeasureText(text, Theme.Ui).Width + 52, 32, "change") { Location = new(0, y), Padding = new(6, 0, 6, 0) };
            b.Click += (_, _) => { if (unfold is not null) b.FindForm()?.BeginInvoke(unfold); };
            list.Controls.Add(b);
            return b.Bottom + 8;
        }
        return off.Count > 0 ? Off(list, width, y, off, offText) : y;
    }

    private static int Off(Panel list, int width, int y, List<(Disk Disk, string Why)> off, Func<Disk, string, string>? offText)
    {
        var box = new Canvas { BackColor = list.BackColor, Location = new(4, y + 2), Width = width - 8 };
        var h = Make.Label("Cannot be used:", dim: true);
        box.Controls.Add(h);
        var iy = h.PreferredHeight + 2;
        foreach (var (d, reason) in off)
        {
            var why = offText is null ? reason : "";
            var l = Make.Label(offText is null ? $"Disk {d.Number}  {d.Model} ({Words.Size(d.Size)})" : offText(d, reason));
            (l.MaximumSize, l.Location) = (new(box.Width, 0), new(0, iy));
            box.Controls.Add(l);
            iy = l.Bottom;
            if (why.Length > 0)
            {
                if (why.StartsWith("In use:", StringComparison.Ordinal) || why.Contains(" is wiping this disk")) box.Controls.Add(Make.Icon("warn", Theme.Warn, 2, iy + 2));
                var r = Make.Label(why);
                (r.ForeColor, r.MaximumSize, r.Location) = (Theme.TextOff, new(box.Width - 22, 0), new(22, iy));
                box.Controls.Add(r);
                iy = r.Bottom;
            }
            iy += 6;
        }
        box.Height = iy;
        // What a screen reader reads.
        box.AccessibleName = "Cannot be used:\r\n" + string.Join("\r\n", off.Select(i => $"Disk {i.Disk.Number}  {i.Disk.Model} ({Words.Size(i.Disk.Size)}): {i.Why}"));
        list.Controls.Add(box);
        return box.Bottom + 8;
    }
}
