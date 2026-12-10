using System.Globalization;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>A partition as TestDisk writes it, in sectors.</summary>
public sealed class TdPart
{
    public int No { get; init; }
    public string Type { get; init; } = "";
    public string Status { get; init; } = "";
    public long Start { get; init; }
    public long Size { get; init; }
    public string Label { get; set; } = "";
    public string Fs { get; set; } = "";

    /// <summary>TestDisk told its file system by the backup of its boot sector.</summary>
    public bool BackupBoot { get; set; }
    public bool PastEnd { get; set; }
    public bool CannotRecover { get; set; }

    public string Key => $"{Start}/{Size}";

    public string Name => Label.Length > 0 ? $"\"{Label}\"" : "the partition from sector " + Start;

    public bool Overlaps(TdPart other) => Start < other.Start + other.Size && other.Start < Start + Size;

    /// <summary>'NTFS  496 MB  "NEWVOL"  from 16 MB'.</summary>
    public string Text(int sector) => $"{(Fs.Length > 0 ? Fs : Type)}  {Words.Size((double)Size * sector)}{(Label.Length > 0 ? $"  \"{Label}\"" : "")}  from {Words.Size((double)Start * sector)}";

    /// <summary>The same, in a question about one partition: '"NEWVOL"' or 'at 16 MB'.</summary>
    public string Called(int sector) => Label.Length > 0 ? $"\"{Label}\"" : "at " + Words.Size((double)Start * sector);

    /// <summary>Its boot sector is worth a look: NTFS, or a data partition whose file system TestDisk could not tell.</summary>
    public bool MaybeNtfs => Fs == "NTFS" || BackupBoot || Fs.Length == 0 && Regex.IsMatch(Type, "MS Data|NTFS|Basic data", RegexOptions.IgnoreCase);
}

public sealed record TdFile(string Name, bool Folder, long Size, long Inode, bool Deleted)
{
    /// <summary>Deleted files can share a name.</summary>
    public string Key => Deleted ? $"{Inode}|{Name}" : Name;
}

/// <summary>What one run of TestDisk wrote in its log.</summary>
public sealed class TdLog
{
    public string Table { get; private set; } = "";
    public int Sector { get; private set; } = 512;
    public List<TdPart> Current { get; } = [];
    public List<TdPart> Found { get; } = [];

    /// <summary>The table TestDisk would write.</summary>
    public List<TdPart> Proposed { get; } = [];
    public List<TdFile> Files { get; } = [];
    public List<TdFile> Deleted { get; } = [];

    /// <summary>The list TestDisk starts from, as it numbers it.</summary>
    public List<(int No, char Status, long Start, long Size)> Structure { get; } = [];
    public bool Wrote { get; private set; }
    public bool Exited { get; private set; }
    public string SyntaxError { get; private set; } = "";
    public List<string> Errors { get; } = [];

    private (long Heads, long Sectors)? geometry;

    /// <summary>Null when there is no log, or it cannot be read. TestDisk can hold it for a moment after it has ended.</summary>
    public static string[]? Lines(string path)
    {
        for (var i = 0; i < 15 && File.Exists(path); i++)
        {
            try
            {
                using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            }
            catch (IOException) { Thread.Sleep(200); }
        }
        return null;
    }

    public static TdLog Read(string path)
    {
        if (Lines(path) is { } lines) return Parse(lines);
        var r = new TdLog();
        r.Errors.Add(File.Exists(path) ? "The log of TestDisk could not be read." : "TestDisk wrote no log.");
        return r;
    }

