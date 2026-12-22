using System.Buffers.Binary;
using System.Text;

namespace Generalmajor.Engine;

public sealed record EffigiPart(int Index, long Offset, long Size, string Kind)
{
    public string TypeGuid { get; init; } = "";
    public int? MbrType { get; init; }
    public ulong Attributes { get; init; }
    public string Name { get; init; } = "";
    public string Fs { get; init; } = "";
    public bool IsNtfs { get; init; }

    public string Label
    {
        get
        {
            var k = Kind switch { "efi" => "EFI system", "msr" => "Microsoft reserved", "recovery" => "Recovery", "data" => "Data", "extended" => "Extended (logical partitions)", "dynamic" => "Dynamic disk", _ => "Partition" };
            return $"Partition {Index} ({k}{(Fs.Length > 0 && Fs != k ? ", " + Fs : "")})";
        }
    }
}

/// <summary>A partition table, read by the copy itself: the same code for disks and image files.</summary>
public sealed record EffigiTable
{
    public const string Efi = "C12A7328-F81F-11D2-BA4B-00A0C93EC93B", Msr = "E3C9E316-0B5C-4DB8-817D-F92DF00215AE", Recovery = "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC", Data = "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7";
    private static readonly string[] dynamic = ["5808C8AA-7E8F-42E0-85D2-E1E90434CFB3", "AF9B60A0-1431-4F62-BC68-3311714A69AD"];

    public string Style { get; init; } = "RAW";
    public Guid DiskGuid { get; init; }
    public uint Signature { get; init; }
    public IReadOnlyList<EffigiPart> Parts { get; init; } = [];
    public int EntryCount { get; init; }
    public int EntrySize { get; init; }
    public long EntriesAt { get; init; }
    public long FirstUsable { get; init; }
    public byte[] Entries { get; init; } = [];
    public string Note { get; init; } = "";

    public static string KindOf(string gpt, int? mbr) => gpt.Trim('{', '}').ToUpperInvariant() switch
    {
        Efi => "efi", Msr => "msr", Recovery => "recovery", Data => "data",
        "" => mbr switch { 0x05 or 0x0F or 0x85 => "extended", 0x27 => "recovery", 0xEF => "efi", 0x42 => "dynamic", 0x07 or 0x0B or 0x0C or 0x0E or 0x06 or 0x17 => "data", _ => "other" },
        var t => dynamic.Contains(t) ? "dynamic" : "other",
    };

    private static bool IsGpt(byte[] b, int at) => b.Length >= at + 92 && b.AsSpan(at, 8).SequenceEqual("EFI PART"u8);

