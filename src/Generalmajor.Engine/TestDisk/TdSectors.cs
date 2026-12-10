using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>What NTFS's two boot sectors look like: "ok", "bad" or "unknown".</summary>
public sealed record TdBootState(string First, string Backup, string Why = "", string BackupWhy = "");

/// <summary>
/// What TestDisk-I itself reads and writes on a disk: a partition's boot sector, the MFT, and the GPT's disk GUID. What is written over is saved to a
/// file first, and what was written is read back.
/// </summary>
public static class TdSectors
{
    internal static byte[] ReadAt(SafeFileHandle h, long at, int count)
    {
        var b = new byte[count];
        var got = 0;
        while (got < count && RandomAccess.Read(h, b.AsSpan(got), at + got) is > 0 and var r) got += r;
        return got == count ? b : throw new IOException($"short read at byte {at}");
    }

    private static byte[] Read(PartBackup.Target t, long at, int count)
    {
        using var h = t.Open(false);
        return ReadAt(h, at, count);
    }

    /// <summary>The one place where this tool itself writes to a disk: whole sectors, read back and compared.</summary>
    private static void Write(PartBackup.Target t, IReadOnlyList<(long At, byte[] Bytes)> what, Action? began = null)
    {
        using (var h = t.Open(true))
        {
            began?.Invoke();
            foreach (var (at, bytes) in what) RandomAccess.Write(h, bytes, at);
            RandomAccess.FlushToDisk(h);
        }
        foreach (var (at, bytes) in what)
            if (!Read(t, at, bytes.Length).AsSpan().SequenceEqual(bytes)) throw new IOException("read back differs at byte " + at);
    }

    private static string Stamp => DateTime.Now.ToString("yyyyMMdd-HHmmss");

    // ---------------------------------------------------------------- the boot sector

    private static long ClusterBytes(int code, int sector) => code >= 0xF4 ? 1L << 256 - code : (long)code * sector;

    /// <summary>Nothing when this is a sound NTFS boot sector for a partition of that many sectors, else why not.</summary>
    internal static string Check(ReadOnlySpan<byte> b, long length, int sector)
    {
        if (b.Length < 512) return "too short";
        if (!b.Slice(3, 8).SequenceEqual("NTFS    "u8)) return "no NTFS mark";
        if (b[510] != 0x55 || b[511] != 0xAA) return "no end mark";
        if (BinaryPrimitives.ReadUInt16LittleEndian(b[0x0B..]) is var bytes && bytes != sector) return $"sector size {bytes}, the disk has {sector}";
        int cluster = b[0x0D];
        if (cluster is not (1 or 2 or 4 or 8 or 16 or 32 or 64 or 128 or >= 0xF4)) return "sectors per cluster " + cluster;
        var total = BinaryPrimitives.ReadInt64LittleEndian(b[0x28..]);
        if (total <= 0 || total > length) return $"size {total} sectors, the partition has {length}";
        var sectors = Math.Max(1, ClusterBytes(cluster, sector) / sector);
        foreach (var field in new[] { 0x30, 0x38 })
            if (BinaryPrimitives.ReadInt64LittleEndian(b[field..]) is var at && (at <= 0 || (Int128)at * sectors >= total)) return "its MFT lies outside the partition";
        return "";
    }

    /// <summary>Reads only.</summary>
    public static TdBootState Boot(PartBackup.Target t, long start, long length)
    {
        try
        {
            using var h = t.Open(false);
            var why = Check(ReadAt(h, start * t.Sector, t.Sector), length, t.Sector);
            var backup = Check(ReadAt(h, (start + length - 1) * t.Sector, t.Sector), length, t.Sector);
            return new(why.Length > 0 ? "bad" : "ok", backup.Length > 0 ? "bad" : "ok", why, backup);
        }
        catch (Exception e) { return new("unknown", "unknown", e.Message); }
    }

    /// <summary>The boot sector, and its backup in the partition's last sector, in files of their own.</summary>
    public static void SaveBoot(PartBackup.Target t, long start, long length, string folder, string before = "before", string backup = "backup")
    {
        Directory.CreateDirectory(folder);
        var stamp = Stamp;
        File.WriteAllBytes(Path.Combine(folder, $"bootsector-{start}-{before}-{stamp}.bin"), Read(t, start * t.Sector, t.Sector));
        File.WriteAllBytes(Path.Combine(folder, $"bootsector-{start}-{backup}-{stamp}.bin"), Read(t, (start + length - 1) * t.Sector, t.Sector));
    }

    /// <summary>Copies NTFS's own backup boot sector over a broken one. Only when the one is bad and the other sound.</summary>
    internal static (bool Ok, string Message) MendBoot(TdDisks door, Disk disk, long start, long length, string folder)
    {
        var t = PartBackup.Target.Of(disk);
        var now = Boot(t, start, length);
        if (now.First == "ok") return (false, "The boot sector is sound; nothing was written.");
        if (now.First != "bad" || now.Backup != "ok") return (false, $"The backup boot sector is not sound either ({(now.BackupWhy.Length > 0 ? now.BackupWhy : now.Why)}). Nothing was written; use the full TestDisk.");
        var (offline, wrote) = (false, false);
        try
        {
            SaveBoot(t, start, length, folder);
            var copy = Read(t, (start + length - 1) * t.Sector, t.Sector);
            if (Check(copy, length, t.Sector) is { Length: > 0 } why) throw new IOException("the backup copy read differently the second time: " + why);
            offline = door.Enter(disk);
            Write(t, [(start * t.Sector, copy)], () => wrote = true);
            return (true, $"Boot sector mended from its backup copy and read back OK. The old one is saved in {folder}.");
        }
        catch (Exception e) { return (false, $"The boot sector could not be mended: {e.Message.TrimEnd('.')}." + (wrote ? $" The sector was written; the old one is saved in {folder}." : " Nothing was written.")); }
        finally { door.Leave(disk, offline); }
    }

