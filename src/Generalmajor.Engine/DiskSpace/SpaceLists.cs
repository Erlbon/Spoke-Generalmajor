using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Generalmajor.Engine;

/// <summary>The saved list, as text or for a spreadsheet.</summary>
public static class SpaceList
{
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    public static string Text(SpaceNode n, int max = 5000)
    {
        var all = n.All();
        var b = new StringBuilder();
        b.AppendLine($"Ianitor - Disk space: {(n.IsTop ? n.Name : n.Path)}, {Words.Size(n.Size)}, {n.Files.ToString("N0", inv)} files");
        b.AppendLine($"Written {DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv)}. Size on disk, share of the whole, path. Folders and files under {Words.Size(SpaceReader.MinKeep)} are counted in their folder.");
        b.AppendLine();
        foreach (var k in all.Take(max)) b.AppendLine($"{Words.Size(k.Size),10}  {Share(n, k, "0.0") + '%',6}  {Shown(k)}");
        if (all.Count > max) b.AppendLine($"... and {all.Count - max} more");
        return b.ToString();
    }

    /// <summary>Semicolons between the columns: a Norwegian or German Excel splits on them.</summary>
    public static string Csv(SpaceNode n, int max = 50000)
    {
        var b = new StringBuilder();
        b.AppendLine("size_bytes;share_percent;path;kind");
        foreach (var k in n.All().Take(max)) b.AppendLine($"{k.Size.ToString(inv)};{Share(n, k, "0.00")};\"{Shown(k).Replace("\"", "\"\"")}\";{(k.IsFolder ? "Folder" : k.MainKind)}");
        return b.ToString();
    }

    private static string Share(SpaceNode whole, SpaceNode part, string form) => (100.0 * part.Size / Math.Max(1, whole.Size)).ToString(form, inv);

    private static string Shown(SpaceNode n) => n.IsFolder ? n.Path.TrimEnd('\\') + '\\' : n.Path;

    /// <summary>A name that ends in .csv gets the spreadsheet's list, with the mark by which Excel reads its letters right.</summary>
    public static void Save(SpaceNode n, string file)
    {
        var csv = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(file, csv ? Csv(n) : Text(n), new UTF8Encoding(csv));
    }

    /// <summary>"disk-space-C-Users-2026-12-09.txt".</summary>
    public static string FileName(SpaceNode n) => $"disk-space-{(n.IsTop ? "this-pc" : string.Join('-', n.Path.Split([':', '\\'], StringSplitOptions.RemoveEmptyEntries)))}-{DateTime.Now.ToString("yyyy-MM-dd", inv)}.txt";
}