    /// <summary>GPT: the first header, else the spare one at the end: a failing disk may have lost the first. MBR: the four entries.</summary>
    public static EffigiTable Read(IEffigiMedium m, int sector)
    {
        var head = m.Bytes(0, (int)Math.Min(1 << 20, m.Size), sector);
        if (head.Length < 2 * sector) return new();
        var signed = head[510] == 0x55 && head[511] == 0xAA;
        if (!signed && !IsGpt(head, sector)) return new();
        var (buf, at, note) = (head, sector, "");
        if (!IsGpt(head, sector))
        {
            if (Enumerable.Range(0, 4).Any(e => head[446 + 16 * e + 4] == 0xEE))
            {
                (buf, at) = (m.Bytes(m.Size / sector * sector - sector, sector, sector), 0);
                if (IsGpt(buf, 0)) note = "The disk's main partition table is damaged. A spare copy of it was used instead.";
            }
            if (note.Length == 0) return Mbr(head, sector);
        }
        var h = buf.AsSpan(at, 92).ToArray();
        var lba = BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(72));
        var (n, size) = (BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(80)), BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(84)));
        if (size is < 128 or > 4096 || n > 4096 || lba > (ulong)(m.Size / sector)) throw new EffigiException($"The partition table of this disk looks wrong ({n} entries of {size} bytes).");
        var entries = m.Bytes((long)lba * sector, (int)(n * size), sector);
        var parts = new List<EffigiPart>();
        for (var i = 0; i < n; i++)
        {
            var e = entries.AsSpan((int)(i * size), (int)size);
            var type = new Guid(e[..16]);
            if (type == Guid.Empty) continue;
            var (first, last) = (BinaryPrimitives.ReadUInt64LittleEndian(e[32..]), BinaryPrimitives.ReadUInt64LittleEndian(e[40..]));
            if (last < first || last >= (ulong)(m.Size / sector)) throw new EffigiException($"The partition table of this disk looks wrong (partition {i + 1} ends outside the disk).");
            var t = type.ToString().ToUpperInvariant();
            parts.Add(new(i + 1, (long)first * sector, (long)(last - first + 1) * sector, KindOf(t, null))
            {
                TypeGuid = t, Attributes = BinaryPrimitives.ReadUInt64LittleEndian(e[48..]), Name = Encoding.Unicode.GetString(e.Slice(56, 72)).TrimEnd('\0'),
            });
        }
        return new()
        {
            Style = "GPT", DiskGuid = new(h.AsSpan(56, 16)), EntryCount = (int)n, EntrySize = (int)size, EntriesAt = note.Length > 0 ? 2 : (long)lba, FirstUsable = (long)BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(40)),
            Entries = entries, Parts = parts.OrderBy(p => p.Offset).ToList(), Note = note,
        };
    }

    private static EffigiTable Mbr(byte[] head, int sector)
    {
        var parts = new List<EffigiPart>();
        for (var i = 0; i < 4; i++)
        {
            var e = head.AsSpan(446 + 16 * i, 16);
            var count = BinaryPrimitives.ReadUInt32LittleEndian(e[12..]);
            if (e[4] == 0 || count == 0) continue;
            parts.Add(new(i + 1, BinaryPrimitives.ReadUInt32LittleEndian(e[8..]) * (long)sector, count * (long)sector, KindOf("", e[4])) { MbrType = e[4] });
        }
        return new() { Style = "MBR", Signature = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(440)), Parts = parts.OrderBy(p => p.Offset).ToList() };
    }
}

/// <summary>A disk, or an image file that stands for one.</summary>
public sealed record EffigiDisk
{
    public required Disk Disk { get; init; }

    /// <summary>What is opened: the device's name or the file's path. Empty: a test disk with nothing behind it.</summary>
    public string Target { get; init; } = "";

    /// <summary>Everything is in a file: no real disk is touched.</summary>
    public bool IsFile { get; init; }

    public EffigiTable Table { get; init; } = new();
    public string TableNote { get; init; } = "";
    public IReadOnlyList<string> Refuse { get; init; } = [];

    public string ImageFile { get; init; } = "";
    public string ImageFormat { get; init; } = "";

    /// <summary>The copy goes into this image file. It stays the From disk exactly.</summary>
    public bool IsImageTarget { get; init; }

    /// <summary>Written directly into the final image (e.g. native VirtDisk dynamic .vhdx) without a raw working copy.</summary>
    public bool DirectTarget { get; init; }

    /// <summary>A .img as the From disk: copied whole.</summary>
    public bool WholeOnly { get; init; }

    public int Number => Disk.Number;
    public string Model => Disk.Model;
    public string Serial => Disk.Serial.Trim();
    public long Size => Disk.Size;
    public int Sector => Disk.SectorSize;
    public string Style => Table.Style;
    public IReadOnlyList<EffigiPart> Parts => Table.Parts;

    private string Layout => string.Join(';', Parts.Select(p => $"{p.Offset}+{p.Size}"));

    /// <summary>What tells the disk again though its partitions change.</summary>
    public string Key => ImageFile.Length > 0 ? "image:" + Path.GetFullPath(ImageFile).ToLowerInvariant() : Words.SerialOk(Serial) ? "serial:" + Serial : $"model:{Model}|size:{Size}";

