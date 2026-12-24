using System.Buffers.Binary;
using System.Collections.Concurrent;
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
public static partial class EffigiImages
{
    public const string Dir = "Effigi images";

    /// <summary>What a copy reads and writes as it is. Every other kind goes by way of a raw working file.</summary>
    public static readonly IReadOnlyList<string> Own = ["vhd", "img"];

    /// <summary>Formats Effigi can read directly without unpacking into a working file first.</summary>
    internal static bool DirectRead(string format) => Own.Contains(format) || format == "001";

    /// <summary>True when writing a real physical disk directly into a native dynamic VHDX via VirtDisk.dll (no raw working file, supports 4Kn).</summary>
    public static bool DirectVhdx(EffigiDisk old, string format) => format == "vhdx" && EffigiVhdx.CanUseDirect && !old.IsFile;

    /// <summary>The end of the name of the raw working copy that an image of another kind is made from.</summary>
    public const string Working = ".effigi-working.img";

    /// <summary>What an image can be made as, in the window's order.</summary>
    public static readonly IReadOnlyList<string> Made = ["vhdx", "vhd", "img", "qcow2", "vmdk", "vdi", "hdd", "e01", "ex01", "aff4", "zst", "lz4", "clonezilla"];

    private static readonly string[] foreign = ["qcow2", "vmdk", "vdi", "hdd", "dmg", "qed", "qcow", "bochs", "cloop"], raw = ["raw", "dd", "bin", "iso"];

