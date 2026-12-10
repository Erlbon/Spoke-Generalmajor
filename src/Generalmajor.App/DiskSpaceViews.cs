using System.Drawing.Drawing2D;
using System.Globalization;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>What Find found, or the files of one kind: listed beside the map, and marked on it.</summary>
internal sealed record SpacePick(string Title, SpaceNode Base, IReadOnlyList<SpaceNode> Nodes, string Empty)
{
    /// <summary>The blocks on the way to them too.</summary>
    public HashSet<SpaceNode> Marked { get; } = SpaceNode.WithFolders(Nodes);

    /// <summary>The path from where it was looked for.</summary>
    public string Text(SpaceNode n)
    {
        var from = Base.IsTop ? "" : Base.Path.TrimEnd('\\') + '\\';
        return n.Path.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? n.Path[from.Length..] : n.Path;
    }
}

/// <summary>This window's own line drawings.</summary>
internal static class SpaceIcons
{
    public static Image Get(string kind)
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Amber, 1.6f);
        using var br = new SolidBrush(Theme.Amber);
        // PowerShell draws in whole pixels, unless every number has a fraction.
        static int I(float v) => (int)Math.Round(v);
        void R(float x, float y, float w, float h) => g.DrawRectangle(pen, I(x), I(y), I(w), I(h));
        void L(float a, float b, float c, float d) => g.DrawLine(pen, I(a), I(b), I(c), I(d));
        void F(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        switch (kind)
        {
            case "up": L(8, 14, 8, 3); L(3.5f, 7.5f, 8, 2.5f); L(12.5f, 7.5f, 8, 2.5f); break;
            case "folder": R(1.5f, 4.5f, 13, 9); F(1.5f, 4.5f, 3.5f, 2.5f); L(3.5f, 2.5f, 7, 2.5f); L(7, 2.5f, 8.5f, 4.5f); break;
            case "save": R(1.5f, 1.5f, 13, 13); R(4.5f, 1.5f, 7, 4); g.FillRectangle(br, 4, 9, 8, 4); break;
            case "map": R(1.5f, 1.5f, 13, 13); F(8.5f, 1.5f, 8.5f, 14.5f); F(8.5f, 7.5f, 14.5f, 7.5f); F(11.5f, 7.5f, 11.5f, 14.5f); break;
            case "back": L(14, 8, 3, 8); L(7.5f, 3.5f, 2.5f, 8); L(7.5f, 12.5f, 2.5f, 8); break;
            case "find": { g.DrawEllipse(pen, 2, 2, 9, 9); using var thick = new Pen(Theme.Amber, 2.4f); g.DrawLine(thick, 9.5f, 9.5f, 14.5f, 14.5f); break; }
            case "colour": g.FillRectangle(br, 1, 1, 6, 6); R(9.5f, 1.5f, 5, 5); R(1.5f, 9.5f, 5, 5); g.FillRectangle(br, 9, 9, 6, 6); break;
        }
        return bmp;
    }
}

/// <summary>What the map and the lists share.</summary>
internal static class SpaceLook
{
    // The blocks' own colours, the same on a dark and a light window: what is written on them is always dark.
    private static readonly Color[] folders = Colours(0xE8A33D, 0x9FB7E0, 0xB9A7D6, 0x8FC79A, 0xE0A3A3, 0xD6C27A, 0x7FC4C4, 0xC9A3C9);

    public static readonly Color Grey = Colours(0xA5ACBA)[0], Ink = Colours(0x12171F)[0];

    private static readonly Dictionary<string, Color> kinds = new (string Kind, int Colour)[]
    {
        ("Videos", 0xE07B6A), ("Pictures", 0xE8C35A), ("Music", 0xC3A6DA), ("Documents", 0x9FB7E0), ("Disk images", 0x7FC4C4), ("Archives", 0xD6A57A), ("Programs", 0x8FC79A), ("System", 0xB4BCCB),
        ("AI models", 0xE8A33D), ("Code", 0xC9A3C9), ("Web", 0xA3C9E0), ("Fonts", 0xD8B4A0), ("No extension", 0xC8BFA8), ("Other", 0xD9D4C7),
    }.ToDictionary(k => k.Kind, k => Colours(k.Colour)[0]);

    public static readonly Font Bold = new("Calibri", 10, FontStyle.Bold), Small = new("Calibri", 9);

    private static Color[] Colours(params int[] all) => all.Select(c => Color.FromArgb(unchecked((int)0xFF000000) | c)).ToArray();

    public static Color Kind(string kind) => kinds.GetValueOrDefault(kind, Grey);