/// <summary>Which drives are read, and what is said of them.</summary>
public static class SpaceDrives
{
    /// <summary>Those asked for ("C:,D:"), else every local drive with a letter, less the PE's own and CDs. As "C:\".</summary>
    public static IReadOnlyList<string> Roots(string asked)
    {
        var want = asked.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (want.Count > 0) return want;
        return DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && !(Pc.IsPe && d.Name.StartsWith('X')) && Ready(d)).Select(d => d.Name.ToUpperInvariant()).ToList();
    }

    private static string Root(string asked)
    {
        var p = asked.TrimEnd('\\');
        return p is [var l, ':'] && char.IsAsciiLetter(l) ? p.ToUpperInvariant() + '\\' : Path.GetFullPath(p);
    }

    private static bool Ready(DriveInfo d)
    {
        try { return d.IsReady; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static T Look<T>(string root, T otherwise, Func<DriveInfo, T> look)
    {
        if (root is not [var l, ':', '\\'] || !char.IsAsciiLetter(l)) return otherwise;
        try { return new DriveInfo(root) is { IsReady: true } d ? look(d) : otherwise; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return otherwise; }
    }

    /// <summary>What Windows says is used on a drive; 0 for a folder.</summary>
    public static long Used(string root) => Look(root, 0L, d => d.TotalSize - d.TotalFreeSpace);

    /// <summary>"C: (460 GB, 31 GB free)".</summary>
    public static string Text(SpaceNode drive) => Look(drive.Name, drive.ShowName, d => $"{drive.ShowName} ({Words.Size(d.TotalSize)}, {Words.Size(d.AvailableFreeSpace)} free)");

    /// <summary>What to say of a drive that could not be read, or not all of it; else nothing.</summary>
    public static string Missed(string root, string error, int unread, long notShown, bool isAdmin)
    {
        var name = root.TrimEnd('\\');
        if (error.Length > 0) return $"{name} could not be read ({error.TrimEnd('.')}). Open in WinDirStat reads it another way.";
        if (unread == 0) return "";
        return $"Part of {name} could not be read ({(unread == 1 ? "1 folder" : unread.ToString("N0", CultureInfo.InvariantCulture) + " folders")}){(notShown >= SpaceReader.MinKeep ? $": {Words.Size(notShown)} of what is used is not shown" : "")}."
            + (isAdmin ? "" : " An administrator can read more.");
    }
}

/// <summary>The other programs the window can open.</summary>
public static class SpacePrograms
{
    /// <summary>"" when it is not here.</summary>
    private static string Find(string name, string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } told) return File.Exists(told) ? told : "";
        var tools = Path.Combine(AppContext.BaseDirectory, "tools");
        return new[] { Path.Combine(tools, name, name + ".exe"), Path.Combine(tools, name + ".exe"), $@"{Environment.GetEnvironmentVariable("SystemDrive")}\Program Files\{name}\{name}.exe" }.FirstOrDefault(File.Exists) ?? "";
    }

    public static string WinDirStat => Find("WinDirStat", "IANITOR_WINDIRSTAT");

    public static string Dossier => Find("Dossier", "IANITOR_DOSSIER");

    /// <summary>Windows' own, where Dossier is not. A Windows PE has none.</summary>
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") is var p && File.Exists(p) ? p : "";

    /// <summary>A path on a command line: a drive bare, a folder in quotes without its last backslash, which would hide the quote.</summary>
    public static string Argument(SpaceNode n) => n.Path is [_, ':', '\\'] drive ? drive : $"\"{n.Path.TrimEnd('\\')}\"";
}

/// <summary>A list that gdu saved (its JSON): pictures and tests draw from it.</summary>
public static class GduList
{
    public static SpaceNode Read(string file, SpaceNode? top = null)
    {
        using var d = JsonDocument.Parse(File.ReadAllBytes(file), new() { MaxDepth = 1000 });
        return Folder(d.RootElement[3], top, SpaceReader.MinKeep);
    }

    private static long Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetInt64() : 0;

    private static SpaceNode Folder(JsonElement e, SpaceNode? parent, long keep)
    {
        var n = new SpaceNode(e[0].GetProperty("name").GetString()!, true, parent);
        // gdu 6 tells each folder's total; ncdu does not.
        var total = Number(e[0], "gdu_dsize");
        if (parent is null or { IsTop: true }) keep = Math.Max(keep, total / 250000);
        foreach (var x in e.EnumerateArray().Skip(1))
        {
            if (x.ValueKind == JsonValueKind.Array) { n.Take(Folder(x, n, keep), keep); continue; }
            var (name, size) = (x.GetProperty("name").GetString()!, Number(x, "dsize"));
            // Already summed: small files, or (as Ianitor reads gdu 6) those too small to be told apart.
            if (x.TryGetProperty("ianitor_lump", out _)) n.Take(new(name, false, n) { Size = size, Files = Number(x, "count") }, long.MaxValue);
            else if (total > 0 && size < 1_000_000) n.Take(new(name, false, n) { Size = size, Files = 1 }, long.MaxValue);
            else n.TakeFile(name, size, keep);
        }
        n.Sort();
        return n;
    }
}
