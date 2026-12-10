using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>What a partition really holds: the job blkid does on Linux.</summary>
public sealed record FsId(string Name, string Family, string Role = "fs", string Label = "", string Uuid = "", string Pool = "", string Text = "", bool FromType = false, string Note = "")
{
    public string FamilyText => Text.Length > 0 ? Text : Family switch { "Linux" => "Linux", "BSD" => "FreeBSD", "Apple" => "Apple", "Windows" => "Windows", "VMware" => "VMware ESXi", "Disc" => "disc image", _ => "" };

    public string Display => Family != "Windows" && Name != "Linux swap" ? $"{Name} ({FamilyText})" : Name;

    /// <summary>For the partition bar: "home (ext4)".</summary>
    public string Short => Label.Length > 0 ? $"{Label} ({Name})" : Name;

    private static string A(string word) => word.StartsWith("ntfs", StringComparison.OrdinalIgnoreCase) || (word.Length > 0 && "aeiouAEIOU".Contains(word[0])) ? "an" : "a";

    public string What
    {
        get
        {
            var lab = Label.Length > 0 && Role != "member" ? $", \"{Label}\"" : "";
            return Role switch
            {
                "member" => Name switch
                {
                    "ZFS" => Pool.Length > 0 ? $"a member of ZFS pool \"{Pool}\"" : "a member of a ZFS pool",
                    "Linux RAID" => Pool.Length > 0 ? $"a member of Linux RAID array \"{Pool}\"" : "a member of a Linux RAID array",
                    "LVM2" => "a member of a Linux LVM volume group",
                    "Storage Spaces" => "a member of a Windows Storage Spaces pool",
                    _ when Name.StartsWith("Windows dynamic", StringComparison.Ordinal) => "part of a Windows dynamic disk",
                    "bcache" => "a Linux bcache device (a cache in front of another disk)",
                    "ext journal" => "the journal of a Linux ext file system on another partition",
                    _ => $"a member of a {Name} set",
                },
                "crypt" => Family == "Windows" ? "a BitLocker-locked volume" : $"an encrypted {FamilyText} volume ({Name}{lab})",
                "swap" => Note == "hibernated" ? "the swap of a hibernated Linux" : "Linux swap",
                _ => Family == "Windows" ? $"{A(Name)} {Name} file system that Windows did not open{lab}"
                    : Family == "Disc" ? $"a disc image ({Name}{lab})"
                    : FromType ? $"{A(FamilyText)} {FamilyText} partition ({Name})"
                    : $"{A(FamilyText)} {FamilyText} file system ({Name}{lab})",
            };
        }
    }

    public string ReadHint => Name == "Storage Spaces" ? "To read it: attach all the pool's disks to the Windows that made the pool."
        : Family == "Windows" ? Role switch
        {
            "crypt" => "To read it: unlock it with its BitLocker recovery key (manage-bde -unlock).",
            "member" => "To read it: start the Windows that made it, with all its disks attached.",
            _ => "It may be damaged: copy what matters with TestDisk or PhotoRec before changing it.",
        }
        : Family switch
        {
            "Disc" => "Windows does not open it as a drive.",
            "Linux" => "To read it: start SystemRescue from the stick's boot menu.",
            "BSD" => "To read it: start GhostBSD from the stick's boot menu.",
            "Apple" => "To read it: use a Mac (nothing on the stick reads Apple file systems).",
            "VMware" => "To read it: attach the disk to the VMware ESXi host it came from.",
            _ => "",
        };

    /// <summary>The amber line under the selection.</summary>
    public string InfoLine
    {
        get
        {
            var what = char.ToUpperInvariant(What[0]) + What[1..];
            return (Role switch
            {
                "swap" => what + ": it holds no files, only temporary memory for Linux, but the Linux on this disk expects to find it.",
                "member" => $"{what} - one of the disks it is built from. Changing it can break the whole set, including the other disks. {ReadHint}",
                _ => Family == "Windows" ? $"{what} - it holds data. {ReadHint}" : $"{what} - Windows cannot read it, but it holds data. {ReadHint}",
            }).Trim();
        }
    }