    public static Color Of(SpaceNode n, int i, bool byKind) => n.IsLump ? Grey : byKind ? Kind(n.MainKind) : folders[i % folders.Length];

    public static Color Tint(Color c, double white) => Theme.Mix(c, Color.White, white);

    public static string Tip(SpaceNode n)
    {
        var (size, files) = (Words.Size(n.Size), n.Files.ToString("N0", CultureInfo.InvariantCulture));
        return n.IsLump ? $"{size} in {files} small files and folders in {n.Parent!.Path}."
            : n.IsFolder ? $"{n.Path}\r\n{size}, {files} files. Click to go into it."
            : $"{n.Path}\r\n{size}, a file.";
    }
}

/// <summary>The map: each folder a block as big as what it holds, with its own folders inside it.</summary>
internal sealed class SpaceMap : Canvas
{
    private readonly DiskSpaceForm form;
    private readonly List<(RectangleF R, SpaceNode To, int Depth)> hits = [];
    private SpaceNode? under;

    public SpaceMap(DiskSpaceForm form, ToolTip tips)
    {
        this.form = form;
        ResizeRedraw = true;
        MouseMove += (_, e) =>
        {
            var n = At(e.Location);
            Cursor = n is { IsFolder: true } ? Cursors.Hand : Cursors.Default;
            if (n == under) return;
            under = n;
            tips.SetToolTip(this, n is null ? "" : SpaceLook.Tip(n));
        };
        MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && At(e.Location) is { IsFolder: true } n) form.Go(n); };
    }

    /// <summary>An inner block before the one it sits in.</summary>
    private SpaceNode? At(Point p) => hits.Where(h => h.R.Contains(p)).OrderByDescending(h => h.Depth).FirstOrDefault().To;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        hits.Clear();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Slate);
        var items = form.Done ? form.Now.Items() : [];
        if (items.Count == 0)
        {
            TextRenderer.DrawText(g, form.Done ? form.Nothing : form.Message, Theme.Ui, ClientRectangle, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        var blocks = Treemap.Layout(items.Select(n => n.Size).ToList(), 0, 0, Width, Height);
        for (var i = 0; i < items.Count; i++)
        {
            var (n, r) = (items[i], blocks[i]);
            var c = SpaceLook.Of(n, i, form.ByKind);
            Block(g, r, n, c, Theme.Slate, 0);
            // The biggest folders' own folders inside them.
            if (!n.IsFolder || n.ChainEnd is var end && end.Kids.Count == 0 || r is not { Width: >= 90, Height: >= 70 }) continue;
            var kids = end.Items();
            var inner = Treemap.Layout(kids.Select(k => k.Size).ToList(), r.X + 6, r.Y + 38, r.Width - 12, r.Height - 44);
            for (var j = 0; j < kids.Count; j++)
                Block(g, inner[j], kids[j], kids[j].IsLump ? SpaceLook.Tint(SpaceLook.Grey, 0.3) : SpaceLook.Tint(form.ByKind ? SpaceLook.Of(kids[j], j, true) : c, 0.4), c, 1);
        }
    }

    /// <summary>The name in bold and the size under it, or both on one line when it is low. A chain of single folders is one block.</summary>
    private void Block(Graphics g, RectangleF r, SpaceNode n, Color fill, Color edge, int depth)
    {
        if (r.Width < 2 || r.Height < 2) return;
        using (var path = RoundButton.Round(r.X, r.Y, r.Width, r.Height, 4))
        {
            using (var br = new SolidBrush(fill)) g.FillPath(br, path);
            using (var pen = new Pen(edge, 2)) g.DrawPath(pen, path);
            if (form.Pick is { } pick)
            {
                // What was found stands out: an amber edge, and the rest dimmed.
                if (pick.Marked.Contains(n)) { using var pen = new Pen(Theme.Amber, 3); g.DrawPath(pen, path); }
                else { using var dim = new SolidBrush(Color.FromArgb(150, Theme.SlateDark)); g.FillPath(dim, path); }
            }
        }
        hits.Add((r, n.ChainEnd, depth));
        if (r.Width < 34 || r.Height < 16) return;
        var (name, size) = (n.ChainName, Words.Size(n.Size));
        static int I(float v) => (int)Math.Round(v);
        var t = new Rectangle(I(r.X) + 6, I(r.Y) + 3, I(r.Width) - 10, I(r.Height) - 5);
        const TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (r.Height < 38) { TextRenderer.DrawText(g, name + "  " + size, SpaceLook.Bold, t, SpaceLook.Ink, Flags); return; }
        TextRenderer.DrawText(g, name, SpaceLook.Bold, t, SpaceLook.Ink, Flags);
        TextRenderer.DrawText(g, size, SpaceLook.Small, new Rectangle(t.X, t.Y + 16, t.Width, Math.Max(1, t.Height - 16)), SpaceLook.Ink, Flags);
    }
}

