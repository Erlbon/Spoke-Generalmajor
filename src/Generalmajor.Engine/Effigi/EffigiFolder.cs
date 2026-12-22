using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>The folder of one pair of disks: its map, its log and both disks' saved partition tables. The same pair goes on from it.</summary>
public static class EffigiFolder
{
    public sealed class Side { public string Identity { get; set; } = ""; public string Key { get; set; } = ""; public string Model { get; set; } = ""; public string Serial { get; set; } = ""; public string UniqueId { get; set; } = ""; public long Size { get; set; } public int Number { get; set; } public string Style { get; set; } = ""; }

    public sealed class Pair { public string Made { get; set; } = ""; public string Mode { get; set; } = ""; public Side Old { get; set; } = new(); public Side New { get; set; } = new(); }

    public sealed record Info(string Folder, DateTime? Made, int Pct, long Rescued, long Bad, bool Done, bool EveryByte);

    private static readonly JsonSerializerOptions json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string Mode(bool everyByte) => everyByte ? "every-byte" : "used";

    /// <summary>On the stick, else in this program's own folder; a test's beside its disks. Empty in IanitorPE without its stick.</summary>
    public static string Root(IStorage storage)
    {
        if (storage is FakeStorage f) return Path.Combine(Path.GetDirectoryName(f.File_)!, "copies");
        if (Stick.Letters().FirstOrDefault() is { } l) return l + @":\ianitorpe\copies";
        return Pc.IsPe ? "" : Path.Combine(Path.GetDirectoryName(Pc.LogDir)!, "copies");
    }

    public static string Safe(string s)
    {
        s = Regex.Replace(s, "[^A-Za-z0-9_-]", "");
        return s.Length == 0 ? "noserial" : s.Length > 24 ? s[^24..] : s;
    }

    private static Pair? Read(string folder)
    {
        try { return JsonSerializer.Deserialize<Pair>(File.ReadAllText(Path.Combine(folder, "pair.json")), json); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The newest folder of exactly this pair, copied in the same way; or "".</summary>
    public static string Find(string root, EffigiDisk old, EffigiDisk to, bool everyByte) =>
        root.Length == 0 || !Directory.Exists(root) ? "" : Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.Ordinal)
            .FirstOrDefault(d => Read(d) is { } p && (p.Mode.Length > 0 ? p.Mode : "used") == Mode(everyByte) && p.Old.Identity == old.Identity && p.New.Key == to.Key && SameId(p.Old, old) && SameId(p.New, to)) ?? "";

    /// <summary>Two disks without a serial can be alike in all else: only Windows' own ID says that this one holds what the map calls copied.</summary>
    private static bool SameId(Side saved, EffigiDisk d) => !d.NeedsUniqueId || (d.Disk.UniqueId.Length > 0 && saved.UniqueId == d.Disk.UniqueId);

    public static string Make(string root, EffigiDisk old, EffigiDisk to, bool everyByte)
    {
        var name = $"{DateTime.Now:yyyyMMdd-HHmm}-{Safe(old.Serial)}-{Safe(to.Serial)}";
        var f = Path.Combine(root, name);
        for (var i = 2; Directory.Exists(f); i++) f = Path.Combine(root, $"{name}-{i}");
        Directory.CreateDirectory(f);
        static Side Of(EffigiDisk d) => new() { Identity = d.Identity, Key = d.Key, Model = d.Model, Serial = d.Serial, UniqueId = d.Disk.UniqueId, Size = d.Size, Number = d.Number, Style = d.Style };
        File.WriteAllText(Path.Combine(f, "pair.json"), JsonSerializer.Serialize(new Pair { Made = DateTime.Now.ToString("s"), Mode = Mode(everyByte), Old = Of(old), New = Of(to) }, json));
        return f;
    }

    /// <summary>After the copy the To disk holds partitions: one without a serial is told by them from now on.</summary>
    internal static void SayNew(string folder, EffigiDisk to)
    {
        if (Read(folder) is not { } p) return;
        p.New.Identity = to.Identity;
        File.WriteAllText(Path.Combine(folder, "pair.json"), JsonSerializer.Serialize(p, json));
    }

    public static Info? About(string folder)
    {
        if (folder.Length == 0 || Read(folder) is not { } p) return null;
        DateTime? made = DateTime.TryParse(p.Made, CultureInfo.InvariantCulture, out var t) ? t : null;
        var none = new Info(folder, made, 0, 0, 0, false, p.Mode == "every-byte");
        try
        {
            var domain = EffigiMap.Load(Path.Combine(folder, "domain.map"), p.Old.Size).Runs("+");
            var g = EffigiProgress.Of(EffigiMap.Load(Path.Combine(folder, "copy.map"), p.Old.Size), domain);
            return none with { Pct = g.Pct, Rescued = g.Rescued, Bad = g.Bad, Done = g is { Domain: > 0, Todo: <= 0 } };
        }
        catch (Exception e) when (e is IOException or EffigiException or UnauthorizedAccessException) { return none; }
    }

    internal static void WritePlan(string folder, EffigiPlan plan) =>
        File.WriteAllText(Path.Combine(folder, "plan.json"), JsonSerializer.Serialize(new { plan.Areas, plan.Notes, RecoveryMove = plan.Move, plan.DomainBytes, plan.EveryByte }, json));
}