    private static string Ending(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    public static string FormatOf(string path) => Ending(path) switch
    {
        "hds" => "hdd",
        "001" => "001",
        "ova" => "ova",
        "simg" => "simg",
        var e when raw.Contains(e) => "img",
        var e when Made.Contains(e) || foreign.Contains(e) || e is "gz" or "xz" or "bz2" => e,
        _ => "",
    };

    public static string Text(string format) => format switch
    {
        "vhdx" => "VHDX: Windows and Hyper-V", "vpc" => "VHD: a growing one", "vhd" => "VHD: old Hyper-V, Azure", "img" => ".img: raw, for Linux tools", "001" => "split raw (.001, .002, ...)", "ova" => "OVA: VM appliance (.ova, reads the .vmdk inside)", "simg" => "Android sparse image (.simg)", "qcow2" => "qcow2: QEMU, KVM, Proxmox", "vmdk" => "vmdk: VMware", "vdi" => "vdi: VirtualBox",
        "e01" => "E01: evidence file (EnCase, FTK, Autopsy)", "ex01" => "Ex01: EnCase 7 (experimental)", "aff4" => "AFF4: open forensic image (SHA-256 & SHA-512)", "hdd" => "Parallels .hdd", "dmg" => "dmg: Apple disk image (experimental support)", "qed" => "QED: old QEMU (experimental support)",
        "qcow" => "qcow v1: old QEMU (experimental support)", "bochs" => "bochs: Bochs emulator (experimental support)",
        "cloop" => "cloop: compressed Linux image (experimental support)", "clonezilla" => "Clonezilla image folder (experimental support)", "gz" => "gzip: compressed raw image (.img.gz)", "xz" => "xz: compressed raw image (.img.xz)", "bz2" => "bzip2: compressed raw image (.img.bz2)",
        "zst" => "zstd: compressed raw image (.img.zst)", "lz4" => "lz4: fast compressed raw image (.img.lz4)", _ => "",
    };

    /// <summary>The program that format needs and that is not here; nothing when it can be made or read.</summary>
    public static string Needs(string format)
    {
        if (EffigiEwf.Is(format)) return EffigiEwf.Missing;
        var program = format switch { "vhd" or "img" or "001" or "gz" or "lz4" or "bz2" or "simg" or "aff4" => "", "zst" or "clonezilla" => EffigiTools.Zstd, "xz" => EffigiTools.Xz, _ => EffigiTools.QemuImg };
        return program.Length == 0 || File.Exists(program) ? "" : Path.GetFileName(program);
    }

    /// <summary>The same as a sentence.</summary>
    public static string Missing(string format)
    {
        var kind = format switch { "e01" or "ex01" => "E01 files", "zst" or "xz" => $".{format} files", "clonezilla" => "Clonezilla images", _ => "this kind of image" };
        return Needs(format) is { Length: > 0 } program ? $"Effigi cannot use {kind} yet: that needs {program}." : "";
    }

    private static readonly Dictionary<string, (string What, string Program)> closed = new()
    {
        ["gho"] = ("a Symantec / Norton Ghost image", "Ghost"), ["ghs"] = ("a Symantec / Norton Ghost image (a later part of a split image)", "Ghost"), ["v2i"] = ("a Symantec / Norton Ghost image (.v2i)", "Ghost"),
        ["sv2i"] = ("a Symantec / Norton Ghost image (.sv2i, a later part)", "Ghost"), ["tib"] = ("an Acronis True Image backup", "Acronis"), ["tibx"] = ("an Acronis True Image backup (the newer .tibx format)", "Acronis"),
        ["mrimg"] = ("a Macrium Reflect image (the older .mrimg format)", "Macrium Reflect"), ["mrimgx"] = ("a Macrium Reflect X image", "Macrium Reflect"), ["mrbakx"] = ("a Macrium File and Folder backup", "Macrium Reflect"),
        ["vbk"] = ("a Veeam backup file", "Veeam"), ["vib"] = ("a Veeam incremental backup file", "Veeam"), ["adi"] = ("an AOMEI Backupper image", "AOMEI Backupper"),
        ["pbd"] = ("an EaseUS Todo Backup image", "EaseUS Todo Backup"), ["pfi"] = ("a Paragon backup image", "Paragon"), ["sna"] = ("a Drive Snapshot image", "Drive Snapshot"), ["spf"] = ("a StorageCraft ShadowProtect image", "ShadowProtect"), ["spi"] = ("a StorageCraft ShadowProtect image", "ShadowProtect"),
    };

    private static string ClosedMessage(string ext, (string What, string Program) c) =>
        $"This is {c.What} (.{ext}). Only {c.Program} itself can open it, so Effigi cannot read it. What you can do: on a computer with {c.Program}, restore the image to a disk (or export it as a virtual disk, VHD or VHDX, if {c.Program} offers that). Then copy that disk, or give Effigi the exported file.";

    private static int SplitPartNumber(string path) =>
        Ending(path) is { Length: >= 3 } e && e.All(char.IsAsciiDigit) && int.TryParse(e, out var n) && n >= 1 ? n : 0;

    /// <summary>The ordered parts of a split raw image (.001, .002, ...) in the same folder, checking for gaps.</summary>
    internal static (IReadOnlyList<string>? Parts, string Why) SplitParts(string first)
    {
        var full = Path.GetFullPath(first);
        var dir = Path.GetDirectoryName(full)!;
        var stem = Path.GetFileNameWithoutExtension(full);
        var found = new List<(int Number, string Path)>();
        foreach (var f in Directory.GetFiles(dir))
        {
            if (!Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
            var n = SplitPartNumber(f);
            if (n > 0) found.Add((n, f));
        }
        found.Sort((a, b) => a.Number.CompareTo(b.Number));
        if (found.Count == 0 || found[0].Number != 1) return (null, "The first part (.001) of this split raw image is missing.");
        for (var i = 0; i < found.Count; i++)
            if (found[i].Number != i + 1) return (null, $"A part of this split raw image is missing ({stem}.{i + 1:D3}): all its parts must sit in the same folder.");
        return (found.Select(x => x.Path).ToList(), "");
    }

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

    /// <summary>The size of the disk inside a fixed .vhd; -1 for a growing one.</summary>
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
        if (type == 3) return (-1, "");
        if (type != 2) return (0, OnlyChanges);
        return size == s.Length - 512 ? (size, "") : (0, "This .vhd file is damaged: it is not as big as the disk it says it holds.");
    }

    // ---- an image file as the From disk

    private const string OnlyChanges = "This image holds only what differs from another image file, so Effigi cannot use it.", Tar = "This is a compressed archive (tar), not a compressed disk image. Effigi cannot use it.";

    /// <summary>The size of the disk in its file. A VHD that is being made has no end yet that could be asked.</summary>
    internal static long DiskSize(EffigiDisk d) =>
        d.DirectTarget ? EffigiVhdx.DiskSize(d.Target) : d.IsImageTarget || d.ImageFormat is "" or "img" or "vhd" ? new FileInfo(d.Target).Length - (d.ImageFormat == "vhd" ? 512 : 0) : About(d.Target).DiskSize;

    private static readonly ConcurrentDictionary<string, (bool Ok, string Format, long DiskSize, long FileSize, string Message)> known = new();

    /// <summary>What an image file holds. "all": a packed one that does not say how big it is, is read through for it; else its size is 0.</summary>
    public static (bool Ok, string Format, long DiskSize, long FileSize, string Message) About(string path, bool all = true)
    {
        var format = FormatOf(path);
        try { EffigiTools.Plain(path); } catch (Exception e) when (e is EffigiException or ArgumentException or NotSupportedException) { return (false, format, 0, 0, e.Message); }
        if (Directory.Exists(path))
        {
            if (Missing("clonezilla") is { Length: > 0 } zstd) return (false, "clonezilla", 0, 0, zstd);
            try
            {
                var (image, not) = EffigiClonezilla.Read(path);
                return (image is not null, "clonezilla", image?.Size ?? 0, image?.Bytes ?? 0, not);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, "clonezilla", 0, 0, $"The folder cannot be read: {e.Message.TrimEnd('.')}."); }
        }
        if (!File.Exists(path)) return (false, format, 0, 0, "The file is not there.");
        var f = new FileInfo(path);
        (bool, string, long, long, string) No(string why) => (false, format, 0, f.Length, why);
        try
        {
            var key = $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}|{EffigiTools.Folder}";
            if (known.TryGetValue(key, out var was)) return was;
            var real = Inside(path);
            if (real == "encrypted") return No("This Apple disk image is encrypted. Effigi cannot read it: open it on a Mac (or decrypt it) first.");
            if (real == "l01") return No("This is a logical evidence file (L01): it holds files, not a disk, so Effigi cannot use it.");
            if (real == "mrimgx") return No(ClosedMessage(Ending(path) is { Length: > 0 } ext ? ext : "mrimgx", closed["mrimgx"]));
            if (real.Length == 0 && format.Length == 0)
            {
                if (SplitPartNumber(path) > 1) return No($"This is a later part of a split raw image (.{Ending(path)}). Pick the first part (.001) instead.");
                return No(closed.TryGetValue(Ending(path), out var c) ? ClosedMessage(Ending(path), c)
                    : "Effigi reads .vhdx, .vhd, .img, .qcow2, .vmdk, .vdi, .hdd, .dmg, .E01 and .Ex01 files, split raw images (.001, .002, ...), compressed raw images (.img.gz, .img.xz, .img.zst), as experimental support .qed, .qcow, bochs and cloop images, and raw images ending in .raw, .dd, .bin or .iso. This is not one of them.");
            }
            if (real.Length > 0 && real != format)
            {
                if (Missing(real) is { Length: > 0 } no) return No($"This file ends in .{Ending(path)} but its bytes are those of another kind ({Text(real)}). {no}");
                format = real;
            }
            else if (real.Length == 0 && EffigiEwf.Is(format) && EffigiEwf.Missing.Length == 0) return No($"This file ends in .{End(format)} but does not start as an E01 (Expert Witness) file. Effigi cannot use it.");
            else if (real.Length == 0 && !DirectRead(format)) return No(Missing(format) is { Length: > 0 } no ? no : $"This file ends in .{Ending(path)} but its bytes are not those of that kind ({Text(format)}). Effigi cannot use it.");
            if (Missing(format) is { Length: > 0 } missing) return No(missing);
            var (size, why) = format == "vhd" ? VhdSize(path) : (f.Length, "");
            if (size < 0) (format, size) = ("vpc", f.Length);
            if (why.Length > 0) return No(why);
            if (Missing(format) is { Length: > 0 } growing) return No("This is a growing .vhd file, not a fixed one. " + growing);
            var length = f.Length;
            if (format == "001")
            {
                var (parts, splitWhy) = SplitParts(path);
                if (parts is null) return No(splitWhy);
                (size, length) = (parts.Sum(p => new FileInfo(p).Length), parts.Sum(p => new FileInfo(p).Length));
                if (size < 512) return No("The image is empty.");
                if (size % 512 != 0) return No("This image does not end on a whole sector, so Effigi cannot use it: it may be cut short.");
            }
            else if (format == "ova")
            {
                var (ova, ovaWhy) = EffigiOva.Inspect(path);
                if (ova is null) return No(ovaWhy);
                size = ova.DiskSize;
            }
            else if (format == "simg")
            {
                var (simg, simgWhy) = EffigiSimg.Inspect(path);
                if (simg is null) return No(simgWhy);
                size = simg.DiskSize;
            }
            else if (format == "aff4")
            {
                var (aff4, aff4Why) = EffigiAff4.Inspect(path);
                if (aff4 is null) return No(aff4Why);
                size = aff4.Size;
            }
            else if (EffigiTools.IsQemu(format))
            {
                (why, var parts) = Others(path, format);
                if (why.Length > 0) return No(why);
                (size, length) = (EffigiTools.DiskSize(path, format), length + parts);
            }
            else if (EffigiEwf.Is(format))
            {
                var (inside, not) = EffigiEwf.Read(path);
                if (inside is null) return No(not);
                (size, length) = (inside.Size, EffigiEwf.Files(path).Sum(p => new FileInfo(p).Length));
            }
            else if (EffigiTools.IsPacked(format))
            {
                if (TarName().IsMatch(path)) return No(Tar);
                var head = EffigiTools.Start(path, format, 512);
                if (head.Length < 512) return No("This compressed file holds less than one sector: it is not a disk image.");
                if (head.AsSpan(257, 5).SequenceEqual("ustar"u8)) return No(Tar);
                size = all ? EffigiTools.PackedSize(path, format) : EffigiTools.SaidSize(path, format);
                if (size == 0) return (true, format, 0, length, "");
                if (size % 512 != 0) return No($"The disk inside is {size} bytes, which is not a whole number of 512-byte sectors. It is not a disk image Effigi can use.");
            }
            else if (size < 512) return No("The image is empty.");
            else if (size % 512 != 0) return No("This image does not end on a whole sector, so Effigi cannot use it: it may be cut short.");
            var found = (true, format, size, length, "");
            return DirectRead(format) ? found : known[key] = found;
        }
        catch (EffigiException e) { return No(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception) { return No($"The file cannot be read: {e.Message.TrimEnd('.')}."); }
    }

