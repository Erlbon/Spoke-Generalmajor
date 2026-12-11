using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>Clonezilla's image of one disk: a folder with a partclone image (format 0002) of each partition, and small files that describe the disk.
/// Read and written after the published layout. Experimental: no real Clonezilla has made or restored one for it yet.</summary>
public static partial class EffigiClonezilla
{
    /// <summary>One partition's image. Start and size are bytes of the disk.</summary>
    internal sealed record Part(string Dev, string Packed, IReadOnlyList<string> Files, long Start, long Size);

    private sealed record Row(string Dev, int Number, long Start, long Size, string Type);

    internal sealed record Image(string Dir, string Disk, bool Gpt, int Sector, long Size, long Bytes, IReadOnlyList<Part> Parts)
    {
        /// <summary>Partitions that no image was made of.</summary>
        public IReadOnlyList<string> Empty { get; init; } = [];

        /// <summary>The sectors that chain the logical partitions of an MBR disk.</summary>
        public IReadOnlyList<(long At, byte[] Bytes)> Logical { get; init; } = [];

        public string FileOf(string end) => Path.Combine(Dir, Disk + end) is var f && File.Exists(f) ? f : "";

        /// <summary>The start of the disk: the sectors with its partition table.</summary>
        public byte[] Head => File.ReadAllBytes(FileOf(Gpt ? "-gpt-1st" : "-mbr"));
    }

    private const int HeaderSize = 110, MostStrip = 64 << 20;
    private const string Extended = "5 f 85";

    // ---- what is in the folder

    [GeneratedRegex(@"^(?<dev>[^.]+)\.(?<fs>[^.]+)-ptcl-img(?:\.(?<packed>[a-z0-9]{3,}|gz|xz))?(?:\.(?<piece>[a-z]{2}))?$")]
    private static partial Regex ImageName();

    [GeneratedRegex(@"^\s*/dev/(\S+)\s*:.*?\bstart=\s*(\d{1,12}),\s*size=\s*(\d{1,12})(?:,\s*(?:type|Id)=\s*([^,\s]+))?", RegexOptions.Multiline)]
    private static partial Regex TableRow();

    private static string Field(string text, string pattern) => Regex.Match(text, pattern, RegexOptions.Multiline).Groups[1].Value;

    internal static bool IsOne(string dir) => Directory.EnumerateFiles(dir, "*-ptcl-img*").Any() && Directory.EnumerateFiles(dir, "*-pt.sf").Any();

    /// <summary>What the folder holds, or why it cannot be read.</summary>
    internal static (Image? Image, string Why) Read(string dir)
    {
        static (Image?, string) No(string why) => (null, why);
        if (!IsOne(dir)) return No("This folder is not a Clonezilla image of a whole disk (it needs a disk-pt.sf file and name.fs-ptcl-img files). Effigi cannot use it.");
        var tables = Directory.GetFiles(dir, "*-pt.sf");
        if (tables.Length > 1) return No($"This Clonezilla image holds more than one disk ({string.Join(", ", tables.Select(Path.GetFileName))}). Effigi reads images of one disk.");
        var text = File.ReadAllText(tables[0]);
        var (disk, label) = (Path.GetFileName(tables[0])[..^6], Field(text, @"^label:\s*(\w+)").ToLowerInvariant());
        if (label is not ("dos" or "gpt")) return No("The partition table in this Clonezilla image is of a kind Effigi does not read. It reads DOS (MBR) and GPT.");
        var sector = int.TryParse(Field(text, @"^sector-size:\s*(\d+)"), out var s) ? s : 512;
        if (sector is not (512 or 4096)) return No($"The sector size in the partition table is {sector}, which Effigi cannot use.");
        var rows = TableRow().Matches(text).Select(m => new Row(m.Groups[1].Value, int.TryParse(Field(m.Groups[1].Value, @"(\d{1,4})$"), out var n) ? n : 0,
            long.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture), long.Parse(m.Groups[3].ValueSpan, CultureInfo.InvariantCulture), m.Groups[4].Value)).ToList();
        if (rows.Count == 0) return No("The partition table file of this Clonezilla image lists no partitions.");

