using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Generalmajor.Engine;

/// <summary>Gives the copy its own disk ID, so that Windows takes it beside the From disk, and moves what the plan moved. Only the To disk.</summary>
public static class EffigiTableWriter
{
    private static void U32(byte[] b, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
    private static void U64(byte[] b, int at, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), v);
    private static long Get(byte[] b, int at) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(at));
    private static uint Get32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));

    /// <summary>New GUIDs for the disk and every partition, the spare table at the end of this disk, and the moved partition's new place.</summary>
    public static void NewGpt(IEffigiMedium to, EffigiTable old, int sector, EffigiMove? move)
    {
        var total = to.Size / sector;
        var sectors = (old.EntryCount * (long)old.EntrySize + sector - 1) / sector;
        var entries = new byte[sectors * sector];
        old.Entries.CopyTo(entries, 0);
        var first = Math.Max(old.FirstUsable, old.EntriesAt + sectors);
        var last = total - sectors - 2;
        for (var i = 0; i < old.EntryCount; i++)
        {
            var at = i * old.EntrySize;
            if (entries.AsSpan(at, 16).IndexOfAnyExcept((byte)0) < 0) continue;
            Guid.NewGuid().TryWriteBytes(entries.AsSpan(at + 16));
            if (move?.Index == i + 1)
            {
                U64(entries, at + 32, move.To / sector);
                U64(entries, at + 40, (move.To + move.Size) / sector - 1);
            }
            if (Get(entries, at + 32) < first || Get(entries, at + 40) > last) throw new EffigiException($"Partition {i + 1} does not fit between the partition tables of the To disk.");
        }

        var disk = Guid.NewGuid();
        byte[] Header(long mine, long other, long entriesAt)
        {
            var h = new byte[sector];
            "EFI PART"u8.CopyTo(h);
            U32(h, 8, 0x00010000);
            U32(h, 12, 92);
            U64(h, 24, mine);
            U64(h, 32, other);
            U64(h, 40, first);
            U64(h, 48, last);
            disk.TryWriteBytes(h.AsSpan(56));
            U64(h, 72, entriesAt);
            U32(h, 80, (uint)old.EntryCount);
            U32(h, 84, (uint)old.EntrySize);
            U32(h, 88, PartBackup.Crc(entries.AsSpan(0, old.EntryCount * old.EntrySize)));
            U32(h, 16, PartBackup.Crc(h.AsSpan(0, 92)));
            return h;
        }
        to.Write((total - 1 - sectors) * sector, entries, entries.Length);
        to.Write((total - 1) * sector, Header(total - 1, 1, total - 1 - sectors), sector);
        to.Write(old.EntriesAt * sector, entries, entries.Length);
        to.Write(sector, Header(1, total - 1, old.EntriesAt), sector);

        var mbr = to.Bytes(0, sector, sector);
        if (mbr[450] == 0xEE && mbr.AsSpan(462, 48).IndexOfAnyExcept((byte)0) < 0)
        {
            U32(mbr, 458, (uint)Math.Min(total - 1, uint.MaxValue));
            to.Write(0, mbr, sector);
        }
        to.Flush();
    }

    /// <summary>What is wrong with the GPT that is now on the disk, as read back from it; nothing when all is well.</summary>
    public static IReadOnlyList<string> Problems(IEffigiMedium m, int sector)
    {
        var bad = new List<string>();
        var total = m.Size / sector;
        try
        {
            var mbr = m.Bytes(0, sector, sector);
            if (mbr[510] != 0x55 || mbr[511] != 0xAA || !Enumerable.Range(0, 4).Any(i => mbr[450 + 16 * i] == 0xEE)) bad.Add("no protective MBR");
            (byte[] Header, byte[] Entries)? Half(string name, long lba)
            {
                var h = m.Bytes(lba * sector, sector, sector);
                if (!h.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) { bad.Add(name + " table: no header"); return null; }
                var size = Get32(h, 12);
                if (size < 92 || size > sector) { bad.Add(name + " table: header size"); return null; }
                var zeroed = h.AsSpan(0, (int)size).ToArray();
                U32(zeroed, 16, 0);
                if (PartBackup.Crc(zeroed) != Get32(h, 16)) { bad.Add(name + " table: header checksum wrong"); return null; }
                if (Get(h, 24) != lba) bad.Add($"{name} table: says it is at sector {Get(h, 24)}");
                var bytes = Get32(h, 80) * (long)Get32(h, 84);
                if (Get32(h, 84) < 128 || bytes is <= 0 or > 1 << 20 || Get(h, 72) < 2 || Get(h, 72) > (m.Size - bytes) / sector) { bad.Add(name + " table: entries out of place"); return null; }
                var e = m.Bytes(Get(h, 72) * sector, (int)bytes, sector);
                if (PartBackup.Crc(e) != Get32(h, 88)) { bad.Add(name + " table: entries checksum wrong"); return null; }
                return (h, e);
            }
            var (a, b) = (Half("main", 1), Half("spare", total - 1));
            if (a is not { } x) return bad;
            if (Get(x.Header, 32) != total - 1) bad.Add("the spare table is not at the end of the disk");
            if (b is { } y && (!x.Entries.AsSpan().SequenceEqual(y.Entries) || !x.Header.AsSpan(56, 16).SequenceEqual(y.Header.AsSpan(56, 16)))) bad.Add("the two tables differ");
            var (first, last, step) = (Get(x.Header, 40), Get(x.Header, 48), (int)Get32(x.Header, 84));
            var parts = new List<(long First, long Last, int N)>();
            for (var i = 0; i * step < x.Entries.Length; i++)
                if (x.Entries.AsSpan(i * step, 16).IndexOfAnyExcept((byte)0) >= 0) parts.Add((Get(x.Entries, i * step + 32), Get(x.Entries, i * step + 40), i + 1));
            parts.Sort();
            bad.AddRange(parts.Where(p => p.Last < p.First || p.First < first || p.Last > last).Select(p => $"partition {p.N} is outside the usable part of the disk"));
            for (var i = 1; i < parts.Count; i++)
                if (parts[i].First <= parts[i - 1].Last) bad.Add($"partitions {parts[i - 1].N} and {parts[i].N} overlap");
        }
        catch (Exception e) when (e is IOException or EffigiException) { bad.Add("it could not be read back: " + e.Message); }
        return bad;
    }

    /// <summary>A new MBR signature, written as a whole sector: a disk takes nothing less.</summary>
    public static uint NewSignature(IEffigiMedium to, uint old, int sector)
    {
        uint sig;
        do sig = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)); while (sig == 0 || sig == old);
        var b = to.Bytes(0, sector, sector);
        U32(b, 440, sig);
        to.Write(0, b, sector);
        to.Flush();
        return Get32(to.Bytes(0, sector, sector), 440) == sig ? sig : throw new IOException("the new disk ID was not read back as written");
    }
}
