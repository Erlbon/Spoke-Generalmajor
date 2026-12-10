using System.Globalization;

namespace Generalmajor.Engine;

/// <summary>One partition as Windows lists it, with what the probe read from its own first sectors.</summary>
public sealed record Partition
{
    public int Number { get; init; }
    public string Letter { get; init; } = "";
    public long Offset { get; init; }
    public long Size { get; init; }
    public string Type { get; init; } = "";
    public bool IsActive { get; init; }
    public string FileSystem { get; init; } = "";
    public string Label { get; init; } = "";
    public long? FreeSpace { get; init; }
    public string GptType { get; init; } = "";
    public int? MbrType { get; init; }
    public FsId? Id { get; init; }

    /// <summary>It holds data Windows did not name, so every destructive question warns.</summary>
    public bool Foreign => Id is not null && Id.Role != "system" && FileSystem.Length == 0;

    /// <summary>Windows' own name, else the probe's ("ext4 (Linux)"), else the type.</summary>
    public string FsText => FileSystem.Length > 0 ? FileSystem : Id?.Display ?? Type;

    public string LabelText => Label.Length > 0 ? Label : Id is { Label.Length: > 0, Role: not "member" } ? Id.Label : "";

    public string FreeText => FreeSpace is { } f ? Words.Size(f) + " free" : "";

    public string Line => $"Partition {Number}:  " + (Letter.Length > 0 ? Letter + ":  " : "") + (LabelText.Length > 0 ? $"\"{LabelText}\"  " : "(no label)  ") + Words.Size(Size) + (FsText.Length > 0 ? "  " + FsText : "");
}

/// <summary>One disk as Windows lists it.</summary>
public sealed record Disk
{
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public string Style { get; init; } = "";
    public string Health { get; init; } = "Healthy";
    public string BusType { get; init; } = "";
    public string Media { get; init; } = "";
    public bool IsBoot { get; init; }
    public bool IsSystem { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsOffline { get; init; }
    public long LargestFree { get; init; }
    public IReadOnlyList<Partition> Partitions { get; init; } = [];
    public FsId? Id { get; init; }
    public string UniqueId { get; init; } = "";
    public string Serial { get; init; } = "";
    public string DiskGuid { get; init; } = "";
    public uint? Signature { get; init; }
    public int SectorSize { get; init; } = 512;

    /// <summary>Test disks only: this one plays the rescue stick.</summary>
    public bool Stick { get; init; }
    public string WindowsLine { get; init; } = "";
    public string ImagePath { get; init; } = "";

    public string Model => Name.Trim();
    public bool NoMedia => Size < 1 << 20;
    public bool IsRaw => Style is "RAW" or "Unknown" or "";
    public bool Removable => BusType is "USB" or "SD" or "MMC";
    public IEnumerable<string> Letters => Partitions.Select(p => p.Letter).Where(l => l.Length > 0);

    /// <summary>What tells a disk again after a new look: its unique ID, else its serial and size.</summary>
    public string Key => UniqueId.Trim() is { Length: > 0 } u ? "u:" + u : Words.SerialOk(Serial) ? $"s:{Serial.Trim()}|{Size}" : "n:" + Number;

    /// <summary>The key as one safe word on a command line.</summary>
    public string KeyArg => new(Key.Select(c => char.IsAsciiLetterOrDigit(c) || ".:_-".Contains(c) ? c : '_').ToArray());

    /// <summary>Model, size and connection, for every question.</summary>
    public string Line => $"Disk {Number}:  {(Name.Length > 0 ? Name : "(no name)")},  {Words.Size(Size)}" + (BusType.Length > 0 ? ",  " + BusType : "");

    public string ShortId => Style switch
    {
        "GPT" when DiskGuid.Trim('{', '}', ' ') is { Length: > 0 } g => "GUID " + g[..Math.Min(8, g.Length)].ToLowerInvariant(),
        "GPT" => "GPT",
        "MBR" => "sig " + (Signature ?? 0).ToString("x8"),
        _ => "no table",
    };

    public string IdLine => $"{ShortId}, {SectorSize}-byte sectors" + (Words.SerialOk(Serial) ? ", serial " + Serial.Trim() : ", no usable serial");

    public (string Badge, string Label) Kind
    {
        get
        {
            var bus = BusType.Length > 0 && BusType is not ("Unknown" or "Spaces") ? $" ({BusType})" : "";
            return (BusType, Media) switch
            {
                ("NVMe", _) => ("NVMe", "NVMe SSD"),
                ("USB", "SSD") => ("USB", "USB (an SSD inside)"),
                ("USB", "HDD") => ("USB", "USB (a hard disk inside)"),
                ("USB", _) => ("USB", "USB"),
                ("SD" or "MMC", _) => ("SD", "SD card"),
                ("File Backed Virtual" or "File" or "Virtual", _) => ("VHD", "Virtual disk"),
                (_, "HDD") => ("HDD", "Hard disk" + bus),
                (_, "SSD") => ("SSD", "SSD" + bus),
                _ => ("Disk", BusType.Length > 0 && BusType != "Unknown" ? BusType + " disk" : "Disk"),
            };
        }
    }

    /// <summary>The bar's pieces in order: partitions, and the free space between and after them.</summary>
    public IReadOnlyList<(long Offset, long Size, Partition? Part)> Segments(long minFree = -1)
    {
        var all = new List<(long, long, Partition?)>();
        if (Size <= 0) return all;
        if (minFree < 0) minFree = Math.Max(8 << 20, Size / 100);
        long at = 0;
        foreach (var p in Partitions.OrderBy(p => p.Offset))
        {
            if (p.Offset - at >= minFree) all.Add((at, p.Offset - at, null));
            all.Add((p.Offset, p.Size, p));
            at = Math.Max(at, p.Offset + p.Size);
        }
        if (Partitions.Count > 0 && Size - at >= minFree) all.Add((at, Size - at, null));
        return all;
    }

    /// <summary>The warning lines for a question, when the target holds data Windows does not name.</summary>
    public IEnumerable<string> ForeignLines(Partition? part = null)
    {
        if (part is not null) return part is { Foreign: true, Id: { } id } ? id.WarnLines() : [];
        var lines = new List<string>();
        if (Id is not null) lines.AddRange(Id.WarnLines());
        lines.AddRange(Partitions.Where(p => p.Foreign).Select(p => $"Partition {p.Number}: {p.Id!.WarnLines()[0]}"));
        return lines;
    }
}

public sealed record DiskHealth(int Number, string Name, string Bus, string Health, long Size, bool CountersOk, int? Temp = null, int? PowerOnHours = null, int? Wear = null, int? ReadErrors = null, int? WriteErrors = null);

/// <summary>The disk tools' shared sentences.</summary>
public static class Words
{
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    /// <summary>"931.5 GB": binary units, as Windows shows them. Decimal only against what is printed on a drive.</summary>
    public static string Size(double bytes, bool dec = false)
    {
        var k = dec ? 1000.0 : 1024.0;
        return bytes >= k * k * k * k ? (bytes / (k * k * k * k)).ToString("N1", inv) + " TB"
            : bytes >= k * k * k ? (bytes / (k * k * k)).ToString("N1", inv) + " GB"
            : bytes >= k * k ? (bytes / (k * k)).ToString("N0", inv) + " MB"
            : (bytes / k).ToString("N0", inv) + " KB";
    }