    /// <summary>No usable serial. Its layout is no proof either: a half-done copy has the From disk's.</summary>
    public bool NeedsUniqueId => Key.StartsWith("model:", StringComparison.Ordinal);

    /// <summary>The same, with the layout where there is no serial.</summary>
    public string Identity => NeedsUniqueId ? $"{Key}|layout:{Layout}" : Key;

    /// <summary>For the card: with the partitions as the copy itself reads them.</summary>
    public Disk Shown => Disk with
    {
        Style = Style, DiskGuid = Table.DiskGuid == Guid.Empty ? Disk.DiskGuid : Table.DiskGuid.ToString(), Signature = Style == "MBR" ? Table.Signature : Disk.Signature,
        Partitions = Parts.Select(p => new Partition
        {
            Number = p.Index, Offset = p.Offset, Size = p.Size, Label = p.Name, FileSystem = p.Fs, Type = p.Kind switch { "efi" => "System", "msr" => "Reserved", "recovery" => "Recovery", var k => k },
        }).ToList(),
    };

    /// <summary>The words on a piece of the card's bar.</summary>
    public static string PartText(Partition p)
    {
        var k = p.Type switch { "System" => "EFI", "Reserved" => "MSR", "Recovery" => "Recovery", "extended" => "Extended", "dynamic" => "Dynamic", _ => "" };
        var t = k.Length > 0 ? k : p.Label.Trim() is { Length: > 0 } n && !n.StartsWith("Basic data", StringComparison.OrdinalIgnoreCase) ? n : "Data";
        if (p.FileSystem.Length > 0 && (k.Length == 0 || !p.FileSystem.StartsWith(k, StringComparison.OrdinalIgnoreCase))) t += " " + p.FileSystem;
        return t + "  " + Words.Size(p.Size);
    }

    public static IReadOnlyList<EffigiDisk> All(IStorage storage)
    {
        var disks = storage.Read();
        var stick = Stick.Find(storage, disks);
        return disks.Select(d => Of(d, stick, storage.IsTest)).ToList();
    }

    public static EffigiDisk Of(Disk d, Stick stick, bool test)
    {
        var file = d.ImagePath;
        if (file.Length > 0 && File.Exists(file)) d = d with { Size = new FileInfo(file).Length };
        var refuse = new List<string>();
        if (stick.Where(d) is { Length: > 0 } where) refuse.Add(Words.Why(where));
        if (d.IsBoot || d.IsSystem) refuse.Add(Words.Why("system"));
        if (d.NoMedia) refuse.Add(Words.Why("nomedia"));
        var e = new EffigiDisk { Disk = d, Target = test ? file : RawDisk.Name(d.Number), IsFile = test, Refuse = refuse };
        return d.NoMedia ? e : e.WithTable();
    }

    public EffigiDisk WithTable(Func<EffigiDisk, bool, IEffigiMedium>? open = null)
    {
        // Windows' own list speaks where the disk cannot be read: a test disk of words only, or no administrator.
        var listed = new EffigiTable
        {
            Style = Disk.Style is "GPT" or "MBR" ? Disk.Style : "RAW", Signature = Disk.Signature ?? 0,
            Parts = Disk.Partitions.Select(p => new EffigiPart(p.Number, p.Offset, p.Size, EffigiTable.KindOf(p.GptType, p.MbrType)) { TypeGuid = p.GptType.Trim('{', '}').ToUpperInvariant(), MbrType = p.MbrType, Fs = p.FileSystem.Length > 0 ? p.FileSystem : p.Id?.Name ?? "", IsNtfs = p.FileSystem == "NTFS" }).ToList(),
        };
        if (Target.Length == 0) return this with { Table = listed };
        try
        {
            using var m = (open ?? EffigiMedium.Open)(this, false);
            var t = EffigiTable.Read(m, Sector);
            using var source = ByteSource.Open(Target, Size);
            return this with { TableNote = t.Note, Table = t with { Parts = t.Parts.Select(p => Known(p, m, source)).ToList() } };
        }
        catch (EffigiException x) { return this with { Table = listed, TableNote = x.Message }; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return this with { Table = listed, TableNote = "The partition table of this disk could not be read." }; }
    }