    [GeneratedRegex(@"\.(tar|tgz|txz|tzst|tbz2|tbz)(\.(gz|xz|zst|lz4|bz2))?$", RegexOptions.IgnoreCase)]
    private static partial Regex TarName();

    /// <summary>What a file is by its first and last bytes, whatever its name says.</summary>
    private static string Inside(string path)
    {
        var (b, end) = (new byte[512], new byte[512]);
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (s.ReadAtLeast(b, 512, false) < 16) return "";
            if (s.Length >= 1024)
            {
                s.Position = s.Length - 512;
                s.ReadExactly(end);
            }
        }
        bool Is(ReadOnlySpan<byte> x) => b.AsSpan().StartsWith(x);
        // One of Macrium's starts as a zstd file does.
        if (end.AsSpan(500).SequenceEqual("MACRIUM_FILE"u8)) return "mrimgx";
        if (end.AsSpan().StartsWith("koly"u8)) return Is("encrcdsa"u8) ? "encrypted" : "dmg";
        if (Ending(path) == "ova" && b.AsSpan(257, 5).SequenceEqual("ustar"u8)) return "ova";
        return b switch
        {
            [0x1F, 0x8B, 0x08, ..] => "gz", [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0, ..] => "xz", [0x28, 0xB5, 0x2F, 0xFD, ..] => "zst", [0x04, 0x22, 0x4D, 0x18, ..] => "lz4", [0x42, 0x5A, 0x68, >= (byte)'1' and <= (byte)'9', ..] => "bz2",
            [0x3A, 0xFF, 0x26, 0xED, ..] => "simg", [0x50, 0x4B, 0x03, 0x04, ..] when EffigiAff4.LooksLike(path) => "aff4",
            [0x45, 0x56, 0x46, 0x09, 0x0D, 0x0A, 0xFF, 0, ..] => "e01", [0x45, 0x56, 0x46, 0x32, 0x0D, 0x0A, 0x81, 0, ..] => "ex01",
            [0x4C, 0x56, 0x46, 0x09, 0x0D, 0x0A, 0xFF, 0, ..] or [0x4C, 0x45, 0x46, 0x32, 0x0D, 0x0A, 0x81, 0, ..] => "l01", [0x51, 0x46, 0x49, 0xFB, 0, 0, 0, 1, ..] => "qcow", [0x51, 0x46, 0x49, 0xFB, ..] => "qcow2", [0x51, 0x45, 0x44, 0, ..] => "qed",
            _ => Is("vhdxfile"u8) ? "vhdx" : Is("KDMV"u8) || Is("# Disk DescriptorFile"u8) ? "vmdk" : Is("WithoutFreeSpace"u8) || Is("WithouFreSpacExt"u8) ? "hdd" : Is("Bochs Virtual HD Image"u8) ? "bochs"
                : Is("#!/bin/sh\n#V2.0 Format\nmodprobe cloop"u8) ? "cloop" : BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(64)) == 0xBEDA107F ? "vdi" : "",
        };
    }

    [GeneratedRegex(@"^[ \t]*(?:RW|RDONLY|NOACCESS)\s+\d+\s+\w+\s+""([^""\r\n]+)""", RegexOptions.Multiline)]
    private static partial Regex Extent();

    /// <summary>The other files an image needs. Only a split VMDK may have some, beside it: a file is read because it was picked, not because another file names it.</summary>
    private static (string Why, long Bytes) Others(string path, string format)
    {
        var b = new byte[65536];
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) s.ReadAtLeast(b, b.Length, false);
        var other = format switch
        {
            "qcow" or "qcow2" => BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(8)) != 0 || format == "qcow2" && BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(4)) >= 3 && (b[79] & 4) != 0,
            "qed" => (b[16] & 1) != 0, "vdi" => b[76] == 4, _ => false,
        };
        if (other) return (OnlyChanges, 0);
        long bytes = 0;
        if (format != "vmdk") return ("", 0);
        var split = b.AsSpan().StartsWith("# Disk"u8);
        foreach (var name in Extent().Matches(System.Text.Encoding.Latin1.GetString(b)).Select(m => m.Groups[1].Value))
        {
            if (name.AsSpan().IndexOfAny('/', '\\', ':') >= 0) return ("This VMDK names files in another folder, so Effigi does not use it: the descriptor and all its parts must sit in the same folder.", 0);
            var part = new FileInfo(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name));
            if (split && !part.Exists) return ($"A part of this VMDK is missing ({name}): the descriptor and all its parts must sit in the same folder.", 0);
            if (split) bytes += part.Length;
        }
        return ("", bytes);
    }

    /// <summary>An image file as the From disk, or why it cannot be.</summary>
    public static (EffigiDisk? Disk, string Why) Source(string path)
    {
        var i = About(path);
        if (!i.Ok) return (null, i.Message);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var d = new EffigiDisk
        {
            Disk = new() { Number = -2, Name = Bare(path), Size = i.DiskSize, SectorSize = EffigiEwf.Is(i.Format) ? EffigiEwf.Read(path).Inside?.Sector ?? 512 : i.Format == "aff4" ? EffigiAff4.Inspect(path).Info?.Sector ?? 512 : 512, BusType = "File", UniqueId = "IMAGE-" + path },
            Target = path, IsFile = true, ImageFile = path, ImageFormat = i.Format, WholeOnly = i.Format is not ("vhd" or "vpc" or "vhdx" or "img" or "001"),
        };
        d = DirectRead(i.Format) ? d.WithTable() : WithTable(d);
        return (d with { Disk = d.Disk with { Style = d.Style } }, "");
    }

    /// <summary>The partition table of an image that must be unpacked first: its first MiB is, into a file of its own.</summary>
    private static EffigiDisk WithTable(EffigiDisk d)
    {
        if (d.ImageFormat == "ova")
        {
            if (new FileInfo(d.Target).Length > 64 << 20) return d with { TableNote = "Partition table is read when the OVA is unpacked." };
            var tmpVmdk = Path.Combine(Path.GetTempPath(), $"effigi-ova-{Guid.NewGuid():N}.vmdk");
            try
            {
                var (ova, _) = EffigiOva.Inspect(d.Target);
                if (ova is null) return d with { TableNote = "The partition table of this disk could not be read." };
                EffigiOva.ExtractVmdk(d.Target, ova.VmdkName, tmpVmdk, _ => { }, default);
                return WithTable(d with { Target = tmpVmdk, ImageFormat = "vmdk" }) with { Target = d.Target, ImageFormat = "ova" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or EffigiException) { return d with { TableNote = "The partition table of this disk could not be read." }; }
            finally { try { File.Delete(tmpVmdk); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
        var part = Path.Combine(Path.GetTempPath(), $"effigi-{Guid.NewGuid():N}.raw");
        try
        {
            var count = (int)Math.Min(1 << 20, d.Size);
            if (EffigiTools.IsQemu(d.ImageFormat)) EffigiTools.Convert(EffigiTools.Image(d.Target, d.ImageFormat, count), part, "img", _ => { }, default);
            else File.WriteAllBytes(part, d.ImageFormat == "clonezilla" ? EffigiClonezilla.Read(d.Target).Image!.Head : EffigiEwf.Is(d.ImageFormat) ? EffigiEwf.Start(d.Target, count) : d.ImageFormat == "simg" ? EffigiSimg.Start(d.Target, count) : d.ImageFormat == "aff4" ? EffigiAff4.Start(d.Target, count) : EffigiTools.Start(d.Target, d.ImageFormat, count));
            EffigiMedium.MakeSparse(part);
            using (var s = new FileStream(part, FileMode.Open, FileAccess.ReadWrite))
            {
                s.SetLength(d.Size);
                // A disk of 4096-byte sectors has its table in the second of those.
                var b = new byte[8];
                s.Position = 4096;
                if (s.ReadAtLeast(b, 8, false) == 8 && b.AsSpan().SequenceEqual("EFI PART"u8)) d = d with { Disk = d.Disk with { SectorSize = 4096 } };
            }
            return (d with { Target = part, ImageFormat = "img" }).WithTable() with { Target = d.Target, ImageFormat = d.ImageFormat };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EffigiException) { return d with { TableNote = "The partition table of this disk could not be read." }; }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>The name of an image without its ending or endings.</summary>
    private static string Bare(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        foreach (var e in new[] { ".img", ".raw", ".dd", ".bin" })
            if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return name[..^e.Length];
        return name;
    }

    /// <summary>The image a copy will make: the From disk's size exactly. One of another kind is made from a raw working copy beside it.</summary>
    public static EffigiDisk Stub(EffigiDisk old, string path)
    {
        path = Path.GetFullPath(path);
        var format = FormatOf(path);
        var direct = DirectVhdx(old, format);
        return new()
        {
            Disk = new() { Number = -3, Name = Path.GetFileName(path), Size = old.Size, SectorSize = old.Sector, BusType = "File", UniqueId = "IMAGE-" + path },
            Target = Own.Contains(format) || direct ? path : path + Working, IsFile = true, ImageFile = path, ImageFormat = format, IsImageTarget = true, DirectTarget = direct,
        };
    }

    /// <summary>Makes the file, or takes the one a stopped copy left; or says why not.</summary>
    internal static string Create(EffigiDisk stub)
    {
        if (stub.DirectTarget && stub.ImageFormat == "vhdx") return EffigiVhdx.Create(stub.Target, stub.Size, stub.Sector);
        var length = stub.Size + (stub.ImageFormat == "vhd" ? 512 : 0);
        if (File.Exists(stub.Target)) return new FileInfo(stub.Target).Length == length ? "" : $"A different file is already there: {stub.Target}. Nothing was written.";
        Directory.CreateDirectory(Path.GetDirectoryName(stub.Target)!);
        using (new FileStream(stub.Target, FileMode.CreateNew)) { }
        // Windows opens no VHD that is sparse.
        if (stub.ImageFormat != "vhd") EffigiMedium.MakeSparse(stub.Target);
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
        if (old.ImageFile.Length > 0) name = Bare(old.ImageFile);
        var p = Path.Combine(v.Root, Dir, $"{name}.{End(format)}");
        for (var i = 2; There(p, format); i++) p = Path.Combine(v.Root, Dir, $"{name} ({i}).{End(format)}");
        return p;
    }

    private static bool There(string path, string format) => File.Exists(path) || Directory.Exists(path) || EffigiEwf.Is(format) && EffigiEwf.Taken(path);

    private static string End(string format) => format switch { "e01" => "E01", "ex01" => "Ex01", "zst" => "img.zst", "lz4" => "img.lz4", _ => format };

    /// <summary>The same file, as another kind.</summary>
    public static string As(string path, string format) => Path.Combine(Path.GetDirectoryName(path) ?? "", Bare(path) + "." + End(format));

    /// <summary>The room an image takes. With the plan it is exact; before it, Windows' own count of what is used. "loose": an E01 that is not compressed, so that empty space takes room too.</summary>
    public static (long Bytes, bool Exact) Need(EffigiDisk old, EffigiPlan? plan, string format, string fileSystem, bool everyByte, bool loose = false)
    {
        if (format == "vhd") return (old.Size + 512, true);
        if (!Own.Contains(format))
        {
            // The raw working copy, and what is made from it at most. An image file (or direct native VHDX) needs no working copy.
            var raw = old.ImageFile.Length > 0 || DirectVhdx(old, format) ? 0 : Need(old, plan, "img", fileSystem, everyByte).Bytes;
            return (raw + Room(format, old.Size, loose && EffigiEwf.Is(format) ? old.Size : raw > 0 ? raw : Data(old)), false);
        }
        if (fileSystem != "NTFS") return (old.Size, true);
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

    /// <summary>The room the result takes: what goes in, when nothing of it can be packed, and the format's own tables.</summary>
    private static long Room(string format, long size, long data) => format == "hdd" ? size + (2 << 20) : Math.Min(data, size) / 100 * 101 + (format is "zst" or "clonezilla" ? 1 << 20 : 40 << 20);

    private static readonly ConcurrentDictionary<string, long> data = new();

    /// <summary>How much of an image file is data, as far as qemu-img knows it.</summary>
    private static long Data(EffigiDisk image)
    {
        if (!(EffigiTools.IsQemu(image.ImageFormat) || Own.Contains(image.ImageFormat)) || Missing("vhdx").Length > 0) return image.Size;
        var f = new FileInfo(image.Target);
        try { return f.Exists ? data.GetOrAdd($"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}", _ => EffigiTools.Data(f.FullName, image.ImageFormat)) : image.Size; }
        catch (Exception e) when (e is IOException or JsonException or EffigiException or System.ComponentModel.Win32Exception) { return image.Size; }
    }

    /// <summary>Why the image cannot be made there; none when it can. "part": the most that one file of an E01 takes.</summary>
    public static IReadOnlyList<string> TargetWhy(EffigiDisk old, string path, IReadOnlyList<EffigiVolume> volumes, long need = 0, bool goingOn = false, long part = 0)
    {
        if (path.Trim().Length == 0) return ["Type where the image file goes."];
        var why = new List<string>();
        var convert = old.ImageFile.Length > 0;
        var format = Made.Contains(Ending(path)) ? Ending(path) : "";
        if (format.Length == 0) why.Add("The file name must end in .vhdx, .vhd, .img, .qcow2, .vmdk, .vdi, .hdd, .E01, .Ex01, .aff4, .zst, .lz4 or .clonezilla.");
        else if (Missing(format) is { Length: > 0 } m) why.Add(m);
        if ((format == "vhd" || (EffigiTools.IsQemu(format) && !(format == "vhdx" && EffigiVhdx.CanUseDirect))) && old.Sector != 512) why.Add($"A .{format} file holds 512-byte sectors only; the From disk has {old.Sector}-byte sectors.");
        if (format == "vhd" && old.Size > 2040L << 30) why.Add("A .vhd file can be at most 2040 GB.");
        if (format == "clonezilla" && EffigiClonezilla.Why(old) is { Length: > 0 } not) why.Add(not);
        if (VolumeOf(path, volumes) is not { } v) { why.Add("This folder is not on a volume Effigi can see. Pick one of the volumes."); return why; }
        if (!convert && v.Disks.Contains(old.Number)) why.Add("This volume is on the From disk.");
        if (convert && Path.GetFullPath(path).Equals(old.ImageFile, StringComparison.OrdinalIgnoreCase)) why.Add("This is the From image file itself.");
        var ewf = EffigiEwf.Is(format);
        if (ewf && Path.GetFullPath(path)[1] != ':') why.Add("An E01 must go on a drive with a letter (not a network share).");
        // An E01 can be in smaller parts. The raw working copy of a disk cannot.
        const long Most = 4L << 30;
        var inParts = ewf && (convert || old.Size < Most);
        if (v.FileSystem is "FAT" or "FAT32" && !(inParts && part is > 0 and < Most)) why.Add("FAT32: a file there can be at most 4 GB." + (inParts ? " Pick parts of 2 GiB or smaller." : ""));
        if (v.IsReadOnly) why.Add(v.Name + " is write-protected: unlock it first.");
        if ((!goingOn || !(Own.Contains(format) || DirectVhdx(old, format))) && (File.Exists(path) || Directory.Exists(path))) why.Add("A file with this name is already there. Change the name.");
        else if (ewf && EffigiEwf.Taken(path)) why.Add("Parts of an E01 with this name are already there. Change the name.");
        if (need > 0 && !goingOn && v.Free < need) why.Add($"Too little room on {v.Name}: the image needs about {Words.Size(need)}, {Words.Size(v.Free)} is free.");
        if (format == "img" && v.FileSystem != "NTFS" && need <= 0 && v.Free < old.Size) why.Add($"Too little room on {v.Name}: a .img file on {v.FileSystem} takes the whole disk, {Words.Size(old.Size)}; {Words.Size(v.Free)} is free.");
        return why;
    }

    /// <summary>A working file, or a part of a split VMDK.</summary>
    [GeneratedRegex(@"\.effigi-(working\.img|unpacked\.raw)$|-([sf]\d{3}|flat)\.vmdk$", RegexOptions.IgnoreCase)]
    private static partial Regex Part();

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
                foreach (var f in Directory.GetFiles(dir).Where(f => FormatOf(f).Length > 0 && !Part().IsMatch(f)).Concat(Directory.GetDirectories(dir).Where(EffigiClonezilla.IsOne)).OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase))
                    all.Add(About(f, false) is var i ? new(f, v, i.Format, i.DiskSize, i.FileSize, i.Ok ? "" : i.Message) : null!);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }
}
