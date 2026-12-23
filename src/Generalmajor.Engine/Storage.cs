using System.Management;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Generalmajor.Engine;

/// <summary>The disks: Windows' own, or test ones from a file. Every change goes through <see cref="Changes"/>, which asks first.</summary>
public interface IStorage
{
    /// <summary>Test disks: nothing on any real disk is read or changed.</summary>
    bool IsTest { get; }

    IReadOnlyList<Disk> Read();

    /// <summary>One cheap line that changes when a disk comes, goes or is partitioned.</summary>
    string Signature();

    /// <summary>The disk as it is this moment, without its partitions' contents. Null when it is gone.</summary>
    Disk? Again(int number);

    IReadOnlyList<DiskHealth> Health();

    (long Min, long Max)? SupportedSize(int disk, int partition);

    void Rescan();
    void SetOffline(int disk, bool offline);
    void SetReadOnly(int disk, bool readOnly);
    void Initialise(int disk, bool gpt);

    /// <summary>Fills the largest free space, formats it NTFS and gives it the next free letter.</summary>
    void NewPartition(int disk, string label = "");

    /// <summary>An empty letter takes the letter away; null gives the next free one.</summary>
    void SetLetter(int disk, int partition, string oldLetter, string? letter);

    /// <summary>Also while programs have files open on it: they lose them, so whoever asks for this says so first.</summary>
    void Format(int disk, int partition, string fileSystem, string label);
    void Resize(int disk, int partition, long size);
    void SetActive(int disk, int partition);
    void Delete(int disk, int partition);
}

public sealed class StorageException(string message) : Exception(message);

/// <summary>Test disks from a JSON file, in the shape Ianitor's tests use. It refuses every change.</summary>
public sealed class FakeStorage(string path) : IStorage
{
    private sealed record Part(int Number, string? Letter, long Offset, long Size, string? Type, bool IsActive, string? FileSystem, string? Label, long? FreeSpace, string? GptType, int? MbrType, string? Image);

    private sealed record Whole(int Number, string? Name, long Size, string? Style, string? BusType, string? Media, bool IsBoot, bool IsSystem, bool IsReadOnly, bool IsOffline, long LargestFree,
        string? Serial, string? UniqueId, string? DiskGuid, uint? Signature, bool Stick, string? WindowsLine, string? Image, string? DiskImage, List<Part?>? Partitions);

    private static readonly JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    /// <summary>The window's pictures of "a disk came or went" point this at a second file.</summary>
    public string File_ { get; set; } = Path.GetFullPath(path);

    public bool IsTest => true;

