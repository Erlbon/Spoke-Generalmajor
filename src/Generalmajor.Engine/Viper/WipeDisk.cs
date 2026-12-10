using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>A Windows on a disk.</summary>
public sealed record WindowsFound(string Letter, string ComputerName = "");

/// <summary>A disk as Viper sees it: what Windows says, why it may not be wiped, and what the drive says it can do.</summary>
public sealed record WipeDisk
{
    public required Disk Disk { get; init; }

    /// <summary>Why it cannot be wiped, the strongest reason first. Empty: it can.</summary>
    public IReadOnlyList<string> Refuse { get; init; } = [];

    public IReadOnlyList<WindowsFound> Windows { get; init; } = [];
    public AtaInfo? Ata { get; init; }
    public NvmeInfo? Nvme { get; init; }
    public bool PartsFailed { get; init; }

    /// <summary>A test disk: its target is a file, never a disk.</summary>
    public bool Fake { get; init; }

    public string Target { get; init; } = "";
    public IReadOnlyList<string> FakeMethods { get; init; } = [];
    public IReadOnlyDictionary<string, string> FakeBlocked { get; init; } = new Dictionary<string, string>();

    /// <summary>The test drive refuses its own erase, or says "done" and erases nothing.</summary>
    public bool FakeRefuse { get; init; }

    public bool FakeLie { get; init; }

    public int Number => Disk.Number;

    /// <summary>The partition table as one line. No drive letters: they go when the disk is taken offline.</summary>
    public string Layout => Disk.Style + "|" + string.Join(';', Disk.Partitions.Select(p => $"{p.Number}@{p.Offset}+{p.Size}"));

    /// <summary>It reports nothing that tells it from another disk of its kind.</summary>
    public bool IdWeak => Disk.Serial.Trim().Length == 0 && (Fake || Disk.UniqueId.Trim().Length == 0);

    public bool IsFlash => Disk.Media is "SSD" or "SCM" || Disk.BusType == "NVMe";

    /// <summary>One plain line that names the disk, for the question.</summary>
    public string Line => $"Disk {Number}: {Disk.Model}, {Words.Size(Disk.Size)}" + (Disk.BusType.Length > 0 ? ", " + Disk.BusType : "")
        + (Windows.Count > 0 ? ", with Windows" + (Windows[0].ComputerName.Length > 0 ? $" \"{Windows[0].ComputerName}\"" : "") : "");

    public string WindowsLine => string.Join("; ", Windows.Where(w => w.Letter.Length > 0).Select(w => $"Windows found on {w.Letter}:" + (w.ComputerName.Trim() is { Length: > 0 } n ? ", computer name " + n : "")));

    /// <summary>The card's ID line: the disk's own ID, the sector size and the serial to compare with the drive's label.</summary>
    public string IdLine => (Fake ? "" : Disk.ShortId + ", ") + $"{(Disk.SectorSize > 0 ? Disk.SectorSize : 512)}-byte sectors, " + (Disk.Serial.Trim() is { Length: > 0 } s ? "serial " + s : "serial: the disk reports none");

    public string PartsLine
    {
        get
        {
            var parts = Disk.Partitions;
            if (parts.Count == 0) return Disk.Id is { } id ? "No partitions, but the whole disk is " + id.What : "No partitions (the disk is blank, or it is new)";
            return $"{parts.Count} partition{(parts.Count != 1 ? "s" : "")}:  " + string.Join(",  ", parts.Select(p => (p.Letter.Length > 0 ? p.Letter + ": " : "") + Words.Size(p.Size) + (p.FsText.Length > 0 ? " " + p.FsText : "") + (p.LabelText.Length > 0 ? $" \"{p.LabelText}\"" : "")));
        }
    }

    /// <summary>The question's amber rows: data Windows does not name, each with its role for the icon.</summary>
    public IReadOnlyList<(string Role, string Text)> Foreign
    {
        get
        {
            var all = new List<(string, string)>();
            if (Disk.Id is { } whole) all.Add((whole.Role, string.Join("  ", whole.WarnLines())));
            foreach (var p in Disk.Partitions.Where(p => p.Foreign)) all.Add((p.Id!.Role, $"Partition {p.Number}: " + string.Join("  ", p.Id.WarnLines())));
            return all;
        }
    }

