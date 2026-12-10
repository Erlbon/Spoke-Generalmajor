using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>Which disks TestDisk-I may touch, and the door every write goes through.</summary>
public sealed class TdDisks(IStorage storage, bool isPe)
{
    public const string Outside = "Outside IanitorPE only image files can be used here: use \"Open an image file\".";

    private const string Namespace = @"\\.\root\Microsoft\Windows\Storage";

    public static bool IsImage(Disk d) => d.ImagePath.Length > 0;

    /// <summary>An image file the user opened. It has no disk number to note or to pass on.</summary>
    public static bool IsFile(Disk d) => IsImage(d) && d.BusType == "Image";

    public static Disk OpenImage(string path, int number) =>
        new() { Number = number, Name = Path.GetFileName(path), Size = new FileInfo(path).Length, BusType = "Image", ImagePath = Path.GetFullPath(path), UniqueId = "image:" + Path.GetFullPath(path) };

    /// <summary>Why a disk cannot be used; nothing when it can.</summary>
    public string Why(Disk d, Stick stick)
    {
        if (stick.Where(d) is { Length: > 0 } where) return Words.Why(where);
        if (IsImage(d)) return "";
        if (d.NoMedia) return Words.Why("nomedia");
        // A pretend disk has no device of its own: its number is a real disk's.
        if (!isPe || storage.IsTest) return Outside;
        return Unlisted(d) is { Length: > 0 } why ? $"Its partitions could not be read ({why}), so this tool cannot tell whether this is the IanitorPE stick. Press \"Look again\"." : "";
    }

    private static string Unlisted(Disk d)
    {
        if (d.Partitions.Count > 0 || d.IsRaw) return "";
        try
        {
            using var s = new ManagementObjectSearcher(Namespace, "SELECT NumberOfPartitions FROM MSFT_Disk WHERE Number = " + d.Number);
            using var all = s.Get();
            var n = all.Cast<ManagementObject>().Select(o => Convert.ToInt32(o["NumberOfPartitions"], CultureInfo.InvariantCulture)).FirstOrDefault(-1);
            return n == 0 ? "" : n < 0 ? "the disk is not here any more" : $"Windows counts {n} and lists none";
        }
        catch (Exception e) when (e is ManagementException or COMException) { return e.Message.Trim().TrimEnd('.'); }
    }

    /// <summary>What TestDisk calls the disk; nothing when it cannot reach it.</summary>
    public string Device(Disk d) => IsImage(d) ? d.ImagePath : storage.IsTest || d.Number is < 0 or > 25 ? "" : "/dev/sd" + (char)('a' + d.Number);

    /// <summary>"ok", "warn", "unknown" or "image", and what SMART says in plain words.</summary>
    public static (string Level, IReadOnlyList<string> Lines) Health(Disk d, DiskHealth? h)
    {
        var bad = new List<string>();
        if (h is { Health: not ("Healthy" or "OK" or "") }) bad.Add($"Windows reports this disk's health as \"{h.Health}\".");
        if (h?.ReadErrors is > 0 and var errors) bad.Add($"{errors} read errors the disk could not correct (SMART).");
        if (h?.Wear is >= 90 and var wear) bad.Add($"{wear} % of its life is used (SMART).");
        if (bad.Count > 0) return ("warn", bad);
        if (h is not { Health.Length: > 0 }) return IsImage(d) ? ("image", ["An image file: searching it cannot harm a disk."]) : ("unknown", ["Its health (SMART) could not be read. A deeper search reads the whole disk once."]);
        return ("ok", [h.CountersOk ? "Health (SMART): no warning signs." : "Health: Windows says healthy (the detailed SMART counters could not be read)."]);
    }

    /// <summary>Why this disk may not be written now; nothing when it may. Asked right before every write.</summary>
    public string MayWrite(Disk disk)
    {
        if (IsImage(disk)) return "";
        if (!isPe || storage.IsTest) return Outside;
        if (storage.Again(disk.Number) is not { } now) return $"Disk {disk.Number} is not here any more.";
        if (now.UniqueId != disk.UniqueId || now.Size != disk.Size || now.Name != disk.Name || now.Serial.Trim() != disk.Serial.Trim()) return $"Disk {disk.Number} is another disk now (a disk was plugged in or out). Press \"Look again\".";
        if (Stick.Find(storage, [now]).Where(now) is { Length: > 0 } where) return Words.Why(where);
        if (now.IsBoot || now.IsSystem) return "Windows is running from this disk.";
        return now.IsReadOnly ? "The disk is read-only." : "";
    }

