using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

public sealed record EffigiVolume(string Letter, string Root, string Label, string FileSystem, long Size, long Free, IReadOnlyList<int> Disks, bool IsStick, bool IsReadOnly)
{
    public string Name => $"{Letter}:{(Label.Length > 0 ? $" ({Label})" : "")}";
}

public sealed record EffigiImage(string Path, EffigiVolume Volume, string Format, long DiskSize, long FileSize, string Why)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>Image files as the From or the To side.</summary>
public static class EffigiImages
{
    public const string Dir = "Effigi images";

    /// <summary>What this program makes and reads by itself.</summary>
    public static readonly IReadOnlyList<string> Own = ["vhd", "img"];

    /// <summary>In the window's order. A disk becomes one of the first list, an image file one of the second.</summary>
    public static readonly IReadOnlyList<string> ForDisk = ["vhdx", "vhd", "img", "e01", "ex01", "zst", "clonezilla"], ForImage = ["vhdx", "vhd", "img", "qcow2", "vmdk", "vdi", "hdd", "e01", "ex01", "zst", "clonezilla"];

    private static readonly string[] foreign = ["qcow2", "vmdk", "vdi", "hdd", "dmg", "qed", "qcow", "bochs", "cloop"], raw = ["raw", "dd", "bin", "iso"];