    /// <summary>
    /// " 1 P MS Data   32768  1048447  1015680 [NEWVOL]" (GPT: start, end, size) or " 1 P HPFS - NTFS   2 10 9   65 67 2   1015680" (MBR: two CHS
    /// places, size). A find has no number and no status; the current table's lines may carry the partition's own name too.
    /// </summary>
    internal static TdPart? ParsePart(string line, (long Heads, long Sectors)? geo)
    {
        var m = Regex.Match(line, @"^\s*(?:(\d+)\s+([*PLED])\s+)?(\S.*?)\s+(\d+(?:\s+\d+){2,8})(\s+\[.*\])?\s*$");
        if (!m.Success) return null;
        var nums = new List<long>();
        foreach (var t in Regex.Split(m.Groups[4].Value.Trim(), @"\s+"))
        {
            if (!long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var v)) return null;
            nums.Add(v);
        }
        var type = m.Groups[3].Value.Trim();
        var take = nums.Count >= 7 && geo is { Heads: > 0, Sectors: > 0 } ? 7 : 3;
        // "FAT32 LBA 12": numbers before the last ones belong to the name.
        type = string.Join(' ', nums.SkipLast(take).Select(n => n.ToString(CultureInfo.InvariantCulture)).Prepend(type));
        nums = nums.TakeLast(take).ToList();
        var start = take == 7 ? (nums[0] * geo!.Value.Heads + nums[1]) * geo.Value.Sectors + nums[2] - 1 : nums[0];
        return new()
        {
            No = m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out var no) ? no : 0, Status = m.Groups[2].Value, Type = type, Start = start, Size = nums[^1],
            Label = Regex.Matches(m.Groups[5].Value, @"\[([^\]]*)\]").LastOrDefault()?.Groups[1].Value ?? "",
        };
    }

    public static TdLog Parse(IEnumerable<string> lines)
    {
        var r = new TdLog();
        var cannot = new HashSet<string>();
        var at = "head";
        TdPart? last = null;
        static bool Begins(string l, string what) => l.StartsWith(what, StringComparison.OrdinalIgnoreCase);
        void Go(string section) => (at, last) = (section, null);

        foreach (var l in lines.Select(x => x.TrimEnd()))
        {
            if (r.geometry is null && Regex.Match(l, @"CHS (\d+) (\d+) (\d+)") is { Success: true } g && long.TryParse(g.Groups[2].Value, out var heads) && long.TryParse(g.Groups[3].Value, out var sectors)) r.geometry = (heads, sectors);
            if (Regex.Match(l, @"sector size=(\d{1,6})\b") is { Success: true } ss) r.Sector = int.Parse(ss.Groups[1].Value, CultureInfo.InvariantCulture);
            if (Begins(l, "Partition table type: ")) { r.Table = l[22..].Trim(); continue; }
            // The last list counts: a deeper search logs the quick one's first.
            if (Begins(l, "ask_structure_cli:")) { r.Structure.Clear(); continue; }
            if (Regex.Match(l, @"^structure (\d{1,6}) (\S) ?(.*)$") is { Success: true } s)
            {
                if (ParsePart(" " + Regex.Replace(s.Groups[3].Value, @"^\s*[P*LEX]\s+", ""), r.geometry) is { } sp) r.Structure.Add((int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture), s.Groups[2].Value[0], sp.Start, sp.Size));
                continue;
            }
            if (l == "Current partition structure:") { Go("current"); continue; }
            if (l == "search_part()") { Go("search"); continue; }
            if (l == "interface_write()") { Go("write"); r.Proposed.Clear(); continue; }
            if (Regex.IsMatch(l, "^The following partitions? can't be recovered:", RegexOptions.IgnoreCase)) { Go("cannot"); continue; }
            if (l == "write!") { r.Wrote = true; continue; }
            if (Begins(l, "Syntax error in command line: ")) { r.SyntaxError = l[30..]; continue; }
            if (l == "TestDisk exited normally.") { r.Exited = true; continue; }
            if (Begins(l, "Directory /")) { at = "files"; continue; }
            if (l == "This partition ends after the disk limits.") { if (last is not null) last.PastEnd = true; continue; }
            if (at == "files")
            {
                // "X" first: a deleted file.
                if (Regex.Match(l, @"^([X ])\s*(\d+)\s+([d-])[rwx-]{9}\s+\d+\s+\d+\s+(\d+)\s+(\d{1,2}-[A-Za-z]{3}-\d{4} \d{2}:\d{2})\s(.+)$") is { Success: true } d)
                {
                    var name = d.Groups[6].Value;
                    if (name is "." or ".." || !long.TryParse(d.Groups[2].Value, out var inode) || !long.TryParse(d.Groups[4].Value, out var size)) continue;
                    var gone = d.Groups[1].Value == "X";
                    (gone ? r.Deleted : r.Files).Add(new(name, d.Groups[3].Value == "d", size, inode, gone));
                }
                else if (l.Trim().Length > 0) at = "after";
                continue;
            }
            if (at is not ("current" or "search" or "write" or "cannot")) continue;
            // Such a line ends in three numbers too ("CHS 66 255 63"), and is never a partition.
            if (Begins(l, "Disk ") || Begins(l, "Analyse ") || Begins(l, "Check ") || Begins(l, "The hard disk") || Begins(l, "Geometry ")) { last = null; continue; }
            // Under a partition: "     NTFS, blocksize=4096, 520 MB / 495 MiB".
            if (last is not null && Regex.Match(l, @"^\s{3,}([A-Za-z][A-Za-z0-9+]*)( found using backup sector)?(,.*)?$") is { Success: true } i && !Regex.IsMatch(l, @"\d+\s+\d+\s+\d+"))
            {
                last.Fs = i.Groups[1].Value;
                last.BackupBoot |= i.Groups[2].Success;
                continue;
            }
            if (ParsePart(l, r.geometry) is not { } p) continue;
            last = p;
            switch (at)
            {
                case "current": if (r.Current.Find(x => x.Key == p.Key) is { } same) last = same; else r.Current.Add(p); break;
                case "search": r.Found.Add(p); break;
                case "write": r.Proposed.Add(p); break;
                default: cannot.Add(p.Key); break;
            }
        }

        // A find seen in both searches keeps what either said.
        var once = new List<TdPart>();
        foreach (var f in r.Found)
        {
            if (once.Find(x => x.Key == f.Key) is not { } u) { once.Add(f); continue; }
            u.BackupBoot |= f.BackupBoot;
            u.PastEnd |= f.PastEnd;
            if (u.Fs.Length == 0) u.Fs = f.Fs;
            if (u.Label.Length == 0) u.Label = f.Label;
        }
        r.Found.Clear();
        r.Found.AddRange(once);
        foreach (var f in r.Found) f.CannotRecover = f.PastEnd || cannot.Contains(f.Key);
        foreach (var p in r.Proposed)
        {
            if (r.Found.Find(x => x.Key == p.Key) is not { } f) continue;
            if (p.Fs.Length == 0) p.Fs = f.Fs;
            if (p.Label.Length == 0) p.Label = f.Label;
            p.BackupBoot = f.BackupBoot;
        }
        if (r.SyntaxError.Length > 0) r.Errors.Add($"TestDisk did not understand the command at \"{r.SyntaxError}\".");
        if (!r.Exited) r.Errors.Add("TestDisk did not finish normally.");
        return r;
    }

    /// <summary>The first lines of a log that look like an error.</summary>
    public static string Problem(string path) => string.Join(' ', (Lines(path) ?? []).Where(l => Regex.IsMatch(l, "error|failed|can't|cannot|not valid|invalid|bad ", RegexOptions.IgnoreCase)).Take(2).Select(l => l.Trim().TrimEnd('.') + "."));
}

