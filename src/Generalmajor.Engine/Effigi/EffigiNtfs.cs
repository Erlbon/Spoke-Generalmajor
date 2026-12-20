using System.Buffers.Binary;
using System.Text;

namespace Generalmajor.Engine;

/// <summary>What the copy needs of NTFS: which clusters are in use, and which files lie on some of them. It only reads.</summary>
public static class EffigiNtfs
{
    public sealed record Volume(int Cluster, long Clusters, long MftAt, int RecordSize);

    public sealed record Used(bool Ok, string Message, IReadOnlyList<EffigiRun> Runs, long Bytes);

    private sealed record Attribute(uint Type, bool Resident, string Name, byte[] Value, List<(long Cluster, long Count)> Runs, long Size, long StartingVcn = 0);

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
                all.Add(new(type, false, name, [], runs, BinaryPrimitives.ReadInt64LittleEndian(a[48..]), BinaryPrimitives.ReadInt64LittleEndian(a[16..])));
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

    private static List<long> AttributeListRecords(byte[] b)
    {
        var records = new List<long>();
        var seen = new HashSet<long>();
        for (var at = 0; at + 26 <= b.Length;)
        {
            int len = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 4));
            if (len < 26 || at + len > b.Length) break;
            var rec = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(at + 16)) & 0xFFFFFFFFFFFF;
            if (seen.Add(rec)) records.Add(rec);
            at += len;
        }
        return records;
    }

    private static List<Attribute>? AllAttributes(IEffigiMedium m, long part, Volume v, int sector, long self, byte[] record, Func<long, byte[]?> readRecord)
    {
        var list = Attributes(record);
        if (list is null) return null;
        var attrList = list.FirstOrDefault(x => x.Type == 0x20);
        if (attrList is null) return list;
        var raw = attrList.Resident ? attrList.Value : Content(m, part, v, sector, attrList.Runs, attrList.Size);
        if (raw is null) return null;
        var all = new List<Attribute>(list);
        foreach (var rec in AttributeListRecords(raw))
        {
            if (rec == self) continue;
            if (readRecord(rec) is not { } ext || Attributes(ext) is not { } extList) return null;
            all.AddRange(extList.Where(x => x.Type != 0x20));
        }
        return all;
    }

    private static List<(long Record, long Cluster, long Count)> BuildPlaces(IEnumerable<(long Cluster, long Count)> runs, Volume v)
    {
        var places = new List<(long Record, long Cluster, long Count)>();
        long n = 0;
        foreach (var (cluster, count) in runs)
        {
            if (cluster < 0) return [];
            places.Add((n, cluster, count));
            n += count * v.Cluster / v.RecordSize;
        }
        return places;
    }

    private static byte[]? ReadMftRecord(IEffigiMedium m, long part, Volume v, int sector, List<(long Record, long Cluster, long Count)> places, long number)
    {
        foreach (var (record, cluster, count) in places)
            if (number >= record && number < record + count * v.Cluster / v.RecordSize)
                try { return Fixed(m.Bytes(part + cluster * v.Cluster + (number - record) * v.RecordSize, v.RecordSize, sector)); } catch (IOException) { return null; }
        return null;
    }

    private static (List<(long Record, long Cluster, long Count)> Places, long MftSize)? MftLayout(IEffigiMedium m, long part, Volume v, int sector)
    {
        var first = Fixed(m.Bytes(part + v.MftAt * v.Cluster, v.RecordSize, sector));
        if (first is null || Attributes(first) is not { } baseAttrs) return null;
        var baseData = baseAttrs.Where(x => x is { Type: 0x80, Name: "", Resident: false }).OrderBy(x => x.StartingVcn).ToList();
        if (baseData.Count == 0) return null;
        var places = BuildPlaces(baseData.SelectMany(x => x.Runs), v);
        if (places.Count == 0) return null;
        var size = baseData[0].Size;
        if (baseAttrs.Any(x => x.Type == 0x20))
        {
            var full = AllAttributes(m, part, v, sector, 0, first, n => ReadMftRecord(m, part, v, sector, places, n));
            if (full is null) return null;
            var allData = full.Where(x => x is { Type: 0x80, Name: "", Resident: false }).OrderBy(x => x.StartingVcn).ToList();
            if (allData.Count == 0) return null;
            places = BuildPlaces(allData.SelectMany(x => x.Runs), v);
            if (places.Count == 0) return null;
            size = allData[0].Size;
        }
        return (places, size);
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
                if (r is not null && Attributes(r) is { } list)
                {
                    if (list.Any(x => x.Type == 0x20))
                    {
                        var layout = MftLayout(m, at, v, sector);
                        list = layout is { } l ? AllAttributes(m, at, v, sector, BitmapRecord, r, n => ReadMftRecord(m, at, v, sector, l.Places, n)) : null;
                    }
                    if (list is not null && list.Where(x => x is { Type: 0x80, Name: "" }).OrderBy(x => x.StartingVcn).ToList() is { Count: > 0 } datas)
                    {
                        var head = datas[0];
                        bits = head.Resident ? head.Value : Content(m, at, v, sector, datas.Where(x => !x.Resident).SelectMany(x => x.Runs).ToList(), head.Size);
                    }
                }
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
        if (MftLayout(m, at, v, sector) is not { } layout) return null;
        var (places, mftSize) = layout;
        var n = places.Sum(p => p.Count * v.Cluster / v.RecordSize);
        byte[]? RecordAt(long number) => ReadMftRecord(m, at, v, sector, places, number);
        static (string Name, long Parent)? NameOf(List<Attribute> list)
        {
            var names = list.Where(a => a is { Type: 0x30, Resident: true } && a.Value.Length > 66 && a.Value.Length >= 66 + 2 * a.Value[64]).ToList();
            return (names.FirstOrDefault(a => a.Value[65] != 2) ?? names.FirstOrDefault()) is { Value: var f } ? (Encoding.Unicode.GetString(f, 66, 2 * f[64]), BinaryPrimitives.ReadInt64LittleEndian(f) & 0xFFFFFFFFFFFF) : null;
        }

        var hits = new SortedSet<long>();
        var total = Math.Min(n, mftSize / v.RecordSize);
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
                if (RecordAt(at2) is not { } r || AllAttributes(m, at, v, sector, at2, r, RecordAt) is not { } list || NameOf(list) is not { } name) return path.Length > 0 ? "(folder not found)" + path : "file number " + h;
                path = "/" + name.Name + path;
                at2 = name.Parent;
            }
            return path.Length > 0 ? path : "/";
        }).ToList();
    }
}
