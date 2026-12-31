using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Generalmajor.Engine;
using Roda.Common;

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

/// <summary>What the map and the lists share.</summary>
internal static class SpaceLook
{
    // The blocks' own colours, the same on a dark and a light window: what is written on them is always dark.
    private static readonly SolidColorBrush[] folders = Colours(0xE8A33D, 0x9FB7E0, 0xB9A7D6, 0x8FC79A, 0xE0A3A3, 0xD6C27A, 0x7FC4C4, 0xC9A3C9);

    public static readonly SolidColorBrush Grey = Colours(0xA5ACBA)[0], Ink = Colours(0x12171F)[0];

    private static readonly Dictionary<string, SolidColorBrush> kinds = new (string Kind, int Colour)[]
    {
        ("Videos", 0xE07B6A), ("Pictures", 0xE8C35A), ("Music", 0xC3A6DA), ("Documents", 0x9FB7E0), ("Disk images", 0x7FC4C4), ("Archives", 0xD6A57A), ("Programs", 0x8FC79A), ("System", 0xB4BCCB),
        ("AI models", 0xE8A33D), ("Code", 0xC9A3C9), ("Web", 0xA3C9E0), ("Fonts", 0xD8B4A0), ("No extension", 0xC8BFA8), ("Other", 0xD9D4C7),
    }.ToDictionary(k => k.Kind, k => Colours(k.Colour)[0]);

    public static readonly Face Bold = new(RodaFonts.Text, RodaFonts.MediumSize, FontWeights.SemiBold);

    private static SolidColorBrush[] Colours(params int[] all) => all.Select(c => Palette.Plain(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c))).ToArray();

    public static SolidColorBrush Kind(string kind) => kinds.GetValueOrDefault(kind, Grey);

    public static SolidColorBrush Of(SpaceNode n, int i, bool byKind) => n.IsLump ? Grey : byKind ? Kind(n.MainKind) : folders[i % folders.Length];

    public static SolidColorBrush Tint(SolidColorBrush c, double white) => Theme.Mix(c, Brushes.White, white);

    /// <summary>A file's or folder's name as it is; only "Small files" is the program's own.</summary>
    public static string Shown(string text, SpaceNode n) => n.IsLump ? text.Replace(n.ShowName, RodaLanguage.Text(n.ShowName)) : text;

    public static string Tip(SpaceNode n)
    {
        var (size, files) = (Words.Size(n.Size), n.Files.ToString("N0", CultureInfo.InvariantCulture));
        return n.IsLump ? $"{size} in {files} small files and folders in {n.Parent!.Path}."
            : n.IsFolder ? $"{n.Path}\r\n{size}, {files} files. Click to go into it."
            : $"{n.Path}\r\n{size}, a file.";
    }
}

/// <summary>A drawing whose parts have their own tips and clicks.</summary>
internal abstract class SpaceView : FrameworkElement
{
    private string said = "";

    protected SpaceView()
    {
        ClipToBounds = true;
        MouseMove += (_, e) =>
        {
            var (tip, click) = At(e.GetPosition(this));
            Cursor = click is null ? null : Cursors.Hand;
            if (tip == said) return;
            said = tip;
            ToolTip = tip.Length > 0 ? tip : null;
        };
        MouseLeftButtonUp += (_, e) => At(e.GetPosition(this)).Click?.Invoke();
    }

    protected abstract (string Tip, Action? Click) At(Point p);
}

/// <summary>The map: each folder a block as big as what it holds, with its own folders inside it.</summary>
internal sealed class SpaceMap(DiskSpaceWindow form) : SpaceView
{
    private readonly List<(Rect R, SpaceNode To, int Depth)> hits = [];

    protected override (string Tip, Action? Click) At(Point p)
    {
        // An inner block before the one it sits in.
        var n = hits.Where(h => h.R.Contains(p)).OrderByDescending(h => h.Depth).FirstOrDefault().To;
        return n is null ? ("", null) : (SpaceLook.Tip(n), n.IsFolder ? () => form.Go(n) : null);
    }

    protected override void OnRender(DrawingContext g)
    {
        hits.Clear();
        g.DrawRectangle(Theme.Slate, null, new(RenderSize));
        var items = form.Done ? form.Now.Items() : [];
        if (items.Count == 0)
        {
            g.Write(RodaLanguage.Text(form.Done ? form.Nothing : form.Message), Theme.Ui, new(RenderSize), Theme.TextDim, this, TextAlignment.Center, wrap: true);
            return;
        }
        var blocks = Treemap.Layout(items.Select(n => n.Size).ToList(), 0, 0, (float)ActualWidth, (float)ActualHeight);
        for (var i = 0; i < items.Count; i++)
        {
            var (n, r) = (items[i], blocks[i]);
            var c = SpaceLook.Of(n, i, form.ByKind);
            Block(g, new(r.X, r.Y, r.Width, r.Height), n, c, Theme.Slate, 0);
            // The biggest folders' own folders inside them.
            if (!n.IsFolder || n.ChainEnd is var end && end.Kids.Count == 0 || r is not { Width: >= 90, Height: >= 70 }) continue;
            var kids = end.Items();
            var inner = Treemap.Layout(kids.Select(k => k.Size).ToList(), r.X + 6, r.Y + 40, r.Width - 12, r.Height - 46);
            for (var j = 0; j < kids.Count; j++)
                Block(g, new(inner[j].X, inner[j].Y, inner[j].Width, inner[j].Height), kids[j], kids[j].IsLump ? SpaceLook.Tint(SpaceLook.Grey, 0.3) : SpaceLook.Tint(form.ByKind ? SpaceLook.Of(kids[j], j, true) : c, 0.4), c, 1);
        }
    }