/// <summary>What TestDisk's "repairmft" said: it compares the MFT with its mirror.</summary>
/// <param name="Kind">match, fix-mirror (the MFT is trusted), fix-mft, both-ok, both-bad, fixed-mft, fixed-mirror, failed or none.</param>
public sealed record TdMft(string Kind, long MftByte = -1, long MirrorByte = -1, int Size = 0, string Said = "")
{
    public bool CanFix => Kind is "fix-mirror" or "fix-mft";

    public static TdMft Read(string path) => TdLog.Lines(path) is { } l ? Parse(l) : new("failed", Said: "The log of TestDisk could not be read.");

    public static TdMft Parse(IEnumerable<string> lines)
    {
        var r = new TdMft("none");
        foreach (var l in lines)
        {
            bool Says(string what) => l.Contains(what, StringComparison.OrdinalIgnoreCase);
            if (Regex.Match(l, @"repair_MFT: MFT at byte (\d{1,18}), MFT mirror at byte (\d{1,18}), (\d{1,9}) bytes each") is { Success: true } m)
                r = r with { MftByte = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), MirrorByte = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), Size = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) };
            else if (Says("MFT and MFT mirror match perfectly")) r = r with { Kind = "match" };
            else if (Says("repair_MFT: would fix MFT mirror using MFT")) r = r with { Kind = "fix-mirror" };
            else if (Says("repair_MFT: would fix MFT using MFT mirror")) r = r with { Kind = "fix-mft" };
            else if (Says("Both MFT seems ok but they don't match")) r = r with { Kind = "both-ok" };
            else if (Says("MFT and MFT mirror are bad")) r = r with { Kind = "both-bad" };
            else if (l.StartsWith("MFT fixed.", StringComparison.OrdinalIgnoreCase)) r = r with { Kind = "fixed-mft" };
            else if (l.StartsWith("MFT mirror fixed.", StringComparison.OrdinalIgnoreCase)) r = r with { Kind = "fixed-mirror" };
            else if (l.StartsWith("Failed to fix MFT", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(l, "Boot sector not valid, can't repair MFT|Can't read NTFS|Invalid NTFS|Can't determine which MFT|Please quit TestDisk and reboot", RegexOptions.IgnoreCase))
                r = r with { Kind = "failed", Said = l.Trim() };
        }
        return r;
    }

    /// <summary>The dry run in plain words: what would be copied and which copy is trusted, or why nothing can be done.</summary>
    public string Text => Kind switch
    {
        "fix-mirror" => $"The MFT (the disk's index of every file) and its mirror copy differ. The MFT reads as sound and the mirror does not, so the MFT is trusted: it would be copied over the mirror ({Size} bytes).",
        "fix-mft" => $"The MFT (the disk's index of every file) and its mirror copy differ. The mirror reads as sound and the MFT does not, so the mirror is trusted: it would be copied over the MFT ({Size} bytes).",
        "match" => "The MFT and its mirror copy are the same; there is nothing to mend.",
        "both-ok" => "The MFT and its mirror copy differ, but both look sound, so TestDisk cannot tell which one to trust. Nothing was written. Windows' chkdsk is the tool for this.",
        "both-bad" => "Neither the MFT nor its mirror copy reads as sound, so TestDisk cannot tell which one to trust. Nothing was written.",
        "failed" => $"TestDisk could not check the MFT: {(Said.Length > 0 ? Said.TrimEnd('.') : "no answer")}. Nothing was written.",
        _ => "TestDisk gave no answer about the MFT. Nothing was written.",
    };
}

