namespace Generalmajor.Engine;

/// <summary>A partition of the table TestDisk would write.</summary>
public sealed class TdTick(TdPart part, bool inTable, int dropNo)
{
    public TdPart Part => part;

    /// <summary>It is in the disk's table now, so there is nothing to tick.</summary>
    public bool InTable => inTable;

    /// <summary>Its number in TestDisk's own list, by which it can be left out; 0 when not known.</summary>
    public int DropNo => dropNo;

    public bool On { get; set; } = true;

    /// <summary>Why it starts unticked.</summary>
    public string Why { get; internal set; } = "";
}

public static class TdTable
{
    /// <summary>A missing find starts ticked, unless it overlaps what is in the table (or ticked before it), or TestDisk itself would leave it out.</summary>
    public static IReadOnlyList<TdTick> Plan(TdLog log)
    {
        (int No, char Status, long Start, long Size) Listed(TdPart p) => log.Structure.Find(s => s.Start == p.Start && s.Size == p.Size);
        var all = log.Proposed.Select(p => new TdTick(p, log.Current.Exists(c => c.Key == p.Key), Listed(p).No)).ToList();
        var taken = all.Where(t => t.InTable).Select(t => t.Part).ToList();
        foreach (var t in all.Where(t => !t.InTable))
        {
            if (taken.Find(t.Part.Overlaps) is { } hit) (t.On, t.Why) = (false, $"Left out: it overlaps {hit.Name}, so both cannot be in the table. Tick it to write it instead.");
            else if (Listed(t.Part).Status == 'D') (t.On, t.Why) = (false, "Left out: TestDisk itself does not want it in the table. Tick it to write it anyway.");
            else taken.Add(t.Part);
        }
        return all;
    }

    /// <summary>The first two that overlap, or nothing.</summary>
    public static string Overlap(IReadOnlyList<TdPart> parts)
    {
        for (var i = 0; i < parts.Count; i++)
            for (var k = i + 1; k < parts.Count; k++)
                if (parts[i].Overlaps(parts[k])) return $"{parts[i].Name} and {parts[k].Name}";
        return "";
    }

    /// <summary>Those of <paramref name="parts"/> that <paramref name="table"/> does not hold.</summary>
    public static IReadOnlyList<TdPart> NotIn(IEnumerable<TdPart> parts, IEnumerable<TdPart> table)
    {
        var keys = table.Select(p => p.Key).ToHashSet();
        return parts.Where(p => !keys.Contains(p.Key)).ToList();
    }
}