/// <summary>The lists beside the map: the biggest folders and the kinds of file, or what was picked.</summary>
internal sealed class SpaceSide : Canvas
{
    private const int RowHeight = 22;
    private const TextFormatFlags ToLeft = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    private const TextFormatFlags ToRight = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    private readonly DiskSpaceForm form;
    private readonly List<(Rectangle R, string Tip, Action? Click)> rows = [];

    public SpaceSide(DiskSpaceForm form, ToolTip tips)
    {
        this.form = form;
        ResizeRedraw = true;
        MouseMove += (_, e) =>
        {
            var on = At(e.Location);
            Cursor = on.Click is null ? Cursors.Default : Cursors.Hand;
            var tip = on.Tip ?? "";
            if (tips.GetToolTip(this) != tip) tips.SetToolTip(this, tip);
        };
        MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) At(e.Location).Click?.Invoke(); };
    }

    private (Rectangle R, string Tip, Action? Click) At(Point p) => rows.FirstOrDefault(r => r.R.Contains(p));

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        rows.Clear();
        g.Clear(Theme.Slate);
        if (!form.Done) return;
        var y = 2;
        using var line = new Pen(Theme.Line, 1);
        Rectangle Row(string left, string right, Color ink, int x = 0, int room = 76)
        {
            var r = new Rectangle(0, y, Width, RowHeight);
            TextRenderer.DrawText(g, left, Theme.Ui, new Rectangle(x, y, Width - room - x, RowHeight), ink, ToLeft);
            TextRenderer.DrawText(g, right, Theme.Ui, r, ink, ToRight);
            g.DrawLine(line, 0, y + RowHeight - 1, Width, y + RowHeight - 1);
            y += RowHeight;
            return r;
        }
        if (form.Pick is { } pick)
        {
            const int W = 120;
            var b = new Rectangle(Width - W, y + 1, W - 1, RowHeight - 3);
            Row(pick.Title, "", Theme.TextDim, room: W + 4);
            using (var path = RoundButton.Round(b.X, b.Y, b.Width, b.Height))
            {
                using (var br = new SolidBrush(Theme.SlateRise)) g.FillPath(br, path);
                g.DrawPath(line, path);
            }
            using (var arrow = SpaceIcons.Get("back")) g.DrawImage(arrow, b.X + 6, b.Y + (int)Math.Round((b.Height - 16) / 2.0));
            TextRenderer.DrawText(g, "Back to the list", SpaceLook.Small, new Rectangle(b.X + 24, b.Y, b.Width - 26, b.Height), Theme.Text, ToLeft);
            rows.Add((b, "Back to the biggest folders and the file types", () => form.SetPick(null)));
            if (pick.Nodes.Count == 0) TextRenderer.DrawText(g, pick.Empty, Theme.Ui, new Rectangle(0, y, Width, RowHeight * 3), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            foreach (var n in pick.Nodes)
            {
                if (y + RowHeight > Height) break;
                var r = Row(pick.Text(n), Words.Size(n.Size), n == form.Now || n.Parent == form.Now ? Theme.Amber : n.IsFolder ? Theme.Text : Theme.TextDim);
                rows.Add((r, SpaceLook.Tip(n), () => form.Go(n.IsFolder ? n : n.Parent!)));
            }
            return;
        }
        Row("Biggest in " + form.NowName, "size", Theme.TextDim);
        foreach (var b in form.Now.Biggest())
        {
            var r = Row(b.Text, Words.Size(b.Node.Size), b.Node.IsFolder ? Theme.Text : Theme.TextDim);
            rows.Add((r, SpaceLook.Tip(b.Node), b.Node.IsFolder ? () => form.Go(b.Node) : null));
        }
        y += 8;
        Row("File types", "size", Theme.TextDim);
        foreach (var t in form.Now.FileTypes())
        {
            if (form.ByKind) Make.Fill(g, SpaceLook.Kind(t.Kind), 1, y + 6, 11, 11);
            var r = Row(t.Text, Words.Size(t.Size), Theme.Text, form.ByKind ? 17 : 0);
            // Small files were never named, so that row does nothing.
            if (t.Kind != SpaceNode.Small) rows.Add((r, "Show the biggest files of this kind under this folder", () => form.ShowKind(t.Kind)));
        }
    }
}