/// <summary>What TestDisk's "rebuildbs" worked out: a new NTFS boot sector.</summary>
public sealed record TdBoot(bool CanWrite, string Text, IReadOnlyList<TdFile> Files, bool Written)
{
    public static TdBoot Read(string path, int sector) => Parse(TdLog.Lines(path) ?? ["Failed to rebuild NTFS boot sector: no log"], sector);

    public static TdBoot Parse(IReadOnlyList<string> lines, int sector)
    {
        var log = TdLog.Parse(lines);
        var now = new Dictionary<string, long>();
        bool inNew = false, failed = false, written = false, stopped = false, folder = false;
        var seen = new HashSet<string>();
        foreach (var l in lines)
        {
            if (l.Contains("New / Current boot sector", StringComparison.OrdinalIgnoreCase)) { inNew = true; seen.Clear(); continue; }
            if (inNew && Regex.Match(l, @"^(filesystem size|sectors_per_cluster|mft_lcn)\s+(-?\d{1,18})\s") is { Success: true } m && seen.Add(m.Groups[1].Value)) { now[m.Groups[1].Value] = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); continue; }
            folder |= l.StartsWith("Directory /", StringComparison.OrdinalIgnoreCase);
            written |= l.StartsWith("Write new boot!", StringComparison.OrdinalIgnoreCase);
            stopped |= l.Contains("Search mft stopped", StringComparison.OrdinalIgnoreCase);
            failed |= Regex.IsMatch(l, "Failed to rebuild NTFS boot sector|NTFS Bad extrapolation|NTFS: Can.t read mft_sector|Write error: Can.t write new NTFS", RegexOptions.IgnoreCase);
        }
        var (size, cluster, mft) = (now.GetValueOrDefault("filesystem size"), now.GetValueOrDefault("sectors_per_cluster"), now.GetValueOrDefault("mft_lcn"));
        TdBoot Say(bool can, string text) => new(can, text, log.Files, written);
        if (stopped) return Say(false, "The search was stopped before TestDisk had worked out a boot sector. Nothing was written.");
        if (log.SyntaxError.Length > 0 || !log.Exited) return Say(false, "TestDisk did not finish as expected. Nothing was written.");
        if (failed || size <= 0 || cluster <= 0 || mft <= 0)
            return Say(false, "TestDisk found no MFT (the disk's index of every file) in this partition, so it cannot work out a boot sector. The partition may be empty, or not NTFS, or its MFT is gone. Nothing was written.");
        return Say(true, $"Rebuilt: NTFS, {Words.Size((double)size * sector)}, MFT at cluster {mft}, " + (folder ? "files readable (Show files)." : "but no files could be read with it. Nothing has been written yet."));
    }
}

/// <summary>What became of the files TestDisk was to copy.</summary>
public sealed record TdCopied(bool Done, int Ok, int Failed, int NotFound, IReadOnlyList<string> Bad, bool NoList)
{
    public static TdCopied Read(string path) => Parse(TdLog.Lines(path) ?? []);

    public static TdCopied Parse(IEnumerable<string> lines)
    {
        var bad = new List<string>();
        var r = new TdCopied(false, 0, 0, 0, bad, false);
        static int N(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        foreach (var l in lines)
        {
            if (Regex.Match(l, @"^Copy chosen done! (\d{1,9}) ok, (\d{1,9}) failed, (\d{1,9}) not found") is { Success: true } c) r = r with { Done = true, Ok = N(c.Groups[1]), Failed = N(c.Groups[2]), NotFound = N(c.Groups[3]) };
            else if (Regex.Match(l, @"^NTFS undelete chosen done \((\d{1,9})/(\d{1,9})\)") is { Success: true } u) r = r with { Done = true, Ok = N(u.Groups[1]), Failed = N(u.Groups[2]) - N(u.Groups[1]) };
            else if (Regex.Match(l, "^(?:copy_chosen|undelete_chosen): (.+?): (failed|not found.*)$") is { Success: true } b) bad.Add(b.Groups[1].Value);
            else if (l.Contains("no list of files", StringComparison.OrdinalIgnoreCase)) r = r with { NoList = true };
        }
        return r;
    }
}
