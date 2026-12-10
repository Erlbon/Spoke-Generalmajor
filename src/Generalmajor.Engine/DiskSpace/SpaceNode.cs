using System.Globalization;

namespace Generalmajor.Engine;

/// <summary>A line of the "Biggest" list.</summary>
public sealed record SpaceRow(string Text, SpaceNode Node);

/// <summary>A line of "File types".</summary>
public sealed record SpaceType(string Text, long Size, string Kind);

/// <summary>A folder, or a file big enough to be seen, with what it takes up on the disk.</summary>
public sealed class SpaceNode(string name, bool isFolder, SpaceNode? parent = null)
{
    private string? mainKind;

    /// <summary>The kind of a lump, and of a folder whose files were all too small to be named.</summary>
    public const string Small = "Small";

    public string Name => name;
    public bool IsFolder => isFolder;
    public SpaceNode? Parent => parent;

    /// <summary>"This PC", which holds the drives.</summary>
    public bool IsTop { get; init; }

    /// <summary>The block of a folder's small files.</summary>
    public bool IsLump { get; init; }

    public long Size { get; internal set; }

    /// <summary>How many files are in it, at any depth.</summary>
    public long Files { get; internal set; }

    /// <summary>What was big enough to keep, biggest first.</summary>
    public List<SpaceNode> Kids => field ??= [];

    /// <summary>What was too small to keep.</summary>
    public long Lump { get; internal set; }

    public long LumpFiles { get; internal set; }

    /// <summary>Extension and size: the folder's own files, and those of the folders that went into its lump.</summary>
    internal Dictionary<string, long>? Types;

    /// <summary>Folders in it still to be read.</summary>
    internal int Waiting;

    public static SpaceNode ThisPc() => new("This PC", true) { IsTop = true };

    /// <summary>"C:\Users\anna\Videos"; a drive is "C:\".</summary>
    public string Path => IsTop ? "" : parent is null or { IsTop: true } ? (name.EndsWith('\\') ? name : name + '\\') : parent.Path.TrimEnd('\\') + '\\' + name;

    /// <summary>As the map and the lists call it: a drive is "C:".</summary>
    public string ShowName => name is [_, ':'] or [_, ':', '\\'] && char.IsAsciiLetter(name[0]) ? name[..2].ToUpperInvariant() : name;

    /// <summary>The blocks of the map: what was kept, and one for the small files.</summary>
    public List<SpaceNode> Items()
    {
        var all = Kids.Where(k => k.Size > 0).ToList();
        if (Lump <= 0) return all;
        var at = all.FindIndex(k => k.Size < Lump);
        all.Insert(at < 0 ? all.Count : at, new("Small files" + (LumpFiles > 0 ? $" ({LumpFiles.ToString("N0", CultureInfo.InvariantCulture)})" : ""), false, this) { IsLump = true, Size = Lump, Files = LumpFiles });
        return all;
    }

    private SpaceNode? OnlyFolder => isFolder && Lump <= 0 && Kids is [{ IsFolder: true } only] ? only : null;

    /// <summary>The last of a chain of folders that each hold one folder and nothing else.</summary>
    public SpaceNode ChainEnd
    {
        get
        {
            var n = this;
            while (n.OnlyFolder is { } k) n = k;
            return n;
        }
    }

    /// <summary>"Games \ Steam \ steamapps" for a chain.</summary>
    public string ChainName => OnlyFolder is { } k ? ShowName + @" \ " + k.ChainName : ShowName;

    /// <summary>The kind of file that fills most of it.</summary>
    public string MainKind => mainKind ??= IsLump ? Small : !isFolder ? SpaceKinds.Of(SpaceKinds.Extension(name))
        : TypeTotals().GroupBy(t => SpaceKinds.Of(t.Key), t => t.Value).Select(g => (g.Key, Size: g.Sum())).Where(k => k.Size > 0).OrderByDescending(k => k.Size).FirstOrDefault().Key ?? Small;

    /// <summary>Every folder and named file in it, at any depth.</summary>
    private IEnumerable<SpaceNode> Below()
    {
        var todo = new Stack<SpaceNode>([this]);
        while (todo.TryPop(out var n))
        {
            if (!n.IsFolder) continue;
            foreach (var k in n.Kids)
            {
                yield return k;
                todo.Push(k);
            }
        }
    }

    /// <summary>The folders and named files in it whose name holds the text, biggest first.</summary>
    public List<SpaceNode> Find(string text, int max = 200) => text.Length == 0 ? [] : Below().Where(n => n.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).OrderByDescending(n => n.Size).Take(max).ToList();

    public List<SpaceNode> FilesOf(string kind, int max = 200) => Below().Where(n => !n.IsFolder && n.MainKind == kind).OrderByDescending(n => n.Size).Take(max).ToList();

    /// <summary>All of it, biggest first.</summary>
    public List<SpaceNode> All() => Below().Where(n => n.Size > 0).OrderByDescending(n => n.Size).ToList();

    /// <summary>These, and the folders they are in.</summary>
    public static HashSet<SpaceNode> WithFolders(IEnumerable<SpaceNode> nodes)
    {
        var all = new HashSet<SpaceNode>();
        foreach (var x in nodes) for (var n = x; n is { IsTop: false } && all.Add(n); n = n.Parent) { }
        return all;
    }

