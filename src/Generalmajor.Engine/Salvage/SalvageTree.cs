using System.Globalization;

namespace Generalmajor.Engine;

public enum FileKind { Pictures, Documents, Video, Other }

/// <summary>One file or folder the scan found.</summary>
public sealed class SalvageNode(SalvageNode? parent, bool isDir, string part, string id, string name)
{
    public SalvageNode? Parent => parent;
    public bool IsDir => isDir;
    public string Part => part;
    public string Id => id;
    public string Name => name;
    public long Size { get; init; }
    public string Time { get; init; } = "";
    public FileKind Kind { get; init; }

    /// <summary>P: a partition. L: a lost folder. D: deleted before the format. G: only the name is known.</summary>
    public string Flags { get; init; } = "";

    public string Hint { get; init; } = "";
    public List<SalvageNode> Kids { get; } = [];

    /// <summary>A file's own tick; a folder's follows from its files.</summary>
    public bool Ticked { get; internal set; } = true;

    internal readonly long[] Files = new long[4], TickedFiles = new long[4], Bytes = new long[4], TickedBytes = new long[4];

    public bool IsLost => Flags.Contains('L');
    public bool NameOnly => Flags.Contains('G');
}

/// <summary>What the scan found, all ticked at first. Every folder keeps its counts of each kind.</summary>
public sealed class SalvageTree
{
    public SalvageNode Root { get; } = new(null, true, "", "", "");

    /// <summary>Only this kind is shown and restored; null for all.</summary>
    public FileKind? Filter { get; set; }

    /// <summary>The list the worker wrote: tab-separated P lines (partitions) and N lines (files and folders).</summary>
    public static SalvageTree Load(string file)
    {
        var t = new SalvageTree();
        var lines = File.ReadAllLines(file);
        var parts = lines.Where(l => l.StartsWith("P\t", StringComparison.Ordinal)).Select(l => l.Split('\t')).ToList();
        var tops = new Dictionary<string, SalvageNode>();
        if (parts.Count > 1)
            foreach (var f in parts)
                if (tops.TryAdd(f[1], new(t.Root, true, f[1], "", f[2]) { Flags = "P", Hint = f[6] + " files" })) t.Root.Kids.Add(tops[f[1]]);
        var all = new Dictionary<(string, string), SalvageNode>();
        foreach (var l in lines)
        {
            if (!l.StartsWith("N\t", StringComparison.Ordinal) || l.Split('\t') is not { Length: >= 11 } f || all.ContainsKey((f[1], f[2]))) continue;
            var parent = f[3].Length > 0 && all.TryGetValue((f[1], f[3]), out var p) ? p : tops.GetValueOrDefault(f[1], t.Root);
            var n = new SalvageNode(parent, f[4] == "d", f[1], f[2], f[10])
            {
                Size = f[5].Length > 0 ? long.Parse(f[5], CultureInfo.InvariantCulture) : 0, Time = f[6], Kind = f[7] switch { "pictures" => FileKind.Pictures, "documents" => FileKind.Documents, "video" => FileKind.Video, _ => FileKind.Other },
                Flags = f[8], Hint = f[9],
            };
            all[(f[1], f[2])] = n;
            parent.Kids.Add(n);
        }
        foreach (var n in all.Values.Where(n => !n.IsDir))
            for (var a = n.Parent; a is not null; a = a.Parent)
            {
                a.Files[(int)n.Kind]++;
                a.TickedFiles[(int)n.Kind]++;
                a.Bytes[(int)n.Kind] += n.Size;
                a.TickedBytes[(int)n.Kind] += n.Size;
            }
        return t;
    }

    private static long Sum(long[] of, FileKind? kind) => kind is { } k ? of[(int)k] : of.Sum();

    public long Count(FileKind? kind) => Sum(Root.Files, kind);
    public long Files(SalvageNode n) => Sum(n.Files, Filter);
    public long Bytes(SalvageNode n) => n.IsDir ? Sum(n.Bytes, Filter) : n.Size;
    public long Ticked => Sum(Root.TickedFiles, Filter);
    public long TickedBytes => Sum(Root.TickedBytes, Filter);
    public int LostFolders => Walk(Root).Count(n => n.IsLost);

    private static IEnumerable<SalvageNode> Walk(SalvageNode n) => n.Kids.SelectMany(k => Walk(k).Prepend(k));

    public bool Shown(SalvageNode n) => n.IsDir ? Files(n) > 0 : Filter is null || n.Kind == Filter;

    public bool Checked(SalvageNode n) => n.IsDir ? Files(n) is > 0 and var all && Sum(n.TickedFiles, Filter) == all : n.Ticked;

    /// <summary>Ticks a file, or every shown file under a folder.</summary>
    public void Tick(SalvageNode n, bool on)
    {
        if (n.IsDir)
        {
            foreach (var k in n.Kids) if (k.IsDir || Shown(k)) Tick(k, on);
            return;
        }
        if (n.Ticked == on) return;
        n.Ticked = on;
        for (var a = n.Parent; a is not null; a = a.Parent)
        {
            a.TickedFiles[(int)n.Kind] += on ? 1 : -1;
            a.TickedBytes[(int)n.Kind] += on ? n.Size : -n.Size;
        }
    }

    /// <summary>Partitions, then folders, then the lost folders by number, then files.</summary>
    public IEnumerable<SalvageNode> ShownKids(SalvageNode n) => n.Kids.Where(Shown).OrderBy(k => !k.IsDir ? 3 : k.IsLost ? 2 : k.Flags == "P" ? 0 : 1)
        .ThenBy(k => k.IsLost && int.TryParse(string.Concat(k.Name.Where(char.IsAsciiDigit)), out var i) ? i : 0).ThenBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Every shown file, in the tree's order.</summary>
    public IEnumerable<SalvageNode> ShownFiles(SalvageNode? under = null) => ShownKids(under ?? Root).SelectMany(k => k.IsDir ? ShownFiles(k) : [k]);

    public string Text(SalvageNode n) => n.Flags == "P" ? $"{n.Name}  ({n.Hint})" : n.IsLost ? n.Name + (n.Hint.Length > 0 ? $"  (its name was lost; {n.Hint})" : "") : n.IsDir ? $"{n.Name}  ({Files(n)})" : n.Name;

    public string TickedLine => $"{Ticked} of {Files(Root)} files ticked, {Words.Size(TickedBytes)}" + (Filter is { } k ? $"  ({k.ToString().ToLowerInvariant()} only; Restore in 4 takes only what is shown)" : "");

    /// <summary>What the worker is to restore: one "partition, file" line for each ticked file that is shown.</summary>
    public IReadOnlyList<string> Selection => ShownFiles().Where(f => f.Ticked).Select(f => $"{f.Part}\t{f.Id}").ToList();
}