    /// <summary>The amber lines in a question before something is erased.</summary>
    public IReadOnlyList<string> WarnLines()
    {
        var lines = new List<string>
        {
            Role switch
            {
                "swap" => $"WARNING: this is {What}. It holds no files, but the Linux it belongs to expects it.",
                "member" => $"WARNING: this is {What}. Erasing it can break the whole set, including the other disks.",
                _ => Family == "Windows" ? $"WARNING: this holds {What}. It is NOT empty: its files will be erased."
                    : $"WARNING: this holds {What}. Windows cannot read it, but it is NOT empty: its files will be erased.",
            },
        };
        if (ReadHint.StartsWith("To read it: ", StringComparison.Ordinal)) lines.Add("To look first: " + ReadHint[12..]);
        else if (ReadHint.Length > 0) lines.Add(ReadHint);
        return lines;
    }
}

/// <summary>A disk or an image file, opened for reading only and read in whole 64 KiB blocks, never past its end.</summary>
public sealed class ByteSource : IDisposable
{
    private const int Block = 65536;
    private readonly SafeFileHandle handle;
    private readonly Dictionary<long, byte[]> cache = [];

    private ByteSource(SafeFileHandle handle, long size) => (this.handle, Size) = (handle, size);

    public long Size { get; }

    /// <summary>Null when it cannot be opened: not administrator, or gone.</summary>
    public static ByteSource? Open(string path, long size = 0)
    {
        try
        {
            var h = RawDisk.OpenRead(path);
            return new(h, size > 0 ? size : RandomAccess.GetLength(h));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    private byte[] BlockAt(long index)
    {
        if (cache.TryGetValue(index, out var b)) return b;
        var start = index * Block;
        var n = (int)Math.Max(0, Math.Min(Block, Size - start));
        n -= n % 512;
        b = new byte[n];
        try
        {
            var got = 0;
            while (got < n && RandomAccess.Read(handle, b.AsSpan(got), start + got) is > 0 and var r) got += r;
            if (got < n) b = b[..got];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { b = []; }
        if (cache.Count > 64) cache.Clear();
        return cache[index] = b;
    }

    /// <summary>Null when any of the bytes cannot be read.</summary>
    public byte[]? Read(long at, int length)
    {
        if (at < 0 || length <= 0) return null;
        var all = new byte[length];
        for (var done = 0; done < length;)
        {
            var b = BlockAt((at + done) / Block);
            var inside = (int)((at + done) % Block);
            var take = Math.Min(length - done, b.Length - inside);
            if (take <= 0) return null;
            Array.Copy(b, inside, all, done, take);
            done += take;
        }
        return all;
    }

    public void Dispose() => handle.Dispose();
}

/// <summary>Finds what is on a partition from its own signature; the partition type speaks when the signature says nothing.</summary>
public static class Probe
{
    private sealed record Part(ByteSource Source, long Base, long Size)
    {
        public byte[]? At(long rel, int len) => rel < 0 || rel + len > Size ? null : Source.Read(Base + rel, len);
    }

    private static bool Sig(byte[]? b, int o, string ascii) => b is not null && o >= 0 && o + ascii.Length <= b.Length && Encoding.ASCII.GetBytes(ascii).AsSpan().SequenceEqual(b.AsSpan(o, ascii.Length));
    private static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    private static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    private static ulong U64(byte[] b, int o) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o));
    private static uint B32(byte[] b, int o) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o));

    private static string Str(byte[]? b, int o, int n, Encoding? e = null)
    {
        if (b is null || o + n > b.Length) return "";
        var s = (e ?? Encoding.UTF8).GetString(b, o, n);
        return (s.IndexOf('\0') is >= 0 and var i ? s[..i] : s).Trim();
    }

    private static string Uuid(byte[] b, int o)
    {
        var h = Convert.ToHexStringLower(b, o, 16);
        return h.All(c => c == '0') ? "" : $"{h[..8]}-{h[8..12]}-{h[12..16]}-{h[16..20]}-{h[20..]}";
    }

    private static string Serial32(uint v) => v.ToString("X8") is var s ? s[..4] + "-" + s[4..] : "";

    /// <summary>RAID, volume manager and encryption signatures first, then the file systems, as blkid does.</summary>
    private static readonly Func<Part, FsId?>[] tests = [Md, Lvm, Luks, Bcache, Zfs, Geli, WindowsFs, Ext, Xfs, Btrfs, F2fs, Jfs, Reiser, Squash, Swap, Ufs, Apple, Vmfs, Disc];

    private static FsId? Md(Part p)
    {
        foreach (var o in new[] { 0, 4096, (p.Size / 512 - 16 & ~7L) * 512, (p.Size & ~65535L) - 65536 })
        {
            if (p.At(o, 64) is not { } b || U32(b, 0) != 0xA92B4EFC) continue;
            if (U32(b, 4) == 1) return new("Linux RAID", "Linux", "member", Str(b, 32, 32), Uuid(b, 16), Str(b, 32, 32));
            if (U32(b, 4) == 0) return new("Linux RAID", "Linux", "member", Uuid: $"{U32(b, 20):x8}:{U32(b, 52):x8}:{U32(b, 56):x8}:{U32(b, 60):x8}", Note: "md 0.90");
        }
        return null;
    }

    private static FsId? Lvm(Part p)
    {
        for (var s = 0; s < 4; s++)
        {
            var b = p.At(s * 512, 512);
            if (!Sig(b, 0, "LABELONE") || !Sig(b, 24, "LVM2 001")) continue;
            var u = "";
            if (U32(b!, 20) is > 0 and <= 480 and var off && Encoding.ASCII.GetString(b!, (int)off, 32) is var r && r.All(char.IsAsciiLetterOrDigit))
                u = string.Join('-', r[..6], r[6..10], r[10..14], r[14..18], r[18..22], r[22..26], r[26..]);
            return new("LVM2", "Linux", "member", Uuid: u);
        }
        return null;
    }

    private static FsId? Luks(Part p)
    {
        var b = p.At(0, 512);
        if (b is null || !b.AsSpan(0, 6).SequenceEqual((ReadOnlySpan<byte>)[0x4C, 0x55, 0x4B, 0x53, 0xBA, 0xBE])) return null;
        var ver = b[6] * 256 + b[7];
        return new("LUKS" + ver, "Linux", "crypt", ver == 2 ? Str(b, 24, 48) : "", Str(b, 168, 40));
    }

    private static FsId? Bcache(Part p)
    {
        var b = p.At(4096, 104);
        return b is not null && b.AsSpan(24, 16).SequenceEqual((ReadOnlySpan<byte>)[0xC6, 0x85, 0x73, 0xF6, 0x4E, 0x1A, 0x45, 0xCA, 0x82, 0x65, 0xF5, 0x7F, 0x48, 0xBA, 0x6D, 0x81])
            ? new("bcache", "Linux", "member", Str(b, 72, 32), Uuid(b, 40)) : null;
    }

    private static FsId? Zfs(Part p)
    {
        var end = p.Size - p.Size % 262144;
        foreach (var lo in new[] { 0, 262144, end - 524288, end - 262144 })
        {
            if (lo < 0 || p.At(lo + 131072, 131072) is not { } ub) continue;
            var found = false;
            for (var s = 0; s < 131072 && !found; s += 1024) found = U64(ub, s) == 0x00BAB10C || BinaryPrimitives.ReadUInt64BigEndian(ub.AsSpan(s)) == 0x00BAB10C;
            if (!found) continue;
            var (pool, guid) = ZfsName(p.At(lo + 16384, 114688));
            return new("ZFS", "BSD", "member", pool, guid, pool, "FreeBSD/TrueNAS");
        }
        return null;
    }

    private static (string Pool, string Guid) ZfsName(byte[]? b)
    {
        var (pool, guid) = ("", "");
        if (b is null || b[0] != 1) return (pool, guid);
        var o = 12;
        for (var n = 0; n < 200 && o + 12 <= b.Length; n++)
        {
            var enc = (int)B32(b, o);
            if (enc <= 0) break;
            var at = o + 8;
            var nl = (int)B32(b, at);
            at += 4;
            if (nl is <= 0 or > 256 || at + nl + 12 > b.Length) break;
            var name = Encoding.ASCII.GetString(b, at, nl);
            at += nl + 3 & ~3;
            var type = B32(b, at);
            at += 8;
            if (type == 9 && name == "name" && at + 4 <= b.Length && (int)B32(b, at) is >= 0 and var sl && at + 4 + (long)sl <= b.Length) pool = Encoding.UTF8.GetString(b, at + 4, sl);
            else if (type == 8 && name == "pool_guid" && at + 8 <= b.Length) guid = BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(at)).ToString();
            o += enc;
        }
        return (pool, guid);
    }

    private static FsId? Geli(Part p) => Sig(p.At(p.Size - 512, 512), 0, "GEOM::ELI") ? new("GELI", "BSD", "crypt") : null;

    private static FsId? WindowsFs(Part p)
    {
        if (p.At(0, 512) is not { } b) return null;
        if (Sig(b, 3, "NTFS    ")) return new("NTFS", "Windows", Uuid: U64(b, 0x48).ToString("X16"));
        if (Sig(b, 3, "-FVE-FS-")) return new("BitLocker", "Windows", "crypt");
        if (Sig(b, 3, "EXFAT   ")) return new("exFAT", "Windows", Uuid: Serial32(U32(b, 100)));
        if (Sig(b, 3, "ReFS\0")) return new("ReFS", "Windows");
        if (b[510] != 0x55 || b[511] != 0xAA) return null;
        var (name, at) = Sig(b, 82, "FAT32   ") ? ("FAT32", 64) : Sig(b, 54, "FAT16   ") ? ("FAT16", 36) : Sig(b, 54, "FAT12   ") ? ("FAT12", 36) : ("", 0);
        if (at == 0) return null;
        var label = Str(b, at + 7, 11);
        return new(name, "Windows", Label: label == "NO NAME" ? "" : label, Uuid: Serial32(U32(b, at + 3)));
    }

    private static FsId? Ext(Part p)
    {
        if (p.At(1024, 264) is not { } b || U16(b, 56) != 0xEF53) return null;
        var (compat, incompat, ro) = (U32(b, 92), U32(b, 96), U32(b, 100));
        var (label, u) = (Str(b, 120, 16), Uuid(b, 104));
        if ((incompat & 8) != 0) return new("ext journal", "Linux", "member", label, u);
        return new((incompat & 0x82C0) != 0 || (ro & 0x478) != 0 ? "ext4" : (compat & 4) != 0 ? "ext3" : "ext2", "Linux", Label: label, Uuid: u);
    }

    private static FsId? Xfs(Part p) => p.At(0, 512) is { } b && Sig(b, 0, "XFSB") ? new("XFS", "Linux", Label: Str(b, 108, 12), Uuid: Uuid(b, 32)) : null;

    private static FsId? Btrfs(Part p) => p.At(65536, 4096) is { } b && Sig(b, 64, "_BHRfS_M") ? new("Btrfs", "Linux", Label: Str(b, 299, 256), Uuid: Uuid(b, 32)) : null;

    private static FsId? F2fs(Part p) => p.At(1024, 1024) is { } b && U32(b, 0) == 0xF2F52010 ? new("F2FS", "Linux", Label: Str(b, 124, 128, Encoding.Unicode), Uuid: Uuid(b, 108)) : null;

    private static FsId? Jfs(Part p) => Sig(p.At(32768, 512), 0, "JFS1") ? new("JFS", "Linux") : null;

    private static FsId? Reiser(Part p)
    {
        foreach (var o in new[] { 65536, 8192 })
        {
            if (p.At(o, 512) is not { } b) continue;
            if (Sig(b, 52, "ReIsEr2Fs") || Sig(b, 52, "ReIsEr3Fs")) return new("ReiserFS", "Linux", Label: Str(b, 100, 16), Uuid: Uuid(b, 84));
            if (Sig(b, 52, "ReIsErFs")) return new("ReiserFS", "Linux");
        }
        return Sig(p.At(65536, 16), 0, "ReIsEr4") ? new("Reiser4", "Linux") : null;
    }

    private static FsId? Squash(Part p) => Sig(p.At(0, 16), 0, "hsqs") ? new("squashfs", "Linux") : null;

    private static FsId? Swap(Part p)
    {
        foreach (var page in new[] { 4096, 8192, 16384, 32768, 65536 })
        {
            var b = p.At(page - 10, 10);
            if (Sig(b, 0, "SWAPSPACE2") || Sig(b, 0, "SWAP-SPACE"))
                return p.At(1024, 64) is { } h ? new("Linux swap", "Linux", "swap", Str(h, 28, 16), Uuid(h, 12)) : new("Linux swap", "Linux", "swap");
            if (new[] { "S1SUSPEND", "S2SUSPEND", "ULSUSPEND", "LINHIB0001" }.Any(m => Sig(b, 10 - m.Length, m))) return new("Linux swap", "Linux", "swap", Note: "hibernated");
        }
        return null;
    }

    private static FsId? Ufs(Part p)
    {
        foreach (var o in new[] { 65536, 8192, 0, 262144 })
        {
            if (p.At(o, 1376) is not { } b) continue;
            var (le, be) = (U32(b, 1372), B32(b, 1372));
            var id = U64(b, 144) == 0 ? "" : $"{U32(b, 144):x8}{U32(b, 148):x8}";
            if (le == 0x19540119 || be == 0x19540119) return new("UFS2", "BSD", Label: Str(b, 680, 32), Uuid: id);
            if (le == 0x00011954 || be == 0x00011954) return new("UFS1", "BSD", Uuid: id);
        }
        return null;
    }

    private static FsId? Apple(Part p)
    {
        if (p.At(0, 128) is { } b && Sig(b, 32, "NXSB")) return new("APFS", "Apple", Uuid: Uuid(b, 72));
        if (p.At(1024, 64) is not { } h) return null;
        var ver = h[2] * 256 + h[3];
        if (Sig(h, 0, "H+") && ver == 4) return new("HFS+", "Apple");
        if (Sig(h, 0, "HX") && ver == 5) return new("HFSX", "Apple");
        return Sig(h, 0, "BD") ? new("HFS", "Apple", Label: h[36] is > 0 and <= 27 ? Encoding.ASCII.GetString(h, 37, h[36]) : "") : null;
    }

    private static FsId? Vmfs(Part p) => p.At(2097152, 64) is { } b && U32(b, 0) == 0x2FABF15E ? new("VMFS", "VMware")
        : p.At(1048576, 64) is { } c && U32(c, 0) == 0xC001D00D ? new("VMFS", "VMware", Note: "volume header") : null;

    private static FsId? Disc(Part p)
    {
        if (p.At(32768, 20480) is not { } b) return null;
        for (var k = 0; k < 10; k++) if (Sig(b, k * 2048 + 1, "NSR02") || Sig(b, k * 2048 + 1, "NSR03")) return new("UDF", "Disc");
        return Sig(b, 1, "CD001") ? new("ISO 9660", "Disc", Label: Str(b, 40, 32)) : null;
    }

    public static FsId? Signature(ByteSource? source, long offset, long size)
    {
        if (source is null || size < 4096) return null;
        var p = new Part(source, offset, size);
        return tests.Select(t => t(p)).FirstOrDefault(id => id is not null);
    }

    private static readonly Dictionary<string, (string, string, string)> gpt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C12A7328-F81F-11D2-BA4B-00A0C93EC93B"] = ("EFI system", "Windows", "system"), ["E3C9E316-0B5C-4DB8-817D-F92DF00215AE"] = ("Microsoft reserved", "Windows", "system"),
        ["DE94BBA4-06D1-4D40-A16A-BFD50179D6AC"] = ("Windows recovery", "Windows", "system"), ["21686148-6449-6E6F-744E-656564454649"] = ("BIOS boot", "Linux", "system"),
        ["5808C8AA-7E8F-42E0-85D2-E1E90434CFB3"] = ("Windows dynamic disk (metadata)", "Windows", "member"), ["AF9B60A0-1431-4F62-BC68-3311714A69AD"] = ("Windows dynamic disk", "Windows", "member"),
        ["E75CAF8F-F680-4CEE-AFA3-B001E56EFC2D"] = ("Storage Spaces", "Windows", "member"), ["0FC63DAF-8483-4772-8E79-3D69D8477DE4"] = ("Linux file system", "Linux", "fs"),
        ["4F68BCE3-E8CD-4DB1-96E7-FBCAF984B709"] = ("Linux root", "Linux", "fs"), ["933AC7E1-2EB4-4F13-B844-0E14E2AEF915"] = ("Linux home", "Linux", "fs"),
        ["BC13C2FF-59E6-4262-A352-B275FD6F7172"] = ("Linux /boot", "Linux", "fs"), ["0657FD6D-A4AB-43C4-84E5-0933C84B4F4F"] = ("Linux swap", "Linux", "swap"),
        ["E6D6D379-F507-44C2-A23C-238F2A3DF928"] = ("LVM2", "Linux", "member"), ["A19D880F-05FC-4D3B-A006-743F0F84911E"] = ("Linux RAID", "Linux", "member"),
        ["CA7D7CCB-63ED-4C53-861C-1742536059CC"] = ("LUKS", "Linux", "crypt"), ["516E7CB6-6ECF-11D6-8FF8-00022D09712B"] = ("UFS", "BSD", "fs"),
        ["516E7CB5-6ECF-11D6-8FF8-00022D09712B"] = ("FreeBSD swap", "BSD", "swap"), ["516E7CBA-6ECF-11D6-8FF8-00022D09712B"] = ("ZFS", "BSD", "member"),
        ["83BD6B9D-7F41-11DC-BE0B-001560B84F0F"] = ("FreeBSD boot", "BSD", "system"), ["6A898CC3-1DD2-11B2-99A6-080020736631"] = ("ZFS", "BSD", "member"),
        ["7C3457EF-0000-11AA-AA11-00306543ECAC"] = ("APFS", "Apple", "fs"), ["48465300-0000-11AA-AA11-00306543ECAC"] = ("HFS+", "Apple", "fs"),
        ["AA31E02A-400F-11DB-9590-000C2911D1B8"] = ("VMFS", "VMware", "fs"), ["9198EFFC-31C0-11DB-8F78-000C2911D1B8"] = ("VMware reserved", "VMware", "system"),
    };

    private static readonly Dictionary<int, (string, string, string)> mbr = new()
    {
        [0x83] = ("Linux file system", "Linux", "fs"), [0x82] = ("Linux swap", "Linux", "swap"), [0x8E] = ("LVM2", "Linux", "member"), [0xFD] = ("Linux RAID", "Linux", "member"),
        [0xA5] = ("FreeBSD slice", "BSD", "fs"), [0xA6] = ("OpenBSD slice", "BSD", "fs"), [0xA9] = ("NetBSD slice", "BSD", "fs"), [0xAF] = ("HFS+", "Apple", "fs"),
        [0xFB] = ("VMFS", "VMware", "fs"), [0xEF] = ("EFI system", "Windows", "system"), [0x27] = ("Windows recovery", "Windows", "system"), [0x42] = ("Windows dynamic disk", "Windows", "member"),
    };

    /// <summary>Null for an ordinary Windows data type, or one that is not known.</summary>
    public static FsId? TypeId(string gptType, int? mbrType)
    {
        var g = gptType.Trim('{', '}', ' ');
        (string Name, string Family, string Role) t;
        if (g.Length > 0 && gpt.TryGetValue(g, out t) || mbrType is { } m && mbr.TryGetValue(m, out t))
            return new(t.Name, t.Family, t.Role, Text: t.Name == "ZFS" ? "FreeBSD/TrueNAS" : "", FromType: true);
        return null;
    }

    public static FsId? Resolve(ByteSource? source, long offset, long size, string gptType, int? mbrType)
    {
        var type = TypeId(gptType, mbrType);
        var sig = Signature(source, offset, size);
        if (type?.Role == "system") return sig is null ? type : type with { Uuid = sig.Uuid, Label = sig.Label, Note = sig.Name };
        return sig is null || type?.Name == "Storage Spaces" ? type : sig;
    }
}