    private string Beside(string name) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(File_)!, name));

    public IReadOnlyList<Disk> Read() => (JsonSerializer.Deserialize<List<Whole>>(File.ReadAllText(File_), options) ?? []).Select(f =>
    {
        var parts = (f.Partitions ?? []).OfType<Part>().Select(p =>
        {
            using var source = p.Image is null ? null : ByteSource.Open(Beside(p.Image));
            return new Partition
            {
                Number = p.Number, Letter = p.Letter ?? "", Offset = p.Offset, Size = p.Size, Type = p.Type ?? "", IsActive = p.IsActive, FileSystem = p.FileSystem ?? "", Label = p.Label ?? "",
                FreeSpace = p.FreeSpace, GptType = p.GptType ?? "", MbrType = p.MbrType, Id = Probe.Resolve(source, 0, source is null ? p.Size : Math.Min(p.Size, source.Size), p.GptType ?? "", p.MbrType),
            };
        }).ToList();
        using var whole = f.Image is null || parts.Count > 0 ? null : ByteSource.Open(Beside(f.Image));
        return new Disk
        {
            Number = f.Number, Name = f.Name ?? "", Size = f.Size, Style = f.Style ?? "", BusType = f.BusType ?? "", Media = f.Media ?? "", IsBoot = f.IsBoot, IsSystem = f.IsSystem, IsReadOnly = f.IsReadOnly,
            IsOffline = f.IsOffline, LargestFree = f.LargestFree, Partitions = parts, Id = Probe.Signature(whole, 0, whole?.Size ?? 0), UniqueId = f.UniqueId is { Length: > 0 } u ? u : "FAKE-" + f.Number,
            Serial = f.Serial is { Length: > 0 } s ? s : "FAKE", DiskGuid = f.DiskGuid ?? "", Signature = f.Signature, Stick = f.Stick, WindowsLine = f.WindowsLine ?? "", ImagePath = f.DiskImage is null ? "" : Beside(f.DiskImage),
        };
    }).OrderBy(d => d.Number).ToList();

    public string Signature() => new FileInfo(File_) is { Exists: true } f ? $"fake|{f.LastWriteTimeUtc.Ticks}|{f.Length}" : "fake|gone";

    public Disk? Again(int number) => Read().FirstOrDefault(d => d.Number == number);

    public IReadOnlyList<DiskHealth> Health() =>
    [
        new(0, "INTEL SSDPEKNW010T8", "NVMe", "Healthy", 1024209543168, true, 61, 3120, 4, 0, 0),
        new(1, "Samsung SSD 870 EVO 4TB", "SATA", "Warning", 4000787030016, true, 34, 21900, 72, 3, 0),
        new(2, "Kingston DataTraveler 3.0", "USB", "Healthy", 62008590336, false),
    ];

    public (long Min, long Max)? SupportedSize(int disk, int partition) => null;

    private static StorageException Refused() => new("Test disks: nothing was changed.");

    public void Rescan() { }
    public void SetOffline(int disk, bool offline) => throw Refused();
    public void SetReadOnly(int disk, bool readOnly) => throw Refused();
    public void Initialise(int disk, bool gpt) => throw Refused();
    public void NewPartition(int disk, string label = "") => throw Refused();
    public void SetLetter(int disk, int partition, string oldLetter, string? letter) => throw Refused();
    public void Format(int disk, int partition, string fileSystem, string label) => throw Refused();
    public void Resize(int disk, int partition, long size) => throw Refused();
    public void SetActive(int disk, int partition) => throw Refused();
    public void Delete(int disk, int partition) => throw Refused();
}

/// <summary>Windows' Storage API, the same one Get-Disk and its family use.</summary>
public sealed class WindowsStorage : IStorage
{
    private const string Namespace = @"\\.\root\Microsoft\Windows\Storage";

    public bool IsTest => false;

    private static List<ManagementObject> Query(string query)
    {
        using var s = new ManagementObjectSearcher(new ManagementScope(Namespace), new ObjectQuery(query));
        using var all = s.Get();
        return all.Cast<ManagementObject>().ToList();
    }

    private static T? Get<T>(ManagementBaseObject o, string name)
    {
        try { return o[name] is { } v ? (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture) : default; }
        catch (Exception e) when (e is ManagementException or InvalidCastException or OverflowException or FormatException) { return default; }
    }

    private static string Text(ManagementBaseObject o, string name) => Get<string>(o, name)?.Trim() ?? "";

    private static string LetterOf(ManagementBaseObject o) => Get<int>(o, "DriveLetter") is > 0 and var c ? ((char)c).ToString().ToUpperInvariant() : "";