        var parts = new List<Part>();
        var names = Directory.GetFiles(dir, "*-ptcl-img*").Select(f => (File: f, Is: ImageName().Match(Path.GetFileName(f)).Groups)).ToList();
        if (Directory.GetFiles(dir, "*.*-img*").Except(names.Where(n => n.Is["dev"].Success).Select(n => n.File)).FirstOrDefault() is { } odd) return No($"The folder holds an image of a kind Effigi does not read ({Path.GetFileName(odd)}). It reads partclone images.");
        foreach (var g in names.GroupBy(n => n.Is["dev"].Value))
        {
            var files = g.OrderBy(n => n.Is["piece"].Value, StringComparer.Ordinal).ToList();
            var first = files[0].Is;
            var (packed, cut) = (first["packed"].Value, first["piece"].Success);
            if (packed is not ("" or "gz" or "xz" or "zst")) return No($"The image of {g.Key} is in a .{packed} compression, which Effigi does not read (it reads gzip, xz and zstd).");
            if (packed.Length > 0 && EffigiImages.Missing(packed) is { Length: > 0 } no) return No(no);
            if (files.Any(n => n.Is["packed"].Value != packed || n.Is["fs"].Value != first["fs"].Value) || files.Count > 1 && files.Any(n => !n.Is["piece"].Success)) return No($"There is more than one image of {g.Key}.");
            for (var i = 0; cut && i < files.Count; i++)
                if (files[i].Is["piece"].Value is var p && (p[0] - 'a') * 26 + p[1] - 'a' != i) return No($"A part of the image of {g.Key} is missing: the one before {Path.GetFileName(files[i].File)}.");
            if (rows.FirstOrDefault(r => r.Dev == g.Key) is not { } row) return No($"There is an image of {g.Key}, but the partition table has no such partition (a logical volume, or an image of something else). Effigi cannot place it on the disk.");
            parts.Add(new(g.Key, packed, files.Select(n => n.File).ToList(), row.Start * sector, row.Size * sector));
        }
        var image = new Image(Path.GetFullPath(dir), disk, label == "gpt", sector, 0, names.Sum(n => new FileInfo(n.File).Length), parts.OrderBy(p => p.Start).ToList());
        // sfdisk does not say how big the disk is; parted does.
        var sectors = rows.Max(r => r.Start + r.Size);
        if (image.Gpt) sectors = Math.Max(sectors + 33, (long.TryParse(Field(text, @"^last-lba:\s*(\d{1,12})\b"), out var last) ? last : 0) + 34);
        if (image.FileOf("-pt.parted") is { Length: > 0 } f && long.TryParse(Field(File.ReadAllText(f), @"^Disk\s+/dev/\S+:\s*(\d{1,12})s"), out var said)) sectors = Math.Max(sectors, said);
        image = image with
        {
            Size = sectors * sector, Logical = image.Gpt ? [] : Chain(rows, sector),
            Empty = rows.Where(r => parts.All(p => p.Dev != r.Dev) && !(r.Number <= 4 && Extended.Split(' ').Contains(r.Type))).Select(r => r.Dev).ToList(),
        };
        var needs = image.Gpt ? "-gpt-1st" : "-mbr";
        if (image.FileOf(needs).Length == 0) return No($"This Clonezilla image has no {disk}{needs} file, so the partition table of the disk cannot be rebuilt.");
        var start = Math.Max(sector, image.Parts[0].Start);
        foreach (var (end, most) in new[] { ("-mbr", 512), ("-gpt-1st", Math.Max(34 * sector, start)), ("-gpt-2nd", 34 * sector), ("-hidden-data-after-mbr", start - sector) })
            if (image.FileOf(end) is { Length: > 0 } small && new FileInfo(small).Length is var n && (n > most || n > image.Size || end == needs && n < 512)) return No($"{disk}{end} is {n} bytes, which cannot be right.");
        return (image, "");
    }

    /// <summary>Clonezilla keeps no copy of these sectors that says where they were: they follow from the table.</summary>
    private static List<(long At, byte[] Bytes)> Chain(List<Row> rows, int sector)
    {
        var all = new List<(long, byte[])>();
        if (rows.FirstOrDefault(r => r.Number <= 4 && Extended.Split(' ').Contains(r.Type)) is not { } ext) return all;
        var parts = rows.Where(r => r.Number > 4).OrderBy(r => r.Start).ToList();
        // The first is where the extended partition starts; each of the others in the gap before its own partition.
        var at = parts.Select((p, i) => i == 0 ? ext.Start : p.Start - Math.Clamp(p.Start - parts[i - 1].Start - parts[i - 1].Size, 1, 2048)).ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            if (!byte.TryParse(parts[i].Type, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var type)) continue;
            var b = new byte[512];
            void Entry(int e, byte kind, long start, long size)
            {
                byte[] entry = [0, 0xFE, 0xFF, 0xFF, kind, 0xFE, 0xFF, 0xFF, .. BitConverter.GetBytes((uint)start), .. BitConverter.GetBytes((uint)size)];
                entry.CopyTo(b, e);
            }
            Entry(446, type, parts[i].Start - at[i], parts[i].Size);
            if (i + 1 < parts.Count) Entry(462, 5, at[i + 1] - ext.Start, parts[i + 1].Start + parts[i + 1].Size - at[i + 1]);
            (b[510], b[511]) = (0x55, 0xAA);
            all.Add((at[i] * sector, b));
        }
        return all;
    }

    // ---- partclone images

    /// <summary>The runs of used blocks: one bit for a block, the lowest bit first.</summary>
    private static List<(long Start, long Count)> Runs(byte[] bits, long blocks)
    {
        var all = new List<(long, long)>();
        for (long b = 0; b < blocks;)
        {
            var (start, on) = (b, (bits[b / 8] >> (int)(b % 8) & 1) != 0);
            while (b < blocks && (bits[b / 8] >> (int)(b % 8) & 1) != 0 == on)
            {
                if (b % 8 != 0) { b++; continue; }
                var same = bits.AsSpan((int)(b / 8)).IndexOfAnyExcept(on ? (byte)255 : (byte)0);
                b = same == 0 ? b + 1 : same < 0 ? blocks : Math.Min(blocks, b + same * 8L);
            }
            if (on) all.Add((start, b - start));
        }
        return all;
    }

    /// <summary>Reads one partition's image to its end and checks every checksum. "put" gets its used blocks: where on the disk, and the bytes.</summary>
    private static void Restore(Part part, Action<long, ReadOnlyMemory<byte>> put, CancellationToken stop)
    {
        using var files = new Joined(part.Files);
        try
        {
            if (part.Packed.Length == 0) Partclone(files);
            else EffigiTools.Unpack(files, part.Packed, s => { Partclone(s); return true; }, stop);
        }
        catch (IOException e)
        {
            // A stop ends the program that unpacks: then the image only seems to end early.
            stop.ThrowIfCancellationRequested();
            throw new IOException($"the image of {part.Dev} ({Path.GetFileName(part.Files[0])}): {(e is EndOfStreamException ? "it ends early" : e.Message.TrimEnd('.'))}", e);
        }

        void Partclone(Stream s)
        {
            static IOException Bad(string why) => new(why);
            byte[] Take(long n) { var b = new byte[n]; s.ReadExactly(b); return b; }
            var h = Take(HeaderSize);
            uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(at));
            long U64(int at) => BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(at));
            int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(at));
            if (!h.AsSpan().StartsWith("partclone-image"u8)) throw Bad("it does not start as a partclone image");
            if (!h.AsSpan(30, 4).SequenceEqual("0002"u8)) throw Bad($"it is of another format ({Encoding.ASCII.GetString(h, 30, 4)}); Effigi reads format 0002 (partclone 0.3.0 and newer)");
            if (U16(34) != 0xC0DE) throw Bad("it was made on a big-endian computer, which Effigi does not read");
            if (U32(106) != PartBackup.CrcRaw(h.AsSpan(0, 106))) throw Bad("its header fails its checksum: the image is damaged");
            var (blocks, used, size, sums, per, fresh) = (U64(60), U64(76), (long)U32(84), U16(96), (long)U32(100), h[104] == 1);
            if (size is < 512 or > 4 << 20 || blocks < 1 || blocks > 1L << 33) throw Bad($"its header holds numbers that make no sense (block size {size}, {blocks} blocks)");
            if (blocks * size > part.Size) throw Bad("the file system in it is larger than the partition it belongs to");
            if (h[105] != 1) throw Bad("its bitmap is stored in a way that Effigi does not read");
            if (sums != 0 && (sums != 0x20 || U16(98) != 4)) throw Bad("its blocks carry checksums of a kind that Effigi does not read");
            if (sums == 0) per = Math.Max(1, (1 << 20) / size);
            else if (per < 1 || per * size > MostStrip) throw Bad($"its checksums are of a kind ({per} blocks each) that Effigi does not read");
            var bits = Take((blocks + 7) / 8);
            if (BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) != PartBackup.CrcRaw(bits)) throw Bad("its bitmap fails its checksum: the image is damaged");
            var runs = Runs(bits, blocks);
            if (runs.Sum(r => r.Count) != used) throw Bad("its bitmap and its header do not say the same: the image is damaged");

            var (b, sum, crc, run, done) = (new byte[per * size], new byte[4], uint.MaxValue, 0, 0L);
            for (long left = used, strip = 0; left > 0; strip++)
            {
                stop.ThrowIfCancellationRequested();
                var n = Math.Min(per, left);
                var bytes = b.AsMemory(0, (int)(n * size));
                s.ReadExactly(bytes.Span);
                if (sums != 0)
                {
                    // Each starts anew, or goes on from the one before. The one after a last short strip may be left out.
                    crc = PartBackup.CrcRaw(bytes.Span, fresh ? uint.MaxValue : crc);
                    var got = s.ReadAtLeast(sum, 4, false);
                    if ((got > 0 || n == per) && (got < 4 || BinaryPrimitives.ReadUInt32LittleEndian(sum) != crc)) throw Bad($"strip {strip} fails its checksum: the image is damaged");
                }
                left -= n;
                while (n > 0)
                {
                    if (done == runs[run].Count) (run, done) = (run + 1, 0);
                    var take = Math.Min(runs[run].Count - done, n);
                    put(part.Start + (runs[run].Start + done) * size, bytes[^(int)(n * size)..][..(int)(take * size)]);
                    done += take;
                    n -= take;
                }
            }
            // To its end: a packed file has a checksum of its own there.
            s.CopyTo(Stream.Null);
        }
    }

    /// <summary>The files of an image that was cut into pieces, as one.</summary>
    private sealed class Joined(IReadOnlyList<string> files) : Stream
    {
        private FileStream? now;
        private int next;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> into)
        {
            while (true)
            {
                if (now is null && next == files.Count) return 0;
                now ??= new(files[next++], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (now.Read(into) is > 0 and var n) return n;
                now.Dispose();
                now = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            now?.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- the whole disk

    /// <summary>The small files: what lies before the first partition, and after the last.</summary>
    private static IEnumerable<(long At, byte[] Bytes, string Name)> Around(Image i)
    {
        (long, byte[], string)? Of(string end, Func<byte[], long> at) => i.FileOf(end) is { Length: > 0 } f && File.ReadAllBytes(f) is var b ? (at(b), b, i.Disk + end) : null;
        return new[] { Of("-hidden-data-after-mbr", _ => i.Sector), Of(i.Gpt ? "-gpt-1st" : "-mbr", _ => 0), i.Gpt ? Of("-gpt-2nd", b => i.Size - b.Length) : null }.OfType<(long, byte[], string)>();
    }

    /// <summary>The disk again, into a raw file that is empty and sparse.</summary>
    internal static void Rebuild(Image i, FileStream raw, Action<long> progress, CancellationToken stop)
    {
        raw.SetLength(i.Size);
        void Put(long at, ReadOnlySpan<byte> b)
        {
            raw.Position = at;
            raw.Write(b);
        }
        foreach (var (at, b) in i.Logical) Put(at, b);
        foreach (var (at, b, _) in Around(i)) Put(at, b);
        foreach (var p in i.Parts)
            Restore(p, (at, b) =>
            {
                Put(at, b.Span);
                progress(at + b.Length);
            }, stop);
        if (raw.Length != i.Size) throw new IOException("the partitions do not fit on the disk");
    }

    /// <summary>An <see cref="IOException"/> when anything in the folder differs from the disk it was made of.</summary>
    internal static void Compare(Image i, FileStream raw, Action<long> progress, CancellationToken stop)
    {
        var x = Array.Empty<byte>();
        void Same(long at, ReadOnlySpan<byte> b, string name)
        {
            if (x.Length < b.Length) x = new byte[b.Length];
            raw.Position = at;
            raw.ReadExactly(x, 0, b.Length);
            if (!b.SequenceEqual(x.AsSpan(0, b.Length))) throw new IOException(name + " differs from the disk it was made of");
        }
        foreach (var (at, b, name) in Around(i)) Same(at, b, name);
        foreach (var p in i.Parts)
            Restore(p, (at, b) =>
            {
                Same(at, b.Span, "it");
                progress(at + b.Length);
            }, stop);
    }

    /// <summary>Why a disk cannot become a Clonezilla image; nothing when it can.</summary>
    public static string Why(EffigiDisk d) =>
        d.Parts.Count == 0 ? "This disk has no partition table Effigi can read (GPT or MBR with at least one partition), so it cannot be written as a Clonezilla image of a disk."
        : d.Parts.Any(p => p.Kind == "extended") ? "This disk has an extended partition, which Effigi cannot write as a Clonezilla image."
        : d.Table.Entries.Length > 32 * d.Sector ? "The partition table of this disk is larger than a Clonezilla image can hold." : "";

    /// <summary>A raw disk as a new folder: of NTFS the used clusters, of everything else every block. What was written, for the log.</summary>
    internal static List<string> Write(EffigiDisk disk, IEffigiMedium m, string dir, int level, Action<long> progress, CancellationToken stop)
    {
        const string Name = "sda";
        if (Why(disk) is { Length: > 0 } no) throw new IOException(no);
        var (t, ss, sectors, gpt, ntfs, said) = (disk.Table, disk.Sector, disk.Size / disk.Sector, disk.Style == "GPT", new HashSet<int>(), new List<string>());
        Directory.CreateDirectory(dir);
        foreach (var p in disk.Parts)
        {
            stop.ThrowIfCancellationRequested();
            var keep = Path.Combine(dir, "bitmap.bin");
            var v = EffigiNtfs.Look(m, p.Offset, ss);
            // One that is not made of whole clusters would lose its last sector, where the spare boot sector lives.
            var space = v is null ? null : p.Size % v.Cluster != 0 ? new(false, "its size is not a whole number of clusters: copied whole", [], 0) : EffigiNtfs.UsedSpace(m, p.Offset, p.Size, ss, keep);
            File.Delete(keep);
            if (space is { Ok: true }) ntfs.Add(p.Index);
            var size = ntfs.Contains(p.Index) ? v!.Cluster : ss;
            var blocks = p.Size / size;
            var bits = new byte[(blocks + 7) / 8];
            foreach (var r in space is { Ok: true } ? space.Runs : [new EffigiRun(p.Offset, p.Offset + p.Size)])
                for (long b = (r.Start - p.Offset) / size, end = (r.End - p.Offset + size - 1) / size; b < end;)
                    if (b % 8 == 0 && end - b >= 8)
                    {
                        bits.AsSpan((int)(b / 8), (int)((end - b) / 8)).Fill(255);
                        b += (end - b) / 8 * 8;
                    }
                    else bits[b / 8] |= (byte)(1 << (int)(b++ % 8));
            var runs = Runs(bits, blocks);
            var file = Path.Combine(dir, $"{Name}{p.Index}.{(ntfs.Contains(p.Index) ? "ntfs" : "dd")}-ptcl-img.zst");
            EffigiTools.Pack(s => Partclone(m, s, p, size, blocks, bits, runs, ntfs.Contains(p.Index) ? "NTFS" : "raw", progress, stop), 0, file, level, stop);
            said.Add($"{Path.GetFileName(file)}: {runs.Sum(r => r.Count)} of {blocks} blocks of {size} bytes{(space is { Ok: false } ? $" ({space.Message})" : "")}, packed to {new FileInfo(file).Length} bytes");
        }
        void Text(string name, params IEnumerable<string> lines) => File.WriteAllText(Path.Combine(dir, name), EffigiJob.Ascii(string.Join('\n', lines) + "\n"));
        void Bytes(string end, long at, long n) => File.WriteAllBytes(Path.Combine(dir, Name + end), m.Bytes(at, (int)n, ss));
        string Dev(EffigiPart p) => $"/dev/{Name}{p.Index}";
        string Unique(EffigiPart p) => new Guid(t.Entries.AsSpan((p.Index - 1) * t.EntrySize + 16, 16)).ToString().ToUpperInvariant();
        var boot = m.Bytes(0, 512, ss);
        IEnumerable<string> about = gpt ? ["label: gpt", "label-id: " + t.DiskGuid.ToString().ToUpperInvariant(), "device: /dev/" + Name, "unit: sectors", "first-lba: 34", $"last-lba: {sectors - 34}"]
            : ["label: dos", $"label-id: 0x{t.Signature:x8}", "device: /dev/" + Name, "unit: sectors"];
        Text(Name + "-pt.sf", [.. about, "sector-size: " + ss, "", .. disk.Parts.Select(p => $"{Dev(p)} : start={p.Offset / ss,12}, size={p.Size / ss,12}, type="
            + (gpt ? $"{p.TypeGuid}, uuid={Unique(p)}" + (p.Name.Length > 0 ? $", name=\"{p.Name.Replace('"', '_')}\"" : "") : $"{p.MbrType:x}{(boot[446 + 16 * (p.Index - 1)] == 0x80 ? ", bootable" : "")}"))]);
        Text(Name + "-pt.parted", "Model: Effigi (experimental)", $"Disk /dev/{Name}: {sectors}s", $"Sector size (logical/physical): {ss}B/{ss}B", "Partition Table: " + (gpt ? "gpt" : "msdos"));
        Text("parts", string.Join(' ', disk.Parts.Select(p => $"{Name}{p.Index}")));
        Text("disk", Name);
        Text("dev-fs.list", ["# <Device name> <File system>", .. disk.Parts.Select(p => $"{Dev(p)} {(ntfs.Contains(p.Index) ? "ntfs" : "raw")}")]);
        Text("blkdev.list", ["# NAME SIZE TYPE", $"/dev/{Name} {disk.Size} disk", .. disk.Parts.Select(p => $"{Dev(p)} {p.Size} part")]);
        Text("blkid.list", disk.Parts.Select(p => Dev(p) + ":" + (gpt ? $" PARTUUID=\"{Unique(p).ToLowerInvariant()}\"" : "")));
        Text("clonezilla-img", "Clonezilla-style image folder made by Effigi in Spoke-Generalmajor (experimental support: not yet restored by a real Clonezilla).");
        Text("Info-saved-by-cmd.txt", "Made by Effigi (Spoke-Generalmajor), not by Clonezilla. Each partition is a partclone image (format 0002, CRC-32) packed with zstd. NTFS partitions hold their used clusters only; everything else is saved whole as dd.",
            "EXPERIMENTAL: a real Clonezilla has not yet restored this folder.");
        if (gpt)
        {
            Bytes("-gpt-1st", 0, 34 * ss);
            Bytes("-gpt-2nd", disk.Size - 33 * ss, 33 * ss);
        }
        else
        {
            Bytes("-mbr", 0, 512);
            if (disk.Parts.Min(p => p.Offset) is var first && first > ss && first <= 2048 * ss) Bytes("-hidden-data-after-mbr", ss, first - ss);
        }
        return said;
    }

    private static void Partclone(IEffigiMedium m, Stream to, EffigiPart part, int size, long blocks, byte[] bits, List<(long Start, long Count)> runs, string fs, Action<long> progress, CancellationToken stop)
    {
        var (h, used, per) = (new byte[HeaderSize], runs.Sum(r => r.Count), Math.Max(1, (1 << 20) / size));
        void U16(int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(o), (ushort)v);
        void U32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(o), v);
        void U64(int o, long v) => BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(o), v);
        void Sum(uint crc)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, crc);
            to.Write(b);
        }
        "partclone-image"u8.CopyTo(h);
        "0.3.27"u8.CopyTo(h.AsSpan(16));
        "0002"u8.CopyTo(h.AsSpan(30));
        U16(34, 0xC0DE);
        Encoding.ASCII.GetBytes(fs).CopyTo(h, 36);
        U64(52, part.Size); U64(60, blocks); U64(68, used); U64(76, used); U32(84, (uint)size);
        // The size of what follows, its version, 64 bits; then the checksums: CRC-32, four bytes, after so many blocks, each from its own start; a bit for a block.
        U32(88, 18); U16(92, 2); U16(94, 64); U16(96, 0x20); U16(98, 4); U32(100, (uint)per);
        (h[104], h[105]) = (1, 1);
        U32(106, PartBackup.CrcRaw(h.AsSpan(0, 106)));
        to.Write(h);
        to.Write(bits);
        Sum(PartBackup.CrcRaw(bits));
        var (b, crc, inside) = (new byte[per * size], uint.MaxValue, 0L);
        foreach (var (start, count) in runs)
            for (long done = 0; done < count;)
            {
                stop.ThrowIfCancellationRequested();
                var n = Math.Min(count - done, per - inside);
                var bytes = (int)(n * size);
                m.Read(part.Offset + (start + done) * size, b, bytes);
                to.Write(b, 0, bytes);
                crc = PartBackup.CrcRaw(b.AsSpan(0, bytes), crc);
                done += n;
                inside += n;
                progress(part.Offset + (start + done) * size);
                if (inside < per) continue;
                Sum(crc);
                (crc, inside) = (uint.MaxValue, 0);
            }
        if (inside > 0) Sum(crc);
    }
}