    public static string SizeNote(double bytes) => $"Windows shows this as {Size(bytes)} ({(bytes >= 1e12 ? "it counts 1 TB as 1024 GB" : bytes >= 1e9 ? "it counts 1 GB as 1024 MB" : "it counts 1 MB as 1024 KB")}).";

    /// <summary>A real serial: six letters or digits or more, and not a placeholder.</summary>
    public static bool SerialOk(string? serial)
    {
        var s = new string((serial ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return s.Length >= 6 && !System.Text.RegularExpressions.Regex.IsMatch(s, "^(0+|F+|1234567890.*|123456.*|DEFAULTSTRING|TOBEFILLEDBYOEM|NONE|UNKNOWN)$");
    }

    private static string Done(string doing) => doing switch
    {
        "wipe" => "wiped", "test" => "tested", "copy" => "copied", "copyfrom" => "copied from", "copyto" => "copied to", "change" => "changed", "search" => "searched", "use" or "" => "used", _ => doing,
    };

    public static string Why(string reason, string doing = "use") => reason switch
    {
        "stick" => "This is the IanitorPE stick.",
        "source" => "IanitorPE was started from this disk.",
        "running" => "This disk holds the running IanitorPE (X:).",
        "system" => "This is the disk the running Windows started from.",
        "nomedia" => "There is no card or disk in this drive.",
        "outside" => $"Outside IanitorPE only virtual test disks (VHD/VHDX) can be {Done(doing)}.",
        _ => "",
    };

    /// <summary>The line outside the card: "Disk 1 cannot be wiped. It is the IanitorPE stick."</summary>
    public static string Refusal(int number, string doing, string why)
    {
        var head = $"Disk {number} cannot be {Done(doing)}";
        var w = why.Trim();
        if (w.Length == 0) return head + ".";
        var m = System.Text.RegularExpressions.Regex.Match(w, @"^In use: (.+?)\. (Wait until|You can go on)");
        if (m.Success) return head + " now: " + System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"\bthis disk\b", "it") + ".";
        if (w.StartsWith("This is ", StringComparison.Ordinal)) w = "It is " + w[8..];
        if (w.StartsWith("This disk ", StringComparison.Ordinal)) w = "It " + w[10..];
        w = System.Text.RegularExpressions.Regex.Replace(w, @"\bthis disk\b", "it");
        if (!w.EndsWith('.')) w += ".";
        return head + ". " + char.ToUpperInvariant(w[0]) + w[1..];
    }

    /// <summary>The words of an in-use note, so that every tool says the same about the same work.</summary>
    public static string Doing(string what) => what switch
    {
        "format" => "formatting a partition on this disk",
        "resize" => "resizing a partition on this disk",
        "delete" => "deleting a partition on this disk",
        "chkdsk" => "repairing a partition on this disk (chkdsk /f)",
        "newpart" => "making a partition on this disk",
        "init" => "setting up this disk (a new partition table)",
        "online" => "bringing this disk online",
        "offline" => "taking this disk offline",
        "readonly" => "changing whether this disk can be written",
        "restore" => "writing a saved partition table back to this disk",
        "search" => "searching this disk for lost partitions",
        "writetable" => "writing a partition table to this disk",
        _ => "working on this disk",
    };

    public static string Tool(string tool) => tool switch
    {
        "disk-general" => "Disk Generalmajor",
        "effigi" => "Effigi",
        "footgun" => "Viper",
        "fakecheck" => "Litmus (fake drive check)",
        "unformat" => "Salvage (recover formatted disk)",
        "testdisk" => "TestDisk-I",
        "diskspace" => "Disk space",
        _ => tool,
    };
}