    private static string Bus(int v) => v switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "1394", 5 => "SSA", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
        14 => "Virtual", 15 => "File Backed Virtual", 16 => "Spaces", 17 => "NVMe", 18 => "SCM", _ => "Unknown",
    };

    private static string Media(int v) => v switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Unspecified" };

    private static string HealthWord(int v) => v switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" };

    private static string TypeWord(string gpt, int? mbr) => gpt.Trim('{', '}').ToLowerInvariant() switch
    {
        "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" => "System",
        "e3c9e316-0b5c-4db8-817d-f92df00215ae" => "Reserved",
        "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7" => "Basic",
        "de94bba4-06d1-4d40-a16a-bfd50179d6ac" => "Recovery",
        "" => mbr switch { 1 => "FAT12", 4 => "FAT16", 5 or 15 => "Extended", 6 => "Huge", 7 => "IFS", 11 or 12 => "FAT32", _ => "Unknown" },
        _ => "Unknown",
    };

    private static Disk Basic(ManagementObject d, IReadOnlyDictionary<string, string>? media = null) => new()
    {
        Number = Get<int>(d, "Number"), Name = Get<string>(d, "FriendlyName") ?? "", Size = Get<long>(d, "Size"), Style = Get<int>(d, "PartitionStyle") switch { 1 => "MBR", 2 => "GPT", _ => "RAW" },
        Health = HealthWord(Get<int>(d, "HealthStatus")), BusType = Bus(Get<int>(d, "BusType")), Media = media?.GetValueOrDefault(Text(d, "Number")) ?? "", IsBoot = Get<bool>(d, "IsBoot"), IsSystem = Get<bool>(d, "IsSystem"),
        IsReadOnly = Get<bool>(d, "IsReadOnly"), IsOffline = Get<bool>(d, "IsOffline"), LargestFree = Get<long>(d, "LargestFreeExtent"), UniqueId = Get<string>(d, "UniqueId") ?? "", Serial = Text(d, "SerialNumber"),
        DiskGuid = Text(d, "Guid"), Signature = Get<uint?>(d, "Signature"), SectorSize = Get<int>(d, "LogicalSectorSize") is > 0 and var s ? s : 512,
    };

    public IReadOnlyList<Disk> Read()
    {
        var media = new Dictionary<string, string>();
        try { foreach (var p in Query("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk")) media[Text(p, "DeviceId")] = Media(Get<int>(p, "MediaType")); }
        catch (ManagementException) { }
        List<ManagementObject> disks;
        try { disks = Query("SELECT * FROM MSFT_Disk"); } catch (ManagementException) { return []; }
        return disks.Select(o =>
        {
            var d = Basic(o, media);
            // Only an administrator can read what is on the disk; otherwise the partition's type alone names it.
            using var source = ByteSource.Open(RawDisk.Name(d.Number), d.Size);
            var parts = new List<Partition>();
            try
            {
                foreach (var p in Query("SELECT * FROM MSFT_Partition WHERE DiskNumber = " + d.Number))
                {
                    var (gpt, mbr) = (Text(p, "GptType"), Get<int?>(p, "MbrType"));
                    var (fs, label, free) = ("", "", (long?)null);
                    try
                    {
                        using var related = p.GetRelated("MSFT_Volume");
                        if (related.Cast<ManagementObject>().FirstOrDefault() is { } v) (fs, label, free) = (Text(v, "FileSystem"), Text(v, "FileSystemLabel"), Get<long?>(v, "SizeRemaining"));
                    }
                    catch (ManagementException) { }
                    var (offset, size) = (Get<long>(p, "Offset"), Get<long>(p, "Size"));
                    parts.Add(new()
                    {
                        Number = Get<int>(p, "PartitionNumber"), Letter = LetterOf(p), Offset = offset, Size = size, Type = TypeWord(gpt, mbr), IsActive = Get<bool>(p, "IsActive"), FileSystem = fs, Label = label,
                        FreeSpace = fs.Length > 0 ? free : null, GptType = gpt, MbrType = mbr, Id = Probe.Resolve(source, offset, size, gpt, mbr),
                    });
                }
            }
            catch (ManagementException) { }
            return d with { Partitions = parts.OrderBy(p => p.Offset).ToList(), Id = parts.Count == 0 ? Probe.Signature(source, 0, d.Size) : null };
        }).OrderBy(d => d.Number).ToList();
    }

    public string Signature()
    {
        try
        {
            return string.Join(';', Query("SELECT Number, UniqueId, Size, NumberOfPartitions, IsOffline, PartitionStyle FROM MSFT_Disk").OrderBy(d => Get<int>(d, "Number"))
                .Select(d => string.Join('|', Text(d, "Number"), Text(d, "UniqueId"), Text(d, "Size"), Text(d, "NumberOfPartitions"), Text(d, "IsOffline"), Text(d, "PartitionStyle"))));
        }
        catch (ManagementException) { return ""; }
    }

    private static ManagementObject One(string query, string gone) => Query(query).FirstOrDefault() ?? throw new StorageException(gone);

    private static ManagementObject DiskObject(int number) => One("SELECT * FROM MSFT_Disk WHERE Number = " + number, $"Disk {number} is not here any more.");

    private static ManagementObject PartObject(int disk, int part) => One($"SELECT * FROM MSFT_Partition WHERE DiskNumber = {disk} AND PartitionNumber = {part}", $"Partition {part} of disk {disk} is not here any more.");

    public Disk? Again(int number)
    {
        try
        {
            return Query("SELECT * FROM MSFT_Disk WHERE Number = " + number).FirstOrDefault() is { } d
                ? Basic(d) with { Partitions = Query("SELECT * FROM MSFT_Partition WHERE DiskNumber = " + number).Select(p => new Partition { Number = Get<int>(p, "PartitionNumber"), Letter = LetterOf(p), Offset = Get<long>(p, "Offset"), Size = Get<long>(p, "Size") }).ToList() }
                : null;
        }
        catch (ManagementException) { return null; }
    }

    public IReadOnlyList<DiskHealth> Health()
    {
        try
        {
            return Query("SELECT * FROM MSFT_PhysicalDisk").Select(d =>
            {
                var h = new DiskHealth(int.TryParse(Text(d, "DeviceId"), out var n) ? n : int.MaxValue, Text(d, "FriendlyName"), Bus(Get<int>(d, "BusType")), HealthWord(Get<int>(d, "HealthStatus")), Get<long>(d, "Size"), false);
                try
                {
                    using var related = d.GetRelated("MSFT_StorageReliabilityCounter");
                    if (related.Cast<ManagementObject>().FirstOrDefault() is { } c)
                        h = h with { CountersOk = true, Temp = Get<int?>(c, "Temperature"), PowerOnHours = Get<int?>(c, "PowerOnHours"), Wear = Get<int?>(c, "Wear"), ReadErrors = Get<int?>(c, "ReadErrorsUncorrected"), WriteErrors = Get<int?>(c, "WriteErrorsUncorrected") };
                }
                catch (ManagementException) { }
                return h;
            }).OrderBy(h => h.Number).ToList();
        }
        catch (ManagementException) { return []; }
    }

    private static ManagementBaseObject Call(ManagementObject o, string method, params (string Name, object? Value)[] args)
    {
        ManagementBaseObject result;
        try
        {
            using var input = o.GetMethodParameters(method);
            foreach (var (name, value) in args) input[name] = value;
            result = o.InvokeMethod(method, input, new() { Timeout = TimeSpan.MaxValue });
        }
        catch (ManagementException e) { throw new StorageException(e.Message); }
        catch (UnauthorizedAccessException) { throw new StorageException("Access denied."); }
        if (Get<uint>(result, "ReturnValue") is not 0 and var code) throw new StorageException(Why(code, result));
        return result;
    }

    private static string Why(uint code, ManagementBaseObject result)
    {
        try { if (result["ExtendedStatus"] is ManagementBaseObject e && Text(e, "Message") is { Length: > 0 } m) return m; } catch (ManagementException) { }
        return code switch
        {
            1 => "This disk cannot do that.", 4 => "Windows could not do it (failed).", 5 => "Windows refused a value it was given.", 4097 => "Windows does not support that size here.", 40001 => "Access denied.",
            40002 => "Windows had too little memory or room for it.", 41000 => "The disk has not been initialised.", 41001 => "The disk has been initialised already.", 41002 => "The disk is read-only.", 41003 => "The disk is offline.",
            41004 => "The disk's partition limit has been reached.", 41010 => "The disk holds the running Windows or its page file.", 42002 => "That drive letter is in use.", 42007 => "The drive letter or path is in use.", 42008 => "The partition holds the running Windows or its page file.",
            42010 => "Windows does not allow that on a partition it needs itself.", 43006 => "Windows says the drive is read-only. If it is not, a program may be using it: close the programs and windows that use this drive, and try again.",
            _ => $"Windows refused it (code {code}).",
        };
    }

    public (long Min, long Max)? SupportedSize(int disk, int partition)
    {
        try { var r = Call(PartObject(disk, partition), "GetSupportedSize"); return (Get<long>(r, "SizeMin"), Get<long>(r, "SizeMax")); }
        catch (Exception e) when (e is StorageException or ManagementException) { return null; }
    }

    public void Rescan()
    {
        try { foreach (var p in Query("SELECT * FROM MSFT_StorageSetting")) Call(p, "UpdateHostStorageCache"); } catch (Exception e) when (e is StorageException or ManagementException) { }
    }

    public void SetOffline(int disk, bool offline)
    {
        if (offline) Flush(disk);
        Call(DiskObject(disk), offline ? "Offline" : "Online");
    }

    public void SetReadOnly(int disk, bool readOnly)
    {
        if (readOnly) Flush(disk);
        Call(DiskObject(disk), "SetAttributes", ("IsReadOnly", readOnly));
    }

    /// <summary>Has Windows write what it still holds back in memory: else files copied a moment ago are lost, also from a table put back later.</summary>
    private void Flush(int disk)
    {
        foreach (var letter in Again(disk)?.Letters ?? [])
            try
            {
                using var h = RawDisk.OpenWrite($@"\\.\{letter}:");
                RandomAccess.FlushToDisk(h);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    public void Initialise(int disk, bool gpt) => Call(DiskObject(disk), "Initialize", ("PartitionStyle", (ushort)(gpt ? 2 : 1)));

    public void NewPartition(int disk, string label = "")
    {
        var r = Call(DiskObject(disk), "CreatePartition", ("UseMaximumSize", true));
        if (r["CreatedPartition"] is not ManagementBaseObject made) throw new StorageException("The partition was made, but Windows did not say which it is. Press Refresh.");
        var part = Get<int>(made, "PartitionNumber");
        Format(disk, part, "NTFS", label);
        // Only now: at the letter of an unformatted partition, Windows asks whether to format it.
        if (Again(disk)?.Partitions.FirstOrDefault(p => p.Number == part) is { Letter: "" }) SetLetter(disk, part, "", null);
    }

    public void SetLetter(int disk, int partition, string oldLetter, string? letter)
    {
        if (letter is { Length: > 0 } && letter != oldLetter && DriveInfo.GetDrives().Any(d => d.Name.StartsWith(letter, StringComparison.OrdinalIgnoreCase))) throw new StorageException($"{letter}: is in use.");
        if (letter is not null && letter == oldLetter) return;
        if (oldLetter.Length > 0) Call(PartObject(disk, partition), "RemoveAccessPath", ("AccessPath", oldLetter + @":\"));
        if (letter is "") return;
        try
        {
            if (letter is null) Call(PartObject(disk, partition), "AddAccessPath", ("AssignDriveLetter", true));
            else Call(PartObject(disk, partition), "AddAccessPath", ("AccessPath", letter + @":\"));
        }
        catch (StorageException) when (oldLetter.Length > 0)
        {
            Call(PartObject(disk, partition), "AddAccessPath", ("AccessPath", oldLetter + @":\"));
            throw;
        }
    }

    public void Format(int disk, int partition, string fileSystem, string label)
    {
        using var related = PartObject(disk, partition).GetRelated("MSFT_Volume");
        var v = related.Cast<ManagementObject>().FirstOrDefault() ?? throw new StorageException("Windows shows no volume on that partition.");
        // Without Force, Windows refuses with 43006 ("read only") while the volume cannot be locked, often just after a format, with no program to close.
        Call(v, "Format", ("FileSystem", fileSystem), ("FileSystemLabel", label), ("Full", false), ("Force", true));
    }

    public void Resize(int disk, int partition, long size) => Call(PartObject(disk, partition), "Resize", ("Size", (ulong)size));

    public void SetActive(int disk, int partition) => Call(PartObject(disk, partition), "SetAttributes", ("IsActive", true));

    public void Delete(int disk, int partition)
    {
        Flush(disk);
        Call(PartObject(disk, partition), "DeleteObject");
    }
}