    // ---------------------------------------------------------------- the MFT

    /// <summary>Reads only: do the MFT's first records and their mirror differ? Null when that cannot be told.</summary>
    public static bool? MftDiffers(PartBackup.Target t, long start, long length)
    {
        try
        {
            using var h = t.Open(false);
            var b = ReadAt(h, start * t.Sector, t.Sector);
            if (Check(b, length, t.Sector).Length > 0) return null;
            var cluster = ClusterBytes(b[0x0D], t.Sector);
            int code = (sbyte)b[0x40];
            if (code < -16) return null;
            var record = code > 0 ? code * cluster : 1L << -code;
            if (record is < 42 or > 65536) return null;
            var size = (int)Math.Max(cluster, 4 * record);
            byte[] At(int field) => ReadAt(h, start * t.Sector + BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(field)) * cluster, size);
            return !At(0x30).AsSpan().SequenceEqual(At(0x38));
        }
        catch (Exception) { return null; }
    }

    /// <summary>The two areas a repair of the MFT could change.</summary>
    public static void SaveMft(PartBackup.Target t, long start, TdMft plan, string folder)
    {
        if (plan.MftByte < 0 || plan.MirrorByte < 0 || plan.Size <= 0) throw new InvalidDataException("TestDisk did not say where the MFT is");
        Directory.CreateDirectory(folder);
        var stamp = Stamp;
        File.WriteAllBytes(Path.Combine(folder, $"mft-{start}-before-{stamp}.bin"), Read(t, plan.MftByte, plan.Size));
        File.WriteAllBytes(Path.Combine(folder, $"mftmirror-{start}-before-{stamp}.bin"), Read(t, plan.MirrorByte, plan.Size));
    }

    // ---------------------------------------------------------------- the table

    /// <summary>
    /// TestDisk leaves the disk GUID of a wiped GPT at zero, and two such disks look the same to Windows: it gets a fresh one, in both headers. A
    /// header with a GUID of its own is left alone.
    /// </summary>
    internal static (bool Ok, bool Changed, string Message) FreshGuid(TdDisks door, Disk disk, string folder = "")
    {
        var t = PartBackup.Target.Of(disk);
        var offline = false;
        try
        {
            var first = Read(t, t.Sector, t.Sector);
            if (!first.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) return (true, false, "No GPT header; nothing to do.");
            if (first.AsSpan(56, 16).ContainsAnyExcept((byte)0)) return (true, false, "The disk already has its own GUID.");
            var other = BinaryPrimitives.ReadInt64LittleEndian(first.AsSpan(32));
            if (other < 2 || other > t.Size / t.Sector - 1) throw new InvalidDataException("no backup GPT header at sector " + other);
            var last = Read(t, other * t.Sector, t.Sector);
            if (!last.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) throw new InvalidDataException("no backup GPT header at sector " + other);
            if (folder.Length > 0)
            {
                Directory.CreateDirectory(folder);
                var stamp = Stamp;
                File.WriteAllBytes(Path.Combine(folder, $"gpt-header-1-before-guid-{stamp}.bin"), first);
                File.WriteAllBytes(Path.Combine(folder, $"gpt-header-{other}-before-guid-{stamp}.bin"), last);
            }
            var guid = Guid.NewGuid();
            byte[] With(byte[] header)
            {
                var h = header.ToArray();
                guid.ToByteArray().CopyTo(h, 56);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
                if (size < 92 || size > t.Sector) throw new InvalidDataException("odd GPT header size " + size);
                h.AsSpan(16, 4).Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), PartBackup.Crc(h.AsSpan(0, (int)size)));
                return h;
            }
            var (one, two) = (With(first), With(last));
            offline = door.Enter(disk);
            Write(t, [(t.Sector, one), (other * t.Sector, two)]);
            return (true, true, $"The disk got a fresh GUID {guid} (TestDisk had left it at zero).");
        }
        catch (Exception e) { return (false, false, $"The disk GUID could not be set: {e.Message.TrimEnd('.')}."); }
        finally { door.Leave(disk, offline); }
    }

    /// <summary>"gpt", "mbr", or nothing when the disk shows no trace of a table.</summary>
    public static string TableKind(PartBackup.Target t)
    {
        try
        {
            using var h = t.Open(false);
            var head = ReadAt(h, 0, 2 * t.Sector);
            static bool Gpt(ReadOnlySpan<byte> b) => b.StartsWith("EFI PART"u8);
            if (Gpt(head.AsSpan(t.Sector))) return "gpt";
            if (t.Size / t.Sector - 1 is > 1 and var last)
                try { if (Gpt(ReadAt(h, last * t.Sector, t.Sector))) return "gpt"; } catch (IOException) { }
            if (head[510] != 0x55 || head[511] != 0xAA) return "";
            var types = Enumerable.Range(0, 4).Select(i => head[446 + 16 * i + 4]).ToList();
            return types.Contains((byte)0xEE) ? "gpt" : types.Exists(x => x != 0) ? "mbr" : "";
        }
        catch (Exception) { return ""; }
    }
}