    /// <summary>The folder of a path under "This PC", or the nearest one above it that was kept.</summary>
    public SpaceNode? At(string path)
    {
        var p = path.TrimEnd('\\');
        var n = Kids.Where(d => d.Path.TrimEnd('\\') is var r && (p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + '\\', StringComparison.OrdinalIgnoreCase))).MaxBy(d => d.Path.Length);
        if (n is null) return null;
        foreach (var part in p[n.Path.TrimEnd('\\').Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (n.Kids.FirstOrDefault(k => k.IsFolder && k.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next) break;
            n = next;
        }
        return n;
    }

    /// <summary>What fills a folder: a folder in it that has kept ones of its own is shown by those ("Ola\Videos").</summary>
    public List<SpaceRow> Biggest(int top = 8)
    {
        var rows = new List<SpaceRow>();
        foreach (var k in Items())
        {
            if (k.IsFolder && k.Kids.Count > 0) rows.AddRange(k.Items().Select(g => new SpaceRow(k.ShowName + '\\' + g.ShowName, g)));
            else rows.Add(new(k.ShowName, k));
        }
        return rows.OrderByDescending(r => r.Node.Size).Take(top).ToList();
    }

    private Dictionary<string, long> TypeTotals()
    {
        var all = new Dictionary<string, long>(Types ?? []);
        foreach (var n in Below())
            if (n.Types is not null)
                foreach (var (e, s) in n.Types) all[e] = all.GetValueOrDefault(e) + s;
        return all;
    }

    /// <summary>"Videos (.mp4 .mkv)": the kinds of file in it, biggest first, each with its two biggest extensions.</summary>
    public List<SpaceType> FileTypes(int top = 6)
    {
        var types = TypeTotals();
        var rows = types.GroupBy(t => SpaceKinds.Of(t.Key)).Select(g =>
        {
            var two = string.Join(' ', g.Where(t => t.Key.Length > 0).OrderByDescending(t => t.Value).Take(2).Select(t => t.Key));
            return new SpaceType(g.Key + (two.Length > 0 ? $" ({two})" : ""), g.Sum(t => t.Value), g.Key);
        }).ToList();
        var rest = Size - types.Values.Sum();
        if (rest > Math.Max(1 << 20, Size * 0.01)) rows.Add(new("Small files", rest, Small));
        return rows.OrderByDescending(r => r.Size).Take(top).ToList();
    }

    /// <summary>A drive that has been read, under "This PC".</summary>
    public void AddDrive(SpaceNode drive) => Take(drive, 0);

    internal void AddType(string ext, long size)
    {
        Types ??= [];
        Types[ext] = Types.GetValueOrDefault(ext) + size;
    }

    /// <summary>A folder that has been read goes into the one that holds it: by itself, or in its lump.</summary>
    internal void Take(SpaceNode kid, long keep)
    {
        (Size, Files) = (Size + kid.Size, Files + kid.Files);
        if (kid.Size >= keep) { Kids.Add(kid); return; }
        (Lump, LumpFiles) = (Lump + kid.Size, LumpFiles + kid.Files);
        if (kid.Types is null) return;
        foreach (var (e, s) in kid.Types) AddType(e, s);
    }

    internal void TakeFile(string file, long size, long keep)
    {
        (Size, Files) = (Size + size, Files + 1);
        AddType(SpaceKinds.Extension(file), size);
        if (size >= keep) Kids.Add(new(file, false, this) { Size = size, Files = 1 });
        else (Lump, LumpFiles) = (Lump + size, LumpFiles + 1);
    }

    internal void Sort() => Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
}

/// <summary>The kinds of file, by extension.</summary>
public static class SpaceKinds
{
    private static readonly Dictionary<string, string> kinds = new[]
    {
        ("Videos", ".mp4 .mkv .avi .mov .wmv .m4v .mpg .mpeg .ts .webm .flv .3gp .vob .m2ts"),
        ("Pictures", ".jpg .jpeg .png .gif .bmp .heic .tif .tiff .raw .cr2 .nef .arw .dng .webp .psd"),
        ("Music", ".mp3 .flac .wav .m4a .aac .ogg .wma .opus .aiff"),
        ("Documents", ".pdf .doc .docx .xls .xlsx .ppt .pptx .txt .odt .rtf .epub .pst .ost .msg .eml .csv"),
        ("Disk images", ".iso .vhd .vhdx .vmdk .vdi .img .wim .esd .qcow2"),
        ("Archives", ".zip .7z .rar .cab .gz .tar .xz .bz2 .msi .msu .appx .msix"),
        ("Programs", ".exe .dll .mui .ocx .drv .so .pak .bin .node .jar .pyd .dylib .asar .rll .pri .msp"),
        ("System", ".sys .dat .log .etl .evtx .db .edb .mdb .sdf .tmp .cache .pf .blf .regtrans-ms"),
        ("AI models", ".safetensors .gguf .onnx .pt .pth .ckpt .h5 .tflite .npz .npy"),
        ("Code", ".lib .a .pdb .obj .o .h .hpp .c .cpp .cs .py .pyc .js .mjs .go .java .class .rs .rb .php .lua .ipynb .map .ps1 .psm1"),
        ("Web", ".html .htm .css .json .xml .yaml .yml .svg .woff .woff2"),
        ("Fonts", ".ttf .otf .ttc .fon"),
    }.SelectMany(k => k.Item2.Split(' ').Select(e => (e, k.Item1))).ToDictionary();

    public static string Of(string ext) => ext.Length == 0 ? "No extension" : kinds.GetValueOrDefault(ext, "Other");

    /// <summary>In lower case; nothing when a name has none, or one of more than 12 letters.</summary>
    public static string Extension(string file) => file.LastIndexOf('.') is > 0 and var x && x < file.Length - 1 && file.Length - x <= 13 ? file[x..].ToLowerInvariant() : "";
}