    /// <summary>The name in bold and the size under it, or both on one line when it is low. A chain of single folders is one block.</summary>
    private void Block(DrawingContext g, Rect r, SpaceNode n, Brush fill, Brush edge, int depth)
    {
        if (r.Width < 2 || r.Height < 2) return;
        var shape = DecoGeometry.Chamfer(r, new(Math.Min(4, Math.Min(r.Width, r.Height) / 2)), new(0));
        g.DrawGeometry(fill, new(edge, 2), shape);
        if (form.Pick is { } pick)
        {
            // What was found stands out: an amber edge, and the rest dimmed.
            if (pick.Marked.Contains(n)) g.DrawGeometry(null, new(Theme.Amber, 3), shape);
            else g.DrawGeometry(Theme.Clear(Theme.SlateDark, 150), null, shape);
        }
        hits.Add((r, n.ChainEnd, depth));
        if (r.Width < 34 || r.Height < 18) return;
        var (name, size) = (SpaceLook.Shown(n.ChainName, n), Words.Size(n.Size));
        var low = r.Height < 40;
        g.Write(low ? name + "  " + size : name, SpaceLook.Bold, new(r.X + 6, r.Y + 2, r.Width - 10, low ? r.Height - 4 : 18), SpaceLook.Ink, this);
        if (!low) g.Write(size, Theme.Small, new(r.X + 6, r.Y + 20, r.Width - 10, 16), SpaceLook.Ink, this);
    }
}

/// <summary>The lists beside the map: the biggest folders and the kinds of file, or what was picked.</summary>
internal sealed class SpaceSide(DiskSpaceWindow form) : SpaceView
{
    private const double RowHeight = 24;

    private readonly List<(Rect R, string Tip, Action? Click)> rows = [];

    protected override (string Tip, Action? Click) At(Point p)
    {
        var on = rows.FirstOrDefault(r => r.R.Contains(p));
        return (on.Tip ?? "", on.Click);
    }

    protected override void OnRender(DrawingContext g)
    {
        rows.Clear();
        g.DrawRectangle(Theme.Slate, null, new(RenderSize));
        if (!form.Done) return;
        var (y, width) = (2.0, ActualWidth);
        Rect Row(string left, string right, Brush ink, double x = 0, double room = 76)
        {
            var r = new Rect(0, y, width, RowHeight);
            g.Write(left, Theme.Ui, new(x, y, Math.Max(0, width - room - x), RowHeight), ink, this);
            g.Write(right, Theme.Ui, r, ink, this, TextAlignment.Right);
            g.Fill(Theme.Line, new(0, y + RowHeight - 1, width, 1));
            y += RowHeight;
            return r;
        }
        if (form.Pick is { } pick)
        {
            const double W = 124;
            var b = new Rect(Math.Max(0, width - W), y, W - 1, RowHeight - 3);
            Row(RodaLanguage.Text(pick.Title), "", Theme.TextDim, room: W + 4);
            g.DrawGeometry(Theme.SlateRise, new(Theme.Line, 1), DecoGeometry.Chamfer(b, new(4), new(0.5)));
            g.DrawImage(Icons.Get("back"), new(b.X + 6, b.Y + 3, 15, 15));
            g.Write(RodaLanguage.Text("Back to the list"), Theme.Small, new(b.X + 26, b.Y, b.Width - 28, b.Height), Theme.Text, this);
            rows.Add((b, "Back to the biggest folders and the file types", () => form.SetPick(null)));
            if (pick.Nodes.Count == 0) g.DrawText(Paint.Words(RodaLanguage.Text(pick.Empty), Theme.Ui, Theme.TextDim, this, width, wrap: true), new(0, y + 4));
            foreach (var n in pick.Nodes)
            {
                if (y + RowHeight > ActualHeight) break;
                var r = Row(pick.Text(n), Words.Size(n.Size), n == form.Now || n.Parent == form.Now ? Theme.Amber : n.IsFolder ? Theme.Text : Theme.TextDim);
                rows.Add((r, SpaceLook.Tip(n), () => form.Go(n.IsFolder ? n : n.Parent!)));
            }
            return;
        }
        Row(RodaLanguage.Text("Biggest in " + form.NowName), RodaLanguage.Text("size"), Theme.TextDim);
        foreach (var b in form.Now.Biggest())
        {
            var r = Row(SpaceLook.Shown(b.Text, b.Node), Words.Size(b.Node.Size), b.Node.IsFolder ? Theme.Text : Theme.TextDim);
            rows.Add((r, SpaceLook.Tip(b.Node), b.Node.IsFolder ? () => form.Go(b.Node) : null));
        }
        y += 8;
        Row(RodaLanguage.Text("File types"), RodaLanguage.Text("size"), Theme.TextDim);
        foreach (var t in form.Now.FileTypes())
        {
            if (form.ByKind) g.Fill(SpaceLook.Kind(t.Kind), new(1, y + 6, 11, 11));
            var r = Row(RodaLanguage.Text(t.Text), Words.Size(t.Size), Theme.Text, form.ByKind ? 17 : 0);
            // Small files were never named, so that row does nothing.
            if (t.Kind != SpaceNode.Small) rows.Add((r, "Show the biggest files of this kind under this folder", () => form.ShowKind(t.Kind)));
        }
    }
}