    private static string Ending(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    public static string FormatOf(string path) => Ending(path) switch
    {
        "hds" => "hdd",
        var e when raw.Contains(e) => "img",
        var e when ForImage.Contains(e) || foreign.Contains(e) || e is "gz" or "xz" or "mrimgx" or "mrbakx" => e,
        _ => "",
    };

    public static string Text(string format) => format switch
    {
        "vhdx" => "VHDX: Windows and Hyper-V", "vhd" => "VHD: old Hyper-V, Azure", "img" => ".img: raw, for Linux tools", "qcow2" => "qcow2: QEMU, KVM, Proxmox", "vmdk" => "vmdk: VMware", "vdi" => "vdi: VirtualBox",
        "e01" => "E01: evidence file (EnCase, FTK, Autopsy)", "ex01" => "Ex01: EnCase 7 (experimental)", "hdd" => "Parallels .hdd", "dmg" => "dmg: Apple disk image (experimental support)", "qed" => "QED: old QEMU (experimental support)",
        "qcow" => "qcow v1: old QEMU (experimental support)", "bochs" => "bochs: Bochs emulator (experimental support)", "mrimgx" => "Macrium Reflect X image (experimental support)", "mrbakx" => "Macrium File and Folder backup",
        "cloop" => "cloop: compressed Linux image (experimental support)", "clonezilla" => "Clonezilla image folder (experimental support)", "gz" => "gzip: compressed raw image (.img.gz)", "xz" => "xz: compressed raw image (.img.xz)",
        "zst" => "zstd: compressed raw image (.img.zst)", _ => "",
    };

    /// <summary>Why this program cannot make or read that format; nothing when it can.</summary>
    public static string Missing(string format)
    {
        if (Own.Contains(format)) return "";
        var (program, kind) = format switch
        {
            "e01" or "ex01" => ("ewfacquire.exe", "E01 files"), "zst" => ("zstd.exe", ".zst files"), "clonezilla" => ("zstd.exe", "Clonezilla images"), "xz" => ("xz.exe", ".xz files"), "gz" => ("gzip.exe", ".gz files"), "mrimgx" or "mrbakx" => ("img_to_vhdx.exe", "Macrium images"),
            _ => ("qemu-img.exe", "this kind of image"),
        };
        return Program(program) ? $"{program} is in the tools folder, but this Effigi does not use it yet, so {kind} cannot be used." : $"{program} is missing from the tools folder, so {kind} cannot be used.";
    }

    private static bool Program(string name)
    {
        var tools = Path.Combine(AppContext.BaseDirectory, "tools");
        return File.Exists(Path.Combine(tools, Path.GetFileNameWithoutExtension(name), name)) || File.Exists(Path.Combine(tools, name));
    }

    private static readonly Dictionary<string, (string What, string Program)> closed = new()
    {
        ["gho"] = ("a Symantec / Norton Ghost image", "Ghost"), ["ghs"] = ("a Symantec / Norton Ghost image (a later part of a split image)", "Ghost"), ["v2i"] = ("a Symantec / Norton Ghost image (.v2i)", "Ghost"),
        ["sv2i"] = ("a Symantec / Norton Ghost image (.sv2i, a later part)", "Ghost"), ["tib"] = ("an Acronis True Image backup", "Acronis"), ["tibx"] = ("an Acronis True Image backup (the newer .tibx format)", "Acronis"),
        ["mrimg"] = ("a Macrium Reflect image (the older .mrimg format)", "Macrium Reflect"), ["vbk"] = ("a Veeam backup file", "Veeam"), ["vib"] = ("a Veeam incremental backup file", "Veeam"), ["adi"] = ("an AOMEI Backupper image", "AOMEI Backupper"),
        ["pbd"] = ("an EaseUS Todo Backup image", "EaseUS Todo Backup"), ["pfi"] = ("a Paragon backup image", "Paragon"), ["sna"] = ("a Drive Snapshot image", "Drive Snapshot"), ["spf"] = ("a StorageCraft ShadowProtect image", "ShadowProtect"), ["spi"] = ("a StorageCraft ShadowProtect image", "ShadowProtect"),
    };

    // ---- the fixed VHD: the disk's bytes, then one sector that says so

    public static byte[] VhdFooter(long size)
    {
        var f = new byte[512];
        void B32(int at, uint v) => BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(at), v);
        void B64(int at, long v) => BinaryPrimitives.WriteInt64BigEndian(f.AsSpan(at), v);
        "conectix"u8.CopyTo(f);
        B32(8, 2);
        B32(12, 0x00010000);
        B64(16, -1);
        B32(24, (uint)(DateTime.UtcNow - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        "efgi"u8.CopyTo(f.AsSpan(28));
        B32(32, 0x00010000);
        "Wi2k"u8.CopyTo(f.AsSpan(36));
        B64(40, size);
        B64(48, size);
        // The old cylinders, heads and sectors, as the VHD specification works them out.
        var total = Math.Min(size / 512, 65535L * 16 * 255);
        long heads, perTrack, cylinders;
        if (total >= 65535L * 16 * 63) (perTrack, heads, cylinders) = (255, 16, total / 255 / 16);
        else
        {
            perTrack = 17;
            var ch = total / perTrack;
            heads = Math.Max(4, (ch + 1023) / 1024);
            if (ch >= heads * 1024 || heads > 16) { (perTrack, heads) = (31, 16); ch = total / perTrack; }
            if (ch >= heads * 1024) { (perTrack, heads) = (63, 16); ch = total / perTrack; }
            cylinders = ch / heads;
        }
        B32(56, (uint)(cylinders << 16 | heads << 8 | perTrack));
        B32(60, 2);
        Guid.NewGuid().TryWriteBytes(f.AsSpan(68));
        B32(64, Sum(f));
        return f;
    }

    private static uint Sum(byte[] footer) => ~(uint)footer.Sum(x => x);

    private static (long Size, string Why) VhdSize(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (s.Length < 1024) return (0, "The image is empty.");
        var f = new byte[512];
        s.Position = s.Length - 512;
        s.ReadExactly(f);
        if (!f.AsSpan(0, 8).SequenceEqual("conectix"u8)) return (0, "This .vhd file is not finished or not a VHD: its last 512 bytes are not those of one.");
        var (type, size, sum) = (BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(60)), BinaryPrimitives.ReadInt64BigEndian(f.AsSpan(48)), BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(64)));
        f.AsSpan(64, 4).Clear();
        if (sum != Sum(f)) return (0, "This .vhd file is damaged: the checksum at its end is wrong.");
        if (type != 2) return (0, "This is a growing .vhd file, not a fixed one. " + Missing("vhdx"));
        return size == s.Length - 512 ? (size, "") : (0, "This .vhd file is damaged: it is not as big as the disk it says it holds.");
    }

    // ---- an image file as the From disk

    /// <summary>The size of the disk inside. A VHD that is being made has no end yet that could be asked.</summary>
    internal static long DiskSize(string path, string format) => new FileInfo(path).Length - (format == "vhd" ? 512 : 0);

