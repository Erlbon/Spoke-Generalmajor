using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Generalmajor.Engine;

/// <summary>Why nothing was written.</summary>
public sealed class LitmusRefusal(string message) : Exception(message);

/// <summary>A drive Litmus may be asked to test.</summary>
/// <param name="Letter">The volume the fill test uses: the largest with a letter.</param>
/// <param name="Free">Bytes; -1: not known.</param>
/// <param name="Refuse">Why it cannot be tested, the strongest reason first.</param>
/// <param name="Pretend">A test drive's file. Null for a real drive, and for a test drive that is for pictures only.</param>
public sealed record LitmusDrive(Disk Disk, string Letter, long Free, long Used, IReadOnlyList<string> Refuse, LitmusPretend? Pretend = null)
{
    public int Number => Disk.Number;
}

/// <summary>A second look at which disk holds which letter, apart from the disks' own lists.</summary>
public sealed record LitmusDiskMap(string Error, IReadOnlyDictionary<int, int> Partitions, IReadOnlyDictionary<string, int> Letters)
{
    public static LitmusDiskMap Look()
    {
        var parts = new Dictionary<int, int>();
        var letters = new Dictionary<string, int>();
        try
        {
            static IEnumerable<ManagementBaseObject> Query(string q)
            {
                using var s = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\Microsoft\Windows\Storage"), new ObjectQuery(q));
                using var all = s.Get();
                return all.Cast<ManagementBaseObject>().ToList();
            }
            foreach (var d in Query("SELECT Number, NumberOfPartitions FROM MSFT_Disk")) parts[Convert.ToInt32(d["Number"])] = Math.Min(1, Convert.ToInt32(d["NumberOfPartitions"]));
            foreach (var g in Query("SELECT DiskNumber, DriveLetter FROM MSFT_Partition").GroupBy(p => Convert.ToInt32(p["DiskNumber"])))
            {
                parts[g.Key] = g.Count();
                foreach (var p in g) if (Convert.ToInt32(p["DriveLetter"]) is > 0 and var c) letters[char.ToUpperInvariant((char)c).ToString()] = g.Key;
            }
            return new("", parts, letters);
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or InvalidCastException or FormatException or OverflowException or UnauthorizedAccessException) { return new(e.Message.Trim() is { Length: > 0 } m ? m : "unknown error", parts, letters); }
    }

    /// <summary>Why nobody can tell what is on this disk; nothing when its partitions were read.</summary>
    public string Unread(Disk d) => Error.Length > 0 ? Error : !Partitions.TryGetValue(d.Number, out var n) ? "Windows does not list it" : n > d.Partitions.Count ? "Windows lists more of them" : "";
}

/// <summary>The fake drive check: which drives, and what may be done with one.</summary>
public static class Litmus
{
    /// <summary>USB and SD only, and virtual test disks.</summary>
    public static readonly IReadOnlyList<string> Buses = ["USB", "SD", "MMC", "File Backed Virtual"];

    /// <summary>Decimal, as it is printed on a drive.</summary>
    public static string Size(double bytes) => Words.Size(bytes, dec: true);

    /// <param name="where"><see cref="Stick.Where"/>'s word.</param>
    /// <param name="unread">Why its partitions could not be read.</param>
    public static IReadOnlyList<string> Refusals(Disk d, string where, bool isPe, string unread = "")
    {
        var r = new List<string>();
        if (where == "stick") r.Add(Words.Why("stick"));
        if (unread.Length > 0) r.Add($"Its partitions could not be read ({unread.TrimEnd('.')}), so Litmus cannot tell whether this is the IanitorPE stick. Press \"Look again\".");
        if (where is "source" or "running") r.Add(Words.Why(where));
        if (d.IsBoot || d.IsSystem) r.Add(Words.Why("system"));
        if (!isPe && d.BusType != "File Backed Virtual") r.Add(Words.Why("outside", "test"));
        if (d.NoMedia) r.Add("No media in this drive.");
        if (!Buses.Contains(d.BusType)) r.Add($"This is an internal disk ({d.BusType}). Litmus tests USB sticks and SD cards only; a doubtful SSD can go in a USB box.");
        if (d.IsReadOnly) r.Add("This drive is write-protected (a switch on an SD card?), so it cannot be tested.");
        return r;
    }

    private static IReadOnlyList<string> Refusals(Disk d, Stick stick, LitmusDiskMap? map, IEnumerable<string> stickLetters, bool isPe)
    {
        var where = stick.Where(d);
        if (map is null) return Refusals(d, where, isPe);
        if (where.Length == 0 && stickLetters.Any(l => map.Letters.TryGetValue(l, out var n) && n == d.Number)) where = "stick";
        return Refusals(d, where, isPe, map.Unread(d));
    }

