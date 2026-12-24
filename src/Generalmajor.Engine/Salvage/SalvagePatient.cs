using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>The formatted disk, or an image file of one. It is only ever read.</summary>
/// <param name="Source">What the scan opens for reading: \\.\PhysicalDriveN, or a file.</param>
public sealed partial record SalvagePatient(Disk Disk, string Source)
{
    public const string OutsidePe = "Outside IanitorPE only image files can be scanned here: use \"Scan an image file\".";

    /// <summary>An image file the user picked: it has no disk number.</summary>
    public bool IsFile { get; init; }

    /// <summary>Why it cannot be the formatted disk.</summary>
    public string Why { get; init; } = "";

    public string Health { get; init; } = "";
    public int? ReadErrors { get; init; }
    public int? Wear { get; init; }
    public bool CountersOk { get; init; }

    /// <summary>Test disks only: what the probe said.</summary>
    public string Probe { get; init; } = "";

    public bool IsImage => !Source.StartsWith(@"\\.\", StringComparison.Ordinal);

    /// <summary>The start of the names of the folders its files go to.</summary>
    public string ShortName => IsFile ? Safe(Path.GetFileNameWithoutExtension(Source)) : "Disk" + Disk.Number;

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex Unsafe();

    public static string Safe(string text) => Regex.Replace(Unsafe().Replace(text, "_"), "_+", "_").Trim('_');

    public static SalvagePatient OfFile(string path, int number) => new(new() { Number = number, Name = Path.GetFileName(path), Size = new FileInfo(path).Length, BusType = "Image" }, Path.GetFullPath(path)) { IsFile = true };

    private sealed record Extra(int Number, string? Health, int? ReadUnc, int? Wear, string? Refuse, JsonElement? Probe);

    public static IReadOnlyList<SalvagePatient> Read(IStorage storage, bool isPe)
    {
        var disks = storage.Read();
        var stick = Stick.Find(storage, disks);
        string Refused(Disk d) => stick.Where(d) is { Length: > 0 } w ? Words.Why(w) : d.NoMedia ? Words.Why("nomedia") : "";
        if (storage is FakeStorage fake)
        {
            var extra = JsonSerializer.Deserialize<List<Extra>>(File.ReadAllText(fake.File_), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!.ToDictionary(e => e.Number);
            return disks.Select(d =>
            {
                var e = extra[d.Number];
                var why = e.Refuse is { Length: > 0 } r ? Words.Why(r) : Refused(d);
                return new SalvagePatient(d, d.ImagePath)
                {
                    Why = why.Length == 0 && d.ImagePath.Length == 0 ? "Test disks: this one has no image file to scan." : why,
                    Health = e.Health ?? "", ReadErrors = e.ReadUnc, Wear = e.Wear, CountersOk = e.ReadUnc is not null, Probe = e.Probe?.GetRawText() ?? "",
                };
            }).ToList();
        }
        if (storage.IsTest) return [];
        var health = storage.Health().GroupBy(h => h.Number).ToDictionary(g => g.Key, g => g.First());
        return disks.Select(d =>
        {
            var h = health.GetValueOrDefault(d.Number);
            return new SalvagePatient(d, RawDisk.Name(d.Number)) { Why = Refused(d) is { Length: > 0 } w ? w : isPe ? "" : OutsidePe, Health = h?.Health ?? "", ReadErrors = h?.ReadErrors, Wear = h?.Wear, CountersOk = h?.CountersOk ?? false };
        }).ToList();
    }

    /// <summary>Plain words from SMART. The level is ok, warn, image or unknown.</summary>
    public (string Level, IReadOnlyList<string> Lines) HealthSaid
    {
        get
        {
            var bad = new List<string>();
            if (Health is not ("" or "Healthy" or "OK")) bad.Add($"Windows reports this disk's health as \"{Health}\".");
            if (ReadErrors > 0) bad.Add($"{ReadErrors} read errors the disk could not correct (SMART).");
            if (Wear >= 90) bad.Add($"{Wear} % of its life is used (SMART).");
            if (bad.Count > 0) return ("warn", bad);
            if (Health.Length == 0) return IsImage ? ("image", ["An image file: reading it cannot harm a disk."]) : ("unknown", ["Its health (SMART) could not be read. A scan reads the whole disk once."]);
            return ("ok", [CountersOk ? "Health (SMART): no warning signs." : "Health: Windows says healthy (the detailed SMART counters could not be read)."]);
        }
    }

    /// <summary>Why the scan may not start; nothing when it may.</summary>
    /// <param name="anyHealth">"Scan it anyway" was pressed for a failing disk.</param>
    /// <param name="anyFileSystem">And for a disk that is not NTFS now.</param>
    public string Gate(bool engine, SalvageProbe? probe, bool anyHealth, bool anyFileSystem) => Why.Length > 0 ? "This disk cannot be the formatted disk."
        : !engine ? SalvageTools.NoEngine
        // RecuperaBit counts in 512-byte sectors: elsewhere it would take the wrong data for a file's.
        : probe is { Sector: > 512 } ? $"This disk has {probe.Sector}-byte sectors. The scan for names and folders works only on disks with 512-byte sectors, so it cannot be used here. PhotoRec below may still find files."
        : HealthSaid.Level == "warn" && !anyHealth ? "Choose \"Copy it first\" or \"Scan it anyway\" above."
        : probe is { Error: "", HasNtfs: false } && !anyFileSystem ? "No NTFS on this disk: use PhotoRec below, or \"Scan it anyway\" above." : "";

    // ---------------------------------------------------------------- whose a saved scan is

    private static string IdKey(Disk d) => d.Style switch { "GPT" => "gpt-" + d.DiskGuid.Trim('{', '}', ' ').ToLowerInvariant(), "MBR" => "mbr-" + (d.Signature ?? 0).ToString("x8"), _ => "raw" };

    private static string Layout(Disk d) => d.Style + "|" + string.Join(';', d.Partitions.Select(p => $"{p.Number}@{p.Offset}+{p.Size}"));

    /// <summary>Nothing about the disk tells it from another of its model and size.</summary>
    private bool NoIdentity => !IsFile && !Words.SerialOk(Disk.Serial) && IdKey(Disk) == "raw" && Disk.UniqueId.Trim().Length == 0;

    /// <summary>The name of its scan files: never the same for two disks, whatever their model and size.</summary>
    public string Id
    {
        get
        {
            if (IsFile) return $"image-{Safe(Path.GetFileName(Source))}-{Disk.Size}";
            if (Words.SerialOk(Disk.Serial)) return $"disk-{Safe(Disk.Serial.Trim())}-{Disk.Size}";
            var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"{IdKey(Disk)}|{Layout(Disk)}|{Disk.UniqueId}")), 0, 4);
            return $"disk-{Safe(Disk.Model)}-{Disk.Size}-{Safe(Disk.ShortId.Replace(" ", ""))}-{hash}";
        }
    }

    public string StateFile(string dir) => Path.Combine(dir, Id + ".state");
    public string TreeFile(string dir) => Path.Combine(dir, Id + ".tree");
    private string SideFile(string dir) => StateFile(dir) + ".json";
    private string OwnerFile(string dir) => Path.Combine(dir, Id + ".owner.json");
    private string OwnerKey => IsFile ? "" : IdKey(Disk) + "|" + Layout(Disk);

    private sealed record Owner(string Id, string Key, long Size, string Model, string Serial, string Short, string Written);

    private sealed record Side(long Size, bool Done, double Pct, string? Saved);

    private static readonly JsonSerializerOptions web = new(JsonSerializerDefaults.Web);

    public void SaveOwner(string dir)
    {
        try { File.WriteAllText(OwnerFile(dir), JsonSerializer.Serialize(new Owner(Id, OwnerKey, Disk.Size, Disk.Model, Disk.Serial, Disk.ShortId, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), web)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Why the saved scan cannot be taken for this disk's; nothing when it is its own.</summary>
    public string OwnerWhy(string dir)
    {
        var serial = IsFile || Words.SerialOk(Disk.Serial);
        if (NoIdentity || !serial && !File.Exists(OwnerFile(dir))) return "it was saved without the disk's ID";
        if (!File.Exists(OwnerFile(dir))) return "";
        Owner? o;
        try { o = JsonSerializer.Deserialize<Owner>(File.ReadAllText(OwnerFile(dir)), web); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { o = null; }
        if (o is null) return "its owner file could not be read";
        if (o.Id != Id) return "it belongs to another disk";
        if (o.Size != Disk.Size) return "it belongs to a disk of another size";
        // A serial decides: a new partition table on the same disk is still that disk.
        return serial || o.Key == OwnerKey ? "" : "the disk's ID or layout is not the same";
    }

    /// <summary>A scan of it saved earlier, stopped or finished.</summary>
    public SavedScan? Saved(string dir)
    {
        if (!File.Exists(SideFile(dir)) || !File.Exists(StateFile(dir))) return null;
        Side? s;
        try { s = JsonSerializer.Deserialize<Side>(File.ReadAllText(SideFile(dir)), web); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        return s is null || s.Size != Disk.Size || OwnerWhy(dir).Length > 0 ? null : new(s.Done, s.Pct, s.Saved ?? "", File.Exists(TreeFile(dir)));
    }

    public void Forget(string dir)
    {
        foreach (var f in new[] { StateFile(dir), SideFile(dir), TreeFile(dir), OwnerFile(dir) })
            try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public sealed record SavedScan(bool Done, double Pct, string When, bool HasTree)
{
    /// <summary>What is lost when the disk is scanned from the beginning, for the question before it. Null: the list on the screen, with no usable scan behind it.</summary>
    public static string[] Loss(SavedScan? saved) =>
    [
        saved is null ? "The scan that you have now is deleted, with its list of files. You cannot get it back."
            : $"The saved scan ({(saved.Done ? "finished" : $"stopped at {saved.Pct.ToString("0.#", CultureInfo.InvariantCulture)} %")}, saved {saved.When}) is deleted. You cannot get it back.",
        "The program then reads the whole disk again from the beginning. This can take hours.",
        "WARNING: if the disk is failing, it can stop for good. The new scan can then find less than this one.",
        saved is { Done: false } ? "To keep the saved scan, press Cancel. Then press Go on from there to read the rest." : "To keep the scan, press Cancel. Files that are already restored stay.",
    ];
}

/// <summary>Where the recovered files may go: never onto the formatted disk.</summary>
public static class SalvageTarget
{
    public const string OnPe = "X: is the running Ianitor in memory: it is gone at restart. Pick a real disk.";
    public const string OnPatient = "That folder is on the formatted disk itself. Saving there would overwrite the files you want back. Pick another disk.";
    public const string Untold = "It cannot be told which disk that folder is on, so it may be the formatted disk. Pick another disk.";
    private const long Spare = 64 << 20;

    private static string Letter(string path) => path is [var l, ':', ..] && char.IsAsciiLetter(l) ? char.ToUpperInvariant(l).ToString() : "";

    public static Disk? DiskOf(string path, IReadOnlyList<Disk> disks) => Letter(path) is { Length: > 0 } l ? disks.FirstOrDefault(d => d.Letters.Contains(l, StringComparer.OrdinalIgnoreCase)) : null;

    private static DriveType Kind(string path)
    {
        try { return new DriveInfo(Letter(path)).DriveType; } catch (ArgumentException) { return DriveType.Unknown; }
    }

    /// <summary>A folder on the way that may lead onto another disk.</summary>
    private static bool Leads(string path)
    {
        for (var d = new DirectoryInfo(path); d is not null; d = d.Parent)
            if (d.Parent is not null && d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        return false;
    }

    /// <summary>Why nothing may be saved in this folder; nothing when it may.</summary>
    /// <param name="disks">The disks as they are now.</param>
    /// <param name="kind">Tests only: the kind of the folder's drive.</param>
    public static string Why(string path, SalvagePatient patient, IReadOnlyList<Disk> disks, DriveType? kind = null)
    {
        if (Letter(path) == "X") return OnPe;
        var d = DiskOf(path, disks);
        if (!patient.IsFile)
        {
            if (d?.Number == patient.Disk.Number) return OnPatient;
            if (d is null && (kind ?? Kind(path)) != DriveType.Network || Leads(path)) return Untold;
        }
        return d is not null && InUse.Writing(d) is { Length: > 0 } busy ? Words.Refusal(d.Number, "use", busy) : "";
    }

    /// <summary>Why the files do not fit on the stick.</summary>
    public static string RoomWhy(long free, long need) => free < need + Spare
        ? $"The stick has {Words.Size(free)} free; the ticked files need {Words.Size(need)}. Press Change and pick another disk (not the formatted disk)." : "";
}