    /// <summary>Space the drive hides from Windows, in bytes: an HPA (it can be unhidden) and a DCO (it cannot).</summary>
    public (long Hpa, long Dco) Hidden
    {
        get
        {
            if (Ata is not { } a) return (0, 0);
            var sector = (ulong)(Disk.SectorSize > 0 ? Disk.SectorSize : 512);
            var hpa = a.NativeSectors > a.UserSectors && a.UserSectors > 0 ? (a.NativeSectors - a.UserSectors) * sector : 0;
            var top = a.NativeSectors == 0 ? a.UserSectors : a.NativeSectors;
            return ((long)hpa, a.DcoSectors > top && top > 0 ? (long)((a.DcoSectors - top) * sector) : 0);
        }
    }
}

/// <summary>The disks for Viper's window.</summary>
public static class WipeDisks
{
    private sealed record Hidden(ulong User, ulong Native);

    /// <summary>What Viper's test disks say besides the shared part of the file.</summary>
    private sealed record Extra(int Number, string? Serial, string? Target, List<string?>? Refuse, List<string?>? Methods, Dictionary<string, string>? Blocked, bool Frozen, Hidden? Hpa, bool FakeRefuse, bool FakeLie, List<WindowsFound?>? Windows);

    private static readonly JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    public static IReadOnlyList<WipeDisk> Read(IStorage storage) => storage is FakeStorage f ? Fake(f) : storage.IsTest ? [] : WipeTarget.Look();

    private static List<WipeDisk> Fake(FakeStorage storage)
    {
        var extras = (JsonSerializer.Deserialize<List<Extra>>(File.ReadAllText(storage.File_), options) ?? []).ToDictionary(e => e.Number);
        var beside = Path.GetDirectoryName(storage.File_)!;
        return storage.Read().Select(d =>
        {
            var e = extras[d.Number];
            var refuse = e.Refuse?.OfType<string>().ToList() ?? [];
            if (d.Stick && refuse.Count == 0) refuse.Add(Words.Why("stick"));
            return new WipeDisk
            {
                Disk = d with { Serial = e.Serial ?? "" }, Fake = true, Target = e.Target is { Length: > 0 } t ? Path.Combine(beside, t) : "", Refuse = refuse,
                Windows = e.Windows?.OfType<WindowsFound>().Select(w => new WindowsFound(w.Letter ?? "", w.ComputerName ?? "")).ToList() ?? [],
                Ata = e.Hpa is { } h ? new() { HpaSupported = true, UserSectors = h.User, NativeSectors = h.Native, SecurityFrozen = e.Frozen } : e.Frozen ? new() { SecurityFrozen = true } : null,
                FakeMethods = e.Methods?.OfType<string>().ToList() ?? [], FakeBlocked = e.Blocked ?? [], FakeRefuse = e.FakeRefuse, FakeLie = e.FakeLie,
            };
        }).ToList();
    }

    /// <summary>Why this disk cannot be wiped now, '' when it can. <paramref name="ownWork"/>: its wipe counts down or runs, so its own card stays.</summary>
    public static string Why(WipeDisk d, bool ownWork = false) => d.Refuse.Count > 0 ? d.Refuse[0] : ownWork ? "" : InUse.Writing(d.Disk);

    /// <summary>Where certificates go: the stick's logs (or this program's); for test disks, beside their file.</summary>
    public static string CertDir(IStorage storage) => storage is FakeStorage f ? Path.Combine(Path.GetDirectoryName(f.File_)!, "certs") : Pc.LogDir;

    public static string CertPath(IStorage storage, WipeDisk d)
    {
        var model = Regex.Replace(d.Disk.Model, "[^A-Za-z0-9]+", "-").Trim('-');
        return Path.Combine(CertDir(storage), $"footgun-disk{d.Number}-{model[..Math.Min(30, model.Length)]}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
    }

    /// <summary>X: is RAM: a certificate there is gone at the next start.</summary>
    public static bool CertKept(IStorage storage, string path) => storage.IsTest ? Stick.Letters().Any() : !path.StartsWith("X:", StringComparison.OrdinalIgnoreCase);
}
