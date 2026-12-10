using System.Buffers.Binary;
using System.Text;

namespace Generalmajor.Engine;

/// <summary>What the copy needs of NTFS: which clusters are in use, and which files lie on some of them. It only reads.</summary>
public static class EffigiNtfs
{
    public sealed record Volume(int Cluster, long Clusters, long MftAt, int RecordSize);

    public sealed record Used(bool Ok, string Message, IReadOnlyList<EffigiRun> Runs, long Bytes);

    private sealed record Attribute(uint Type, bool Resident, string Name, byte[] Value, List<(long Cluster, long Count)> Runs, long Size);

    private const int RootRecord = 5, BitmapRecord = 6;

    /// <summary>The volume that starts there; null when there is no NTFS.</summary>
    public static Volume? Look(IEffigiMedium m, long at, int sector)
    {
        if (at < 0 || at + 512 > m.Size) return null;
        var b = m.Bytes(at, 512, sector);
        if (!b.AsSpan(3, 8).SequenceEqual("NTFS    "u8)) return null;
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(11)), raw = b[13];
        if (raw > 128 && 256 - raw > 12) return null;
        var spc = raw > 128 ? 1 << 256 - raw : raw;
        if (bps is < 256 or > 4096 || spc < 1) return null;
        var (total, mft) = (BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x28)), BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x30)));
        var r = (sbyte)b[0x40];
        long record = r > 0 ? (long)r * bps * spc : r >= -16 ? 1L << -r : 0;
        if (record is < 512 or > 65536 || total <= 0 || mft <= 0 || mft >= total / spc) return null;
        return new(bps * spc, total / spc, mft, (int)record);
    }

    private static byte[]? Fixed(byte[] b)
    {
        if (!b.AsSpan(0, 4).SequenceEqual("FILE"u8)) return null;
        int at = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(4)), n = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(6));
        if (n < 2 || at + 2 * n > b.Length || (n - 1) * 512 != b.Length) return null;
        for (var i = 1; i < n; i++)
        {
            if (b[i * 512 - 2] != b[at] || b[i * 512 - 1] != b[at + 1]) return null;
            (b[i * 512 - 2], b[i * 512 - 1]) = (b[at + 2 * i], b[at + 2 * i + 1]);
        }
        return b;
    }

    private static List<(long, long)>? Decode(ReadOnlySpan<byte> b)
    {
        var all = new List<(long, long)>();
        long lcn = 0;
        while (b.Length > 0 && b[0] != 0)
        {
            int n = b[0] & 15, o = b[0] >> 4;
            if (n is 0 or > 8 || o > 8 || 1 + n + o > b.Length) return null;
            long count = 0, offset = 0;
            for (var i = n; i > 0; i--) count = count << 8 | b[i];
            if (o > 0) offset = (sbyte)b[n + o];
            for (var i = n + o - 1; i > n; i--) offset = offset << 8 | b[i];
            if (count <= 0) return null;
            lcn += offset;
            all.Add((o == 0 ? -1 : lcn, count));
            b = b[(1 + n + o)..];
        }
        return all;
    }

    private static List<Attribute>? Attributes(byte[] r)
    {
        var all = new List<Attribute>();
        int at = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x14));
        while (at + 8 <= r.Length && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(at)) is var type && type != uint.MaxValue)
        {
            var len = BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(at + 4));
            if (len < 24 || len > r.Length - at) return null;
            var a = r.AsSpan(at, len);
            int nameLength = a[9], nameAt = BinaryPrimitives.ReadUInt16LittleEndian(a[10..]);
            if (nameAt + 2 * nameLength > len) return null;
            var name = Encoding.Unicode.GetString(a.Slice(nameAt, 2 * nameLength));
            if (a[8] == 0)
            {
                int n = BinaryPrimitives.ReadInt32LittleEndian(a[16..]), o = BinaryPrimitives.ReadUInt16LittleEndian(a[20..]);
                if (n < 0 || o + n > len) return null;
                all.Add(new(type, true, name, a.Slice(o, n).ToArray(), [], n));
            }
            else
            {
                if (len < 64) return null;
                int o = BinaryPrimitives.ReadUInt16LittleEndian(a[32..]);
                if (o > len || Decode(a[o..]) is not { } runs) return null;
                all.Add(new(type, false, name, [], runs, BinaryPrimitives.ReadInt64LittleEndian(a[48..])));
            }
            at += len;
        }
        return all;
    }

    private static byte[]? Content(IEffigiMedium m, long part, Volume v, int sector, List<(long Cluster, long Count)> runs, long size)
    {
        if (size is < 0 or > int.MaxValue) return null;
        using var all = new MemoryStream();
        foreach (var (cluster, count) in runs)
        {
            if (all.Length >= size) break;
            if (cluster < 0 || cluster + count > v.Clusters) return null;
            all.Write(m.Bytes(part + cluster * v.Cluster, (int)Math.Min(count * v.Cluster, size - all.Length), sector));
        }
        return all.Length >= size ? all.ToArray() : null;
    }

    /// <summary>The used clusters, as bytes of the disk. The bitmap is read once and kept in a file: a failing disk is never read twice.</summary>
    public static Used UsedSpace(IEffigiMedium m, long at, long size, int sector, string keep)
    {
        static Used Whole(string why) => new(false, why + ": copied whole", [], 0);
        Volume? v;
        try { v = Look(m, at, sector); } catch (IOException) { return Whole("boot sector not readable"); }
        if (v is null) return Whole("no NTFS boot sector");
        if (v.Clusters > size / v.Cluster) return Whole("the NTFS volume claims more than its partition");
        var need = (v.Clusters + 7) / 8;
        byte[]? bits = null;
        if (File.Exists(keep) && new FileInfo(keep).Length >= need) bits = File.ReadAllBytes(keep);
        else
        {
            try
            {
                var r = Fixed(m.Bytes(at + v.MftAt * v.Cluster + (long)BitmapRecord * v.RecordSize, v.RecordSize, sector));
                if (r is not null && Attributes(r) is { } list && list.Where(x => x is { Type: 0x80, Name: "" }).ToList() is [var data] && list.All(x => x.Type != 0x20))
                    bits = data.Resident ? data.Value : Content(m, at, v, sector, data.Runs, data.Size);
            }
            catch (IOException) { }
            if (bits is null || bits.Length < need) return Whole("$Bitmap not readable");
            File.WriteAllBytes(keep + ".part", bits);
            File.Move(keep + ".part", keep, true);
        }
        var (runs, used) = (new List<EffigiRun>(), 0L);
        for (long c = 0; c < v.Clusters;)
        {
            var on = (bits[c / 8] >> (int)(c % 8) & 1) != 0;
            var start = c;
            while (c < v.Clusters && (bits[c / 8] >> (int)(c % 8) & 1) != 0 == on)
            {
                if (c % 8 != 0) { c++; continue; }
                // Whole bytes of the same kind at once: a 1 TB volume has 32 million of them.
                var same = bits.AsSpan((int)(c / 8), (int)(need - c / 8)).IndexOfAnyExcept(on ? (byte)255 : (byte)0);
                var n = (same < 0 ? need - c / 8 : same) * 8;
                c = n > 0 ? Math.Min(v.Clusters, c + n) : c + 1;
            }
            if (!on) continue;
            runs.Add(new(at + start * v.Cluster, at + c * v.Cluster));
            used += c - start;
        }
        // The end of the partition too: the spare boot sector lives past the last cluster.
        runs.Add(new(at + v.Clusters * v.Cluster, at + size));
        return new(true, $"used space only: {Words.Size(used * v.Cluster)} of {Words.Size(size)}", EffigiRun.Merge(runs, 1 << 20), used * v.Cluster);
    }

    /// <summary>The files that lie on these bytes of the volume (counted from its start); null when its file table cannot be read.</summary>
    public static IReadOnlyList<string>? FilesOn(IEffigiMedium m, long at, int sector, IReadOnlyList<EffigiRun> bad, CancellationToken stop = default)
    {
        if (Look(m, at, sector) is not { } v) return null;
        var clusters = EffigiRun.Merge(bad.Select(r => new EffigiRun(r.Start / v.Cluster, (r.End + v.Cluster - 1) / v.Cluster)));
        var first = Fixed(m.Bytes(at + v.MftAt * v.Cluster, v.RecordSize, sector));
        if (first is null || Attributes(first)?.FirstOrDefault(x => x is { Type: 0x80, Name: "" }) is not { Resident: false } mft) return null;

        var places = new List<(long Record, long Cluster, long Count)>();
        long n = 0;
        foreach (var (cluster, count) in mft.Runs)
        {
            if (cluster < 0) return null;
            places.Add((n, cluster, count));
            n += count * v.Cluster / v.RecordSize;
        }
        byte[]? RecordAt(long number)
        {
            foreach (var (record, cluster, count) in places)
                if (number >= record && number < record + count * v.Cluster / v.RecordSize)
                    try { return Fixed(m.Bytes(at + cluster * v.Cluster + (number - record) * v.RecordSize, v.RecordSize, sector)); } catch (IOException) { return null; }
            return null;
        }
        static (string Name, long Parent)? NameOf(List<Attribute> list)
        {
            var names = list.Where(a => a is { Type: 0x30, Resident: true } && a.Value.Length > 66 && a.Value.Length >= 66 + 2 * a.Value[64]).ToList();
            return (names.FirstOrDefault(a => a.Value[65] != 2) ?? names.FirstOrDefault()) is { Value: var f } ? (Encoding.Unicode.GetString(f, 66, 2 * f[64]), BinaryPrimitives.ReadInt64LittleEndian(f) & 0xFFFFFFFFFFFF) : null;
        }

        var hits = new SortedSet<long>();
        var total = Math.Min(n, mft.Size / v.RecordSize);
        const int Chunk = 1 << 20;
        foreach (var (record, cluster, count) in places)
        {
            var bytes = Math.Min(count * v.Cluster, (total - record) * v.RecordSize);
            for (long pos = 0; pos < bytes; pos += Chunk)
            {
                stop.ThrowIfCancellationRequested();
                var take = (int)Math.Min(Chunk, bytes - pos);
                byte[] b;
                try { b = m.Bytes(at + cluster * v.Cluster + pos, take, sector); } catch (IOException) { continue; }
                for (var o = 0; o + v.RecordSize <= take; o += v.RecordSize)
                {
                    if (Fixed(b.AsSpan(o, v.RecordSize).ToArray()) is not { } r || (r[22] & 1) == 0 || Attributes(r) is not { } list) continue;
                    if (!list.Any(a => EffigiRun.Common(EffigiRun.Merge(a.Runs.Where(x => x.Cluster >= 0).Select(x => new EffigiRun(x.Cluster, x.Cluster + x.Count))), clusters).Count > 0)) continue;
                    var whose = BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(0x20)) & 0xFFFFFFFFFFFF;
                    hits.Add(whose != 0 ? whose : record + (pos + o) / v.RecordSize);
                }
            }
        }
        return hits.Select(h =>
        {
            var path = "";
            var at2 = h;
            for (var depth = 0; depth < 128 && at2 != RootRecord; depth++)
            {
                if (RecordAt(at2) is not { } r || Attributes(r) is not { } list || NameOf(list) is not { } name) return path.Length > 0 ? "(folder not found)" + path : "file number " + h;
                path = "/" + name.Name + path;
                at2 = name.Parent;
            }
            return path.Length > 0 ? path : "/";
        }).ToList();
    }
}