    private EffigiPart Known(EffigiPart p, IEffigiMedium m, ByteSource? source)
    {
        var ntfs = false;
        try { ntfs = EffigiNtfs.Look(m, p.Offset, Sector) is not null; } catch (IOException) { }
        if (ntfs) return p with { Fs = "NTFS", IsNtfs = true };
        var id = Probe.Resolve(source, p.Offset, p.Size, p.TypeGuid, p.MbrType);
        return p with { Fs = id is null ? Disk.Partitions.FirstOrDefault(x => x.Offset == p.Offset)?.FileSystem ?? "" : id.Note.Length > 0 ? id.Note : id.Name };
    }

    /// <summary>Why nothing may ever write this disk, whatever was picked.</summary>
    public static string NeverWrite(EffigiDisk d, bool pe)
    {
        if (d.Refuse.Count > 0) return d.Refuse[0];
        if (d.Disk.IsBoot || d.Disk.IsSystem) return Words.Why("system");
        return !d.IsFile && !pe && d.Disk.BusType != "File Backed Virtual" ? Words.Why("outside", "copyto") : "";
    }

    /// <summary>Why it cannot be the To disk, in plain words; none when it can.</summary>
    public static IReadOnlyList<string> NewWhy(EffigiDisk old, EffigiDisk to, bool? pe = null)
    {
        var why = new List<string>(to.Refuse);
        // A layout is no proof: a copy that was stopped has already put the From disk's layout on the To disk.
        var same = to.Identity == old.Identity && (!to.Identity.Contains("|layout:") || (to.Disk.UniqueId.Length > 0 && to.Disk.UniqueId == old.Disk.UniqueId));
        if (same || (to.Target.Length > 0 && to.Target.Equals(old.Target, StringComparison.OrdinalIgnoreCase)) || (to.Number == old.Number && to.IsFile == old.IsFile)) why.Add("This is the From disk.");
        if (to.Size < old.Size) why.Add($"Too small: {Words.Size(to.Size)}, the From disk is {Words.Size(old.Size)}. The To disk must be at least as big.");
        if (to.Sector != old.Sector) why.Add($"The two disks use different sector sizes ({to.Sector}-byte against {old.Sector}-byte), so the copy cannot be started.");
        if (to.Disk.IsReadOnly) why.Add("It is write-protected: unlock it first.");
        if (NeverWrite(to with { Refuse = [] }, pe ?? Pc.IsPe) is { Length: > 0 } never && !why.Contains(never)) why.Add(never);
        return why;
    }

    /// <summary>The disk looked at again, right before it is read or written. Nothing when it is still the one that was picked.</summary>
    public string StillSame(IStorage storage)
    {
        if (IsFile)
        {
            return !File.Exists(Target) && !Directory.Exists(Target) ? $"The image {Target} is gone." : EffigiImages.DiskSize(this) != Size ? $"The image {Target} changed." : "";
        }
        return storage.Again(Number) is not { } d || d.UniqueId != Disk.UniqueId || d.Size != Size || d.Model != Model || d.Serial.Trim() != Serial
            ? $"Disk {Number} changed since it was picked (was a disk plugged in or out?). Nothing was done." : "";
    }

    /// <summary>Is this the To disk that was picked? One without a serial is told by its layout; a copy that goes on has put the From disk's layout there itself.</summary>
    public bool IsPicked(string picked, EffigiDisk old, bool resumed) =>
        picked.Length == 0 || Identity == picked || (resumed && picked.StartsWith(Key + "|layout:", StringComparison.Ordinal) && Layout.Length > 0 && Layout == old.Layout);
}
