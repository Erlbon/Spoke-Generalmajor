namespace Generalmajor.Engine;

/// <summary>One piece of the copy. In: where it is on the From disk. Out: where it goes on the To disk.</summary>
public sealed record EffigiArea(string Name, string Kind, int PartIndex, long InPos, long Size, long OutPos, string Note)
{
    public long Used { get; init; } = Size;

    /// <summary>Only these bytes of it are copied.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<EffigiRun> Runs { get; init; } = [new(InPos, InPos + Size)];
}

public sealed record EffigiMove(int Index, long From, long To, long Size);

/// <summary>What gets copied, where to and in which order.</summary>
public sealed class EffigiPlan
{
    public const long MiB = 1 << 20;

    public bool Ok { get; private set; }
    public string Message { get; private set; } = "";
    public IReadOnlyList<EffigiArea> Areas { get; private set; } = [];
    public IReadOnlyList<EffigiRun> Domain { get; private set; } = [];
    public long DomainBytes => EffigiRun.Sum(Domain);
    public EffigiPart? Windows { get; private set; }
    public EffigiMove? Move { get; private set; }
    public List<string> Notes { get; } = [];
    public bool EveryByte { get; private init; }

    /// <param name="used">The used space of one NTFS partition.</param>
    public static EffigiPlan Make(EffigiDisk old, EffigiDisk to, bool everyByte, Func<EffigiPart, EffigiNtfs.Used> used, bool? pe = null)
    {
        var plan = new EffigiPlan { EveryByte = everyByte };
        if (EffigiDisk.NewWhy(old, to, pe) is { Count: > 0 } why) { plan.Message = string.Join(' ', why); return plan; }
        if (everyByte)
        {
            plan.Notes.Add("Every byte (for TestDisk): the whole disk is copied as it is, also its empty space. Nothing is changed on the copy afterwards.");
            if (old.Size % old.Sector != 0) { plan.Message = "The From disk's size does not line up with its sector size, so this tool cannot copy it. Nothing was written."; return plan; }
            plan.Areas = [new("Whole disk, every byte", "whole", 0, 0, old.Size, 0, "every byte, also the empty space")];
        }
        else
        {
            var areas = plan.Pieces(old, to, used);
            foreach (var a in areas)
            {
                if (a.InPos % old.Sector != 0 || a.Size % old.Sector != 0 || a.OutPos % old.Sector != 0) { plan.Message = a.Name + " is laid out in a way this tool cannot copy (it does not line up with the disk's sector size). Nothing was written."; return plan; }
                if (a.InPos + a.Size > old.Size) { plan.Message = a.Name + " goes past the end of the From disk, so this tool cannot copy it. Nothing was written."; return plan; }
                if (a.OutPos + a.Size > to.Size) { plan.Message = a.Name + " would go past the end of the To disk. Choose a bigger disk. Nothing was written."; return plan; }
            }
            plan.Areas = areas;
        }
        plan.Domain = EffigiRun.Merge(plan.Areas.SelectMany(a => a.Runs));
        plan.Ok = true;
        plan.Message = everyByte ? $"Ready: every byte, {Words.Size(plan.DomainBytes)}, in 1 area." : $"Ready: {Words.Size(plan.DomainBytes)} to copy in {plan.Areas.Count}{(plan.Areas.Count == 1 ? " area." : " areas.")}";
        return plan;
    }

    /// <summary>Where a recovery partition goes that is the last one: to the end of a bigger disk, so that Windows can grow into the space before it.</summary>
    public static EffigiMove? MoveOf(EffigiDisk old, EffigiDisk to)
    {
        if (old.Style != "GPT" || old.Parts.Count < 2 || to.Size <= old.Size || to.IsImageTarget) return null;
        var last = old.Parts.MaxBy(p => p.Offset)!;
        if (last.Kind != "recovery") return null;
        var entries = (old.Table.EntryCount * (long)old.Table.EntrySize + old.Sector - 1) / old.Sector;
        var usable = to.Size / old.Sector - entries - 2;
        var at = ((usable + 1) * old.Sector - last.Size) / MiB * MiB;
        return at > last.Offset ? new(last.Index, last.Offset, at, last.Size) : null;
    }

    private List<EffigiArea> Pieces(EffigiDisk old, EffigiDisk to, Func<EffigiPart, EffigiNtfs.Used> used)
    {
        if (old.Style == "RAW" || old.Parts.Count == 0) Notes.Add("The From disk has no partition table that can be read: the whole disk is copied.");
        if (old.Parts.Any(p => p.Kind == "dynamic")) Notes.Add("Dynamic disk: copied whole, partition by partition as Windows recorded them.");
        var parts = old.Parts.OrderBy(p => p.Offset).ToList();
        if (parts.Count == 0) return [new("Whole disk", "whole", 0, 0, old.Size, 0, "")];
        var areas = new List<EffigiArea>();
        if (parts[0].Offset > 0) areas.Add(new("Partition table and boot code", "head", 0, 0, parts[0].Offset, 0, ""));
        Move = MoveOf(old, to);
        if (old.Style == "MBR" && parts[^1].Kind == "recovery") Notes.Add("MBR disk: the recovery partition stays where it is (moving it is only built for GPT); C: grows only if it is the last partition.");
        var ntfsData = parts.Where(p => p.Kind == "data" && p.IsNtfs).ToList();
        Windows = ntfsData.FirstOrDefault(p => HasWindows(old, p)) ?? ntfsData.OrderByDescending(p => p.Size).FirstOrDefault();
        var order = new List<EffigiPart>();
        if (Windows is not null) order.Add(Windows);
        order.AddRange(parts.Where(p => p.Kind == "efi"));
        order.AddRange(parts.Where(p => p.Kind == "recovery"));
        order.AddRange(parts.Where(p => !order.Contains(p)).ToList());
        foreach (var p in order)
        {
            var moved = Move?.Index == p.Index;
            var a = new EffigiArea(p.Label, "part", p.Index, p.Offset, p.Size, moved ? Move!.To : p.Offset, moved ? "copied whole, to the end of the To disk" : "copied whole");
            if (p.IsNtfs && old.WholeOnly) a = a with { Note = "NTFS in a .img file: copied whole" };
            else if (p.IsNtfs)
            {
                var u = used(p);
                a = a with { Note = u.Message + (moved ? ", to the end of the To disk" : "") };
                if (u.Ok) a = a with { Runs = u.Runs, Used = u.Bytes };
            }
            else if (p.Fs.Length > 0 && p.Kind != "msr") a = a with { Note = p.Fs + ": copied whole" };
            areas.Add(a);
        }
        // An image is the From disk exactly: also the spare table after the last partition, which a disk gets anew.
        var end = parts.Max(p => p.Offset + p.Size);
        if (to.IsImageTarget && end < old.Size) areas.Add(new("Backup partition table", "tail", 0, end, old.Size - end, end, "copied whole"));
        return areas;
    }

    private static bool HasWindows(EffigiDisk disk, EffigiPart part) =>
        !disk.IsFile && disk.Disk.Partitions.FirstOrDefault(x => x.Offset == part.Offset) is { Letter.Length: > 0 } live && File.Exists(live.Letter + @":\Windows\System32\config\SYSTEM");

    public EffigiMap DomainMap(long size)
    {
        var map = new EffigiMap(size);
        foreach (var r in Domain) map.Set(r.Start, r.End, '+');
        return map;
    }
}