    public static (bool Ok, string Format, long DiskSize, long FileSize, string Message) About(string path)
    {
        var format = FormatOf(path);
        if (Directory.Exists(path)) return (false, "clonezilla", 0, 0, Missing("clonezilla"));
        if (!File.Exists(path)) return (false, format, 0, 0, "The file is not there.");
        var n = new FileInfo(path).Length;
        if (format.Length == 0)
            return (false, "", 0, n, closed.TryGetValue(Ending(path), out var c) ? $"This is {c.What} (.{Ending(path)}). Only {c.Program} itself can open it, so Effigi cannot read it. The way out: on a computer with {c.Program}, restore the image to a disk (or export it as a virtual disk, VHD or VHDX, if {c.Program} offers that). Then copy that disk, or give Effigi the exported file."
                : "Effigi reads .img and fixed .vhd files (and raw images ending in .raw, .dd, .bin or .iso). This is not one of them.");
        try
        {
            if (Inside(path) is { Length: > 0 } real && real != format) return (false, real, 0, n, $"This file ends in .{Ending(path)} but its bytes are those of another kind ({Text(real)}). {Missing(real)}".Trim());
            if (!Own.Contains(format)) return (false, format, 0, n, Missing(format));
            var (size, why) = format == "vhd" ? VhdSize(path) : (n, n < 512 ? "The image is empty." : n % 512 != 0 ? "This image does not end on a whole sector, so Effigi cannot use it: it may be cut short." : "");
            return (why.Length == 0, format, size, n, why);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, format, 0, n, "The file cannot be read: " + e.Message); }
    }

    /// <summary>What a file is by its first bytes, whatever its name says.</summary>
    private static string Inside(string path)
    {
        var b = new byte[16];
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            if (s.ReadAtLeast(b, 16, false) < 16) return "";
        return b switch
        {
            [0x1F, 0x8B, 0x08, ..] => "gz", [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0, ..] => "xz", [0x28, 0xB5, 0x2F, 0xFD, ..] => "zst", [0x45, 0x56, 0x46, 0x09, 0x0D, 0x0A, 0xFF, 0, ..] => "e01", [0x45, 0x56, 0x46, 0x32, 0x0D, 0x0A, 0x81, 0, ..] => "ex01",
            [0x51, 0x46, 0x49, 0xFB, 0, 0, 0, 1, ..] => "qcow", [0x51, 0x46, 0x49, 0xFB, ..] => "qcow2", [0x4B, 0x44, 0x4D, 0x56, ..] => "vmdk", _ when b.AsSpan(0, 8).SequenceEqual("vhdxfile"u8) => "vhdx", _ => "",
        };
    }

    /// <summary>An image file as the From disk, or why it cannot be.</summary>
    public static (EffigiDisk? Disk, string Why) Source(string path)
    {
        var i = About(path);
        if (!i.Ok) return (null, i.Message);
        path = Path.GetFullPath(path);
        var d = new EffigiDisk
        {
            Disk = new() { Number = -2, Name = Path.GetFileNameWithoutExtension(path), Size = i.DiskSize, BusType = "File", UniqueId = "IMAGE-" + path },
            Target = path, IsFile = true, ImageFile = path, ImageFormat = i.Format, WholeOnly = i.Format == "img",
        }.WithTable();
        return (d with { Disk = d.Disk with { Style = d.Style } }, "");
    }

    /// <summary>The image a copy will make: the From disk's size exactly.</summary>
    public static EffigiDisk Stub(EffigiDisk old, string path)
    {
        path = Path.GetFullPath(path);
        return new()
        {
            Disk = new() { Number = -3, Name = Path.GetFileName(path), Size = old.Size, SectorSize = old.Sector, BusType = "File", UniqueId = "IMAGE-" + path },
            Target = path, IsFile = true, ImageFile = path, ImageFormat = FormatOf(path), IsImageTarget = true,
        };
    }

    /// <summary>Makes the file, or takes the one a stopped copy left; or says why not.</summary>
    internal static string Create(EffigiDisk stub)
    {
        var length = stub.Size + (stub.ImageFormat == "vhd" ? 512 : 0);
        if (File.Exists(stub.Target)) return new FileInfo(stub.Target).Length == length ? "" : $"A different file is already there: {stub.Target}. Nothing was written.";
        Directory.CreateDirectory(Path.GetDirectoryName(stub.Target)!);
        using (new FileStream(stub.Target, FileMode.CreateNew)) { }
        // Windows opens no VHD that is sparse.
        if (stub.ImageFormat == "img") EffigiMedium.MakeSparse(stub.Target);
        using var s = new FileStream(stub.Target, FileMode.Open, FileAccess.ReadWrite);
        s.SetLength(length);
        return "";
    }

    /// <summary>The last step of a VHD.</summary>
    internal static void Finish(EffigiDisk image)
    {
        if (image.ImageFormat != "vhd") return;
        using var s = new FileStream(image.Target, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        s.Position = image.Size;
        s.Write(VhdFooter(image.Size));
        s.Flush(true);
    }

    // ---- the volumes an image can go on

    private sealed record FakeVolume(string Letter, string? Label, string? FileSystem, long Size, long Free, List<int>? DiskNumbers, bool IsStick, string? Root, bool IsReadOnly);

    /// <summary>Test volumes: folders beside a list of them.</summary>
    public static IReadOnlyList<EffigiVolume> FakeVolumes(string file) =>
        (JsonSerializer.Deserialize<List<FakeVolume>>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? []).Select(v =>
        {
            var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, v.Root ?? v.Letter));
            Directory.CreateDirectory(root);
            return new EffigiVolume(v.Letter, root, v.Label ?? "", v.FileSystem ?? "", v.Size, v.Free, v.DiskNumbers ?? [], v.IsStick, v.IsReadOnly);
        }).ToList();

    public static IReadOnlyList<EffigiVolume> Volumes(IReadOnlyList<Disk> disks, Stick stick)
    {
        var all = new List<EffigiVolume>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && !d.Name.StartsWith('X')).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            try
            {
                if (!d.IsReady) continue;
                var l = d.Name[..1];
                var on = disks.Where(x => x.Letters.Contains(l)).ToList();
                all.Add(new(l, d.Name, d.VolumeLabel, d.DriveFormat, d.TotalSize, d.TotalFreeSpace, on.Select(x => x.Number).ToList(), on.Any(x => stick.Where(x) == "stick"), on.Any(x => x.IsReadOnly)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }

    public static EffigiVolume? VolumeOf(string path, IEnumerable<EffigiVolume> volumes)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return volumes.Where(v => full.StartsWith(v.Root.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)).MaxBy(v => v.Root.TrimEnd('\\').Length);
    }

    /// <summary>The proposed file: "Effigi images\2026-12-10 Model SERIAL.img" on that volume.</summary>
    public static string PathOn(EffigiVolume v, EffigiDisk old, string format, DateTime? when = null)
    {
        var model = Regex.Replace(Regex.Replace(old.Model, "[^A-Za-z0-9 ._-]", ""), @"\s+", " ").Trim();
        var s = Regex.Replace(old.Serial, "[^A-Za-z0-9]", "").ToUpperInvariant();
        var name = $"{when ?? DateTime.Now:yyyy-MM-dd} {(model.Length > 0 ? model : "Disk")}" + (s.Length >= 6 && Words.SerialOk(old.Serial) ? " " + s[^6..] : "");
        if (old.ImageFile.Length > 0) name = Path.GetFileNameWithoutExtension(old.ImageFile);
        var ext = format switch { "e01" => "E01", "ex01" => "Ex01", "zst" => "img.zst", _ => format };
        var p = Path.Combine(v.Root, Dir, $"{name}.{ext}");
        for (var i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(v.Root, Dir, $"{name} ({i}).{ext}");
        return p;
    }

    /// <summary>The room an image takes. With the plan it is exact; before it, Windows' own count of what is used.</summary>
    public static (long Bytes, bool Exact) Need(EffigiDisk old, EffigiPlan? plan, string format, string fileSystem, bool everyByte)
    {
        if (format == "vhd") return (old.Size + 512, true);
        if (format != "img" || fileSystem != "NTFS") return (old.Size, true);
        IReadOnlyList<EffigiRun> runs;
        if (plan is not null) runs = plan.Domain;
        else if (everyByte || old.Parts.Count == 0) runs = [new(0, old.Size)];
        else
            runs = EffigiRun.Merge(old.Parts.Select(p =>
            {
                var w = old.WholeOnly ? null : old.Disk.Partitions.FirstOrDefault(x => x.Offset == p.Offset);
                return new EffigiRun(p.Offset, p.Offset + (p.IsNtfs && w?.FreeSpace is { } free && free < p.Size ? p.Size - free : p.Size));
            }).Append(new(0, old.Parts[0].Offset)));
        const long Unit = 65536;
        long total = 0, last = -1;
        foreach (var r in runs)
        {
            var (a, b) = (Math.Max(r.Start / Unit, last + 1), (r.End - 1) / Unit);
            if (b < a) continue;
            total += (b - a + 1) * Unit;
            last = b;
        }
        return (Math.Min(total + (1 << 20), old.Size + (8 << 20)), plan is not null || everyByte);
    }

    /// <summary>Why the image cannot be made there; none when it can.</summary>
    public static IReadOnlyList<string> TargetWhy(EffigiDisk old, string path, IReadOnlyList<EffigiVolume> volumes, long need = 0, bool goingOn = false)
    {
        if (path.Trim().Length == 0) return ["Type where the image file goes."];
        var why = new List<string>();
        var convert = old.ImageFile.Length > 0;
        var format = ForImage.Contains(Ending(path)) ? Ending(path) : "";
        if (convert && format.Length == 0) why.Add("The file name must end in .vhdx, .vhd, .img, .qcow2, .vmdk, .vdi, .hdd, .E01, .Ex01, .zst or .clonezilla.");
        else if (!convert && !ForDisk.Contains(format)) why.Add("The file name must end in .vhdx, .vhd, .img, .E01, .Ex01, .zst or .clonezilla.");
        else if (Missing(format) is { Length: > 0 } m) why.Add(m);
        if (format == "vhd" && old.Sector != 512) why.Add($"A .vhd file holds 512-byte sectors only; the From disk has {old.Sector}-byte sectors.");
        if (format == "vhd" && old.Size > 2040L << 30) why.Add("A .vhd file can be at most 2040 GB.");
        if (VolumeOf(path, volumes) is not { } v) { why.Add("This folder is not on a volume Effigi can see. Pick one of the volumes."); return why; }
        if (!convert && v.Disks.Contains(old.Number)) why.Add("This volume is on the From disk.");
        if (convert && Path.GetFullPath(path).Equals(old.ImageFile, StringComparison.OrdinalIgnoreCase)) why.Add("This is the From image file itself.");
        if (v.FileSystem is "FAT" or "FAT32") why.Add("FAT32: a file there can be at most 4 GB.");
        if (v.IsReadOnly) why.Add(v.Name + " is write-protected: unlock it first.");
        if (!goingOn && (File.Exists(path) || Directory.Exists(path))) why.Add("A file with this name is already there. Change the name.");
        if (need > 0 && !goingOn && v.Free < need) why.Add($"Too little room on {v.Name}: the image needs about {Words.Size(need)}, {Words.Size(v.Free)} is free.");
        if (format == "img" && v.FileSystem != "NTFS" && need <= 0 && v.Free < old.Size) why.Add($"Too little room on {v.Name}: a .img file on {v.FileSystem} takes the whole disk, {Words.Size(old.Size)}; {Words.Size(v.Free)} is free.");
        return why;
    }

    /// <summary>The images in "Effigi images" on every volume, newest name first.</summary>
    public static IReadOnlyList<EffigiImage> Find(IEnumerable<EffigiVolume> volumes)
    {
        var all = new List<EffigiImage>();
        foreach (var v in volumes)
        {
            try
            {
                var dir = Path.Combine(v.Root, Dir);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir).Where(f => FormatOf(f).Length > 0).OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase))
                    all.Add(About(f) is var i ? new(f, v, i.Format, i.DiskSize, i.FileSize, i.Ok ? "" : i.Message) : null!);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }
}