    /// <summary>Before a write: takes the disk offline, so that Windows lets go of every volume on it. True when this call did. Throws when it may not be written.</summary>
    internal bool Enter(Disk disk)
    {
        if (MayWrite(disk) is { Length: > 0 } no) throw new StorageException(no);
        if (IsImage(disk) || storage.Again(disk.Number) is { IsOffline: true }) return false;
        storage.SetOffline(disk.Number, true);
        return true;
    }

    /// <summary>After a write: online again, and read again by Windows.</summary>
    internal void Leave(Disk disk, bool wentOffline)
    {
        if (IsImage(disk) || storage.IsTest || !isPe) return;
        if (wentOffline) try { storage.SetOffline(disk.Number, false); } catch (Exception e) { Pc.Log("testdisk.log", $"Disk {disk.Number} could not be brought online again: {e.Message}"); }
        try { RawDisk.Refresh(disk.Number); } catch (System.ComponentModel.Win32Exception) { }
        try { storage.Rescan(); } catch (Exception e) when (e is StorageException or ManagementException) { }
    }

    /// <summary>The disk a folder lives on. Null: not on a disk of this PC (a network path). -1: it could not be told.</summary>
    public static int? DiskOf(string folder, IEnumerable<(int Disk, string[] Paths)>? partitions = null)
    {
        try
        {
            if (folder.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\")) return -1;
            var full = Path.GetFullPath(folder);
            // A link anywhere in the path leads to the real folder, which is what counts.
            for (var i = 0; i < 10; i++)
            {
                var moved = false;
                for (var at = full.TrimEnd('\\'); at.Length > 3 && !moved; at = Path.GetDirectoryName(at) ?? "")
                    if (Directory.Exists(at) && new DirectoryInfo(at).ResolveLinkTarget(false) is { } to) (full, moved) = (Path.GetFullPath(to.FullName.TrimEnd('\\') + full[at.Length..]), true);
                if (!moved) break;
            }
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var best = (Length: 0, Disk: -1);
            foreach (var (disk, paths) in partitions ?? AccessPaths())
                foreach (var p in paths.Where(p => Regex.IsMatch(p, @"^[A-Za-z]:\\")))
                    if (p.Length > best.Length && (full.TrimEnd('\\') + @"\").StartsWith(p, StringComparison.OrdinalIgnoreCase)) best = (p.Length, disk);
            return best.Disk;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ManagementException or COMException) { return -1; }
    }

    private static List<(int, string[])> AccessPaths()
    {
        using var s = new ManagementObjectSearcher(Namespace, "SELECT DiskNumber, AccessPaths FROM MSFT_Partition");
        using var all = s.Get();
        return all.Cast<ManagementObject>().Select(o => (Convert.ToInt32(o["DiskNumber"], CultureInfo.InvariantCulture), o["AccessPaths"] as string[] ?? [])).ToList();
    }

    /// <summary>The disk in a question: 'Disk 4  GUID 3f2a9c1e  "Msft Virtual Disk"  512 MB  SAS  GPT, 1 partition: DATA NTFS  serial ...A1F3'.</summary>
    public static string Line(Disk d)
    {
        if (IsFile(d)) return $"Image {Path.GetFileName(d.ImagePath)}  {Words.Size(d.Size)}";
        if (IsImage(d)) return $"Disk {d.Number}  \"{d.Model}\"  {Words.Size(d.Size)}  {d.BusType}";
        var names = d.Partitions.Take(4).Select(p => string.Join(' ', new[] { p.LabelText, p.FsText }.Where(x => x.Length > 0)) is { Length: > 0 } n ? n : "no file system").ToList();
        if (d.Partitions.Count > 4) names.Add($"{d.Partitions.Count - 4} more");
        var layout = (d.IsRaw ? "" : d.Style + ", ") + (names.Count == 0 ? "no partitions" : $"{d.Partitions.Count} partition{(d.Partitions.Count == 1 ? "" : "s")}: {string.Join(", ", names)}");
        var serial = d.Serial.Trim() switch { "" => "", { Length: > 4 } s => "  serial ..." + s[^4..], var s => "  serial " + s };
        return $"Disk {d.Number}  {d.ShortId}  \"{d.Model}\"  {Words.Size(d.Size)}  {d.BusType}  {layout}{serial}";
    }
}
