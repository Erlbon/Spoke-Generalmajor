using System.Globalization;
using System.Text;

namespace Generalmajor.Engine;

/// <summary>Bytes of the From disk, from the first to just before the last.</summary>
public readonly record struct EffigiRun(long Start, long End)
{
    public long Length => End - Start;

    /// <summary>In order, those that touch made one. With a gap, those that nearly touch too.</summary>
    public static List<EffigiRun> Merge(IEnumerable<EffigiRun> runs, long gap = 0)
    {
        var all = new List<EffigiRun>();
        foreach (var r in runs.Where(r => r.Length > 0).OrderBy(r => r.Start))
        {
            if (all.Count > 0 && r.Start - all[^1].End <= gap) all[^1] = all[^1] with { End = Math.Max(all[^1].End, r.End) };
            else all.Add(r);
        }
        return all;
    }

    /// <summary>What the two lists, both in order, have in common.</summary>
    public static List<EffigiRun> Common(IReadOnlyList<EffigiRun> a, IReadOnlyList<EffigiRun> b)
    {
        var all = new List<EffigiRun>();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            var (s, e) = (Math.Max(a[i].Start, b[j].Start), Math.Min(a[i].End, b[j].End));
            if (e > s) all.Add(new(s, e));
            if (a[i].End < b[j].End) i++; else j++;
        }
        return all;
    }

    public static long Sum(IEnumerable<EffigiRun> runs) => runs.Sum(r => r.Length);
}

/// <summary>What is copied, in ddrescue's own map-file format: + copied, - bad, / and * failed and not yet split, ? not tried.</summary>
public sealed class EffigiMap
{
    private readonly record struct Block(long Start, long End, char State);

    private readonly List<Block> blocks;
    private readonly Lock gate = new();

    public EffigiMap(long size) => (Size, blocks) = (size, size > 0 ? [new(0, size, '?')] : []);

    public long Size { get; }

    public void Set(long start, long end, char state)
    {
        (start, end) = (Math.Max(0, start), Math.Min(end, Size));
        if (end <= start) return;
        lock (gate)
        {
            var (i, j) = (At(start), At(end - 1));
            var pieces = new List<Block>();
            void Add(Block b)
            {
                if (b.End <= b.Start) return;
                if (pieces.Count > 0 && pieces[^1].State == b.State) pieces[^1] = pieces[^1] with { End = b.End };
                else pieces.Add(b);
            }
            var (from, to) = (Math.Max(0, i - 1), Math.Min(blocks.Count - 1, j + 1));
            for (var k = from; k < i; k++) Add(blocks[k]);
            Add(blocks[i] with { End = start });
            Add(new(start, end, state));
            Add(blocks[j] with { Start = end });
            for (var k = j + 1; k <= to; k++) Add(blocks[k]);
            blocks.RemoveRange(from, to - from + 1);
            blocks.InsertRange(from, pieces);
        }
    }

    private int At(long pos)
    {
        var (lo, hi) = (0, blocks.Count - 1);
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (blocks[mid].Start <= pos) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    public List<EffigiRun> Runs(string states)
    {
        lock (gate) return EffigiRun.Merge(blocks.Where(b => states.Contains(b.State)).Select(b => new EffigiRun(b.Start, b.End)));
    }

    public List<(long Start, long End, char State)> Blocks() { lock (gate) return blocks.Select(b => (b.Start, b.End, b.State)).ToList(); }

    public void Save(string file, string heading = "Mapfile. Made by Effigi, in GNU ddrescue's format.", char status = '?')
    {
        var b = new StringBuilder("# " + heading + "\n# current_pos  current_status  current_pass\n0x00000000     " + status + "               1\n#      pos        size  status\n");
        foreach (var (start, end, state) in Blocks()) b.Append(CultureInfo.InvariantCulture, $"0x{start:X8}  0x{end - start:X8}  {state}\n");
        File.WriteAllText(file + ".tmp", b.ToString());
        File.Move(file + ".tmp", file, true);
    }

    public static EffigiMap Load(string file, long size)
    {
        var map = new EffigiMap(size);
        try
        {
            foreach (var line in File.ReadLines(file).Where(l => l.Trim() is { Length: > 0 } t && t[0] != '#').Skip(1))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var (at, n) = (Convert.ToInt64(f[0], 16), Convert.ToInt64(f[1], 16));
                if (at < 0 || n < 0 || n > size - at || f[2] is not ("+" or "-" or "/" or "*" or "?")) throw new FormatException(line);
                map.Set(at, at + n, f[2][0]);
            }
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new EffigiException($"The progress file of this copy is damaged ({Path.GetFileName(file)}), so it cannot go on. Press Start fresh to copy from the beginning.");
        }
        return map;
    }
}

/// <summary>How far a copy is, from its map and the areas it is to copy.</summary>
public sealed record EffigiProgress(long Domain, long Rescued, long Bad)
{
    public long Todo => Domain - Rescued - Bad;
    public int Pct => Domain > 0 ? (int)(100.0 * (Rescued + Bad) / Domain) : 0;

    public static EffigiProgress Of(EffigiMap map, IReadOnlyList<EffigiRun> domain) =>
        new(EffigiRun.Sum(domain), EffigiRun.Sum(EffigiRun.Common(map.Runs("+"), domain)), EffigiRun.Sum(EffigiRun.Common(map.Runs("-/*"), domain)));
}
