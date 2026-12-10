using System.Globalization;
using System.Text.Json;

namespace Generalmajor.Engine;

/// <summary>A copy of every byte of a disk, made by Effigi, that is here now: safer to search than a failing disk.</summary>
/// <param name="To">The disk the copy is on; null when it is the image file <paramref name="Image"/>.</param>
public sealed record TdCopy(DateTime? Made, bool SomeUnread, Disk? To, string Image)
{
    private sealed record Side(string? Identity, string? Key);

    private sealed record Pair(string? Made, string? Mode, Side? Old, Side? New);

    private sealed record Area(long InPos, long Size);

    private sealed record Plan(List<Area>? Areas);

    private static readonly JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true };

    public string Where => To is { } d ? "Disk " + d.Number : "image file " + Path.GetFileName(Image);

    public string MadeText(DateTime today) => Made is not { } m ? "earlier"
        : (m.Date == today.Date ? "today" : m.Date == today.Date.AddDays(-1) ? "yesterday" : "on " + m.ToString("d MMM", CultureInfo.InvariantCulture)) + " at " + m.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What Effigi tells a disk by.</summary>
    internal static string Identity(Disk d, bool layout)
    {
        if (Words.SerialOk(d.Serial)) return "serial:" + d.Serial;
        if (TdDisks.IsImage(d)) return "image:" + d.ImagePath.ToLowerInvariant();
        return $"model:{d.Name}|size:{d.Size}" + (layout ? "|layout:" + string.Join(';', d.Partitions.Select(p => $"{p.Offset}+{p.Size}")) : "");
    }

    /// <summary>A map file of ddrescue's.</summary>
    private static List<(long At, long End, char Kind)> Map(string file)
    {
        if (!File.Exists(file)) return [];
        static long Hex(string s) => long.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.AsSpan(2) : s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return File.ReadLines(file).Where(l => l.Trim() is { Length: > 0 } x && x[0] != '#').Skip(1).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length >= 3)
            .Select(f => (Hex(f[0]), Hex(f[0]) + Hex(f[1]), f[2][0])).ToList();
    }

    /// <summary>Is the copy finished, and did it leave something unread?</summary>
    private static (bool Done, bool Bad) Progress(string folder, Plan plan)
    {
        var (wanted, map) = (Map(Path.Combine(folder, "domain.map")).Where(b => b.Kind == '+').ToList(), Map(Path.Combine(folder, "copy.map")));
        var (domain, good, bad) = (0L, 0L, 0L);
        foreach (var a in plan.Areas ?? [])
            foreach (var d in wanted)
            {
                var (from, to) = (Math.Max(a.InPos, d.At), Math.Min(a.InPos + a.Size, d.End));
                if (to <= from) continue;
                domain += to - from;
                foreach (var m in map)
                {
                    var n = Math.Min(to, m.End) - Math.Max(from, m.At);
                    if (n <= 0) continue;
                    if (m.Kind == '+') good += n;
                    else if (m.Kind is '-' or '/' or '*') bad += n;
                }
            }
        return (domain > 0 && good + bad >= domain, bad > 0);
    }

    private static T? Read<T>(string folder, string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(folder, file)), options);

    /// <summary>The newest finished one of this disk. Nothing when two disks look like the copy.</summary>
    /// <param name="root">Effigi's folder on the stick.</param>
    public static TdCopy? Find(Disk disk, IEnumerable<Disk> usable, string root)
    {
        if (root.Length == 0 || !Directory.Exists(root)) return null;
        foreach (var folder in Directory.GetDirectories(root).OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(Path.Combine(folder, "pair.json")) || Read<Pair>(folder, "pair.json") is not { Mode: "every-byte", Old: { } old, New.Key: { Length: > 0 } key } pair) continue;
                if (old.Identity != Identity(disk, true) && !(old.Key is { Length: > 0 } k && k == Identity(disk, false))) continue;
                if (Read<Plan>(folder, "plan.json") is not { } plan || Progress(folder, plan) is not (true, var bad)) continue;
                DateTime? made = DateTime.TryParse(pair.Made, CultureInfo.InvariantCulture, out var at) ? at : null;
                if (key.StartsWith("image:", StringComparison.Ordinal))
                {
                    if (File.Exists(key[6..])) return new(made, bad, null, key[6..]);
                    continue;
                }
                var match = usable.Where(d => d.Number != disk.Number && (!TdDisks.IsImage(d) || Words.SerialOk(d.Serial)) && Identity(d, false) == key).ToList();
                if (match.Count > 1) return null;
                if (match.Count == 1) return new(made, bad, match[0], "");
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or FormatException or OverflowException) { }
        }
        return null;
    }
}