    /// <summary>Every drive it could be; internal disks are not in the list.</summary>
    public static IReadOnlyList<LitmusDrive> Drives(IStorage storage, bool isPe)
    {
        var disks = storage.Read();
        var stick = Stick.Find(storage, disks);
        var own = disks.Where(d => Buses.Contains(d.BusType));
        if (storage is FakeStorage fake)
        {
            var more = LitmusPretendInfo.Read(fake.File_);
            return own.Select(d =>
            {
                var m = more.FirstOrDefault(x => x.Number == d.Number);
                return new LitmusDrive(d, VolumeLetter(d), m?.Free ?? -1, m?.Used ?? -1, [.. m?.Refuse ?? [], .. Refusals(d, stick.Where(d), isPe)], m?.Make());
            }).ToList();
        }
        if (storage.IsTest) return [];
        var (map, letters) = (LitmusDiskMap.Look(), Stick.Letters().ToList());
        return own.Select(d =>
        {
            var l = VolumeLetter(d);
            var (free, used) = (-1L, -1L);
            try { if (l.Length > 0 && new DriveInfo(l) is { IsReady: true } v) (free, used) = (v.AvailableFreeSpace, v.TotalSize - v.TotalFreeSpace); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return new LitmusDrive(d, l, free, used, Refusals(d, stick, map, letters, isPe));
        }).ToList();
    }

    /// <summary>Asked right before anything is written: nothing when the disk is still the chosen one and nothing refuses it, else why not.</summary>
    /// <param name="look">Null for Windows' own second look; a test's pretend one otherwise.</param>
    public static string SameDrive(IStorage storage, LitmusDrive drive, bool isPe, LitmusDiskMap? look = null)
    {
        var old = drive.Disk;
        if (storage.Again(old.Number) is not { } d) return $"Disk {old.Number} is no longer there.";
        if (d.Serial != old.Serial || d.Size != old.Size || d.UniqueId != old.UniqueId) return $"Disk {old.Number} is not the drive that was chosen any more (it was unplugged or swapped). Look for drives again.";
        return string.Join(' ', Refusals(d, Stick.Find(storage, [d]), look ?? LitmusDiskMap.Look(), Stick.Letters().ToList(), isPe));
    }

    public static string VolumeLetter(Disk d) => d.Partitions.Where(p => p.Letter.Length > 0).MaxBy(p => p.Size)?.Letter.ToUpperInvariant() ?? "";

    /// <summary>Why the fill test may not start; nothing when it may.</summary>
    public static string FillGate(LitmusDrive? drive, LitmusProbeResult? probe) =>
        drive is null || drive.Refuse.Count > 0 ? "This drive cannot be tested."
        : drive.Letter.Length == 0 ? "This drive has no volume with a letter, so there is no free space to fill. The quick probe works on it."
        : probe is null ? "Run the quick probe first: on a fake drive the fill test would overwrite the files on it."
        : probe.Verdict != "real" ? "Not on this drive: the probe found it is not what it says, and the fill test would only overwrite its files."
        : "";

    public sealed record FixPlan(string Script, long SizeMB, string FileSystem, string Label);

    /// <summary>One MBR partition of the real size: GPT writes a copy of its table at the claimed end, which a fake wraps onto its start.</summary>
    public static FixPlan Fix(int disk, long real)
    {
        var mb = real / (1 << 20) - 2;
        if (mb < 8) throw new LitmusRefusal("The real size is too small to make a partition on.");
        var fs = mb <= 32768 ? "fat32" : "exfat";
        var label = real >= 1_000_000_000 ? $"REAL{real / 1_000_000_000}GB" : $"REAL{real / 1_000_000}MB";
        if (label.Length > 11) label = label[..11];
        return new(string.Join("\r\n", "select disk " + disk, "clean", "convert mbr", "create partition primary size=" + mb, $"format fs={fs} quick label={label}", "assign"), mb, fs.ToUpperInvariant(), label);
    }

    /// <summary>What must be typed before a drive is erased: the last 6 characters of a real serial, else made up, with nothing in it that can be mixed up.</summary>
    public static string Code(string serial) => Words.SerialOk(serial) ? SerialWord(serial).ToUpperInvariant()[^6..] : RandomNumberGenerator.GetString("ACDEFGHJKMNPQRTUVWXY234679", 5);

    private static string SerialWord(string serial) => new(serial.Where(char.IsAsciiLetterOrDigit).ToArray());

    private static string Id(Disk d) => SerialWord(d.Serial) is { Length: > 0 } s ? s : "disk" + d.Number;

    /// <summary>The file with the blocks of a probe that was interrupted: with a real serial, the name Ianitor uses too. Without one it is told by what is on the drive, never by its number: another drive can have that later.</summary>
    public static string JournalName(Disk d) => $"fakecheck-journal-{(Words.SerialOk(d.Serial) ? SerialWord(d.Serial) : "id" + Contents(d))}.bin";

    private static string Contents(Disk d) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{d.Model}|{d.Size}|{d.Style}|{d.DiskGuid}|{d.Signature}|{string.Join(';', d.Partitions.Select(p => $"{p.Offset}+{p.Size}"))}")))[..16];

    public static string ReportName(Disk d)
    {
        var id = Id(d) is var all && all.Length > 12 ? all[^12..] : all;
        return $"fakecheck-{id}-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
    }
}

/// <summary>What a test file of disks says more for Litmus.</summary>
internal sealed record LitmusPretendInfo(int Number, long? Free, long? Used, List<string>? Refuse, LitmusPretendInfo.Maker? Fake)
{
    internal sealed record Maker(long Real, long Module, int Cache, bool RenderOnly);

    private static readonly JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    public static IReadOnlyList<LitmusPretendInfo> Read(string path) => JsonSerializer.Deserialize<List<LitmusPretendInfo>>(File.ReadAllText(path), options) ?? [];

    /// <summary>Its file in the temp folder; null when it is for pictures only.</summary>
    public LitmusPretend? Make()
    {
        if (Fake is not { RenderOnly: false } f) return null;
        Directory.CreateDirectory(LitmusJob.PretendDir);
        return new(Path.Combine(LitmusJob.PretendDir, $"fake-disk{Number}.bin"), f.Real, f.Module, f.Cache);
    }
}
