using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>Every disk here is an ordinary file in a temporary folder. No real or virtual disk is ever opened.</summary>
public sealed partial class EffigiTests : IDisposable
{
    private const int MiB = 1 << 20, Ss = 512, Cluster = 4096;
    private const long EfiAt = MiB, EfiSize = 2 * MiB, WinAt = 4 * MiB, WinSize = 24 * MiB, RecAt = 28 * MiB, RecSize = 2 * MiB, OldSize = 32 * MiB, NewSize = 48 * MiB;

    /// <summary>Where big.bin lies: two pieces, so that its run list has a step back too.</summary>
    private static readonly (long Cluster, long Count)[] pieces = [(3000, 60), (1000, 100)];

    private readonly string dir = Directory.CreateTempSubdirectory("effigi-test").FullName;

    public EffigiTests()
    {
        Environment.SetEnvironmentVariable("GENERALMAJOR_LOGS", Path.Combine(AppContext.BaseDirectory, "test-logs"));
        Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(AppContext.BaseDirectory, "test-inuse"));
        EffigiTools.Folder = none;
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // ---- the pretend disks

    private static void Put16(byte[] b, int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), (ushort)v);
    private static void Put32(byte[] b, int at, long v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), (uint)v);
    private static void Put64(byte[] b, int at, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), v);

    private static byte[] Attribute(uint type, byte[] value)
    {
        var b = new byte[(24 + value.Length + 7) / 8 * 8];
        Put32(b, 0, type); Put32(b, 4, b.Length); Put16(b, 10, 24); Put32(b, 16, value.Length); Put16(b, 20, 24);
        value.CopyTo(b, 24);
        return b;
    }

    private static byte[] Attribute(uint type, long size, params (long Cluster, long Count)[] runs)
    {
        var list = new List<byte>();
        long last = 0;
        foreach (var (cluster, count) in runs)
        {
            list.AddRange([0x32, (byte)count, (byte)(count >> 8)]);
            var step = cluster - last;
            list.AddRange([(byte)step, (byte)(step >> 8), (byte)(step >> 16)]);
            last = cluster;
        }
        list.Add(0);
        var b = new byte[(64 + list.Count + 7) / 8 * 8];
        Put32(b, 0, type); Put32(b, 4, b.Length); b[8] = 1; Put16(b, 10, 64); Put16(b, 32, 64); Put64(b, 40, size); Put64(b, 48, size); Put64(b, 56, size);
        list.ToArray().CopyTo(b, 64);
        return b;
    }

    private static byte[] NameOf(long parent, string name)
    {
        var b = new byte[66 + 2 * name.Length];
        Put64(b, 0, parent | 1L << 48);
        b[64] = (byte)name.Length; b[65] = 3;
        Encoding.Unicode.GetBytes(name).CopyTo(b, 66);
        return Attribute(0x30, b);
    }

    private static byte[] FileRecord(int flags, params byte[][] attributes)
    {
        var b = new byte[1024];
        "FILE"u8.CopyTo(b);
        Put16(b, 4, 48); Put16(b, 6, 3); Put16(b, 0x14, 56); Put16(b, 22, flags);
        var at = 56;
        foreach (var a in attributes) { a.CopyTo(b, at); at += a.Length; }
        Put32(b, at, uint.MaxValue);
        Put16(b, 48, 7);
        for (var i = 1; i < 3; i++) { b.AsSpan(i * 512 - 2, 2).CopyTo(b.AsSpan(48 + 2 * i)); Put16(b, i * 512 - 2, 7); }
        return b;
    }

    /// <summary>A small but whole NTFS: its file table at cluster 4, its bitmap at cluster 20, a folder and a file. The free space is 0xAA.</summary>
    private static byte[] Ntfs(long size)
    {
        var v = new byte[size];
        v.AsSpan().Fill(0xAA);
        var sectors = size / Ss - 1;
        var clusters = sectors / 8;
        v.AsSpan(0, 32 * Cluster).Clear();
        Encoding.ASCII.GetBytes("xxxNTFS    ").CopyTo(v, 0);
        Put16(v, 11, Ss); v[13] = 8; Put64(v, 0x28, sectors); Put64(v, 0x30, 4); v[0x40] = unchecked((byte)-10); Put16(v, 510, 0xAA55);
        var bits = new byte[(clusters + 7) / 8];
        foreach (var (c, n) in pieces.Append((0, 32))) for (var i = c; i < c + n; i++) bits[i / 8] |= (byte)(1 << (int)(i % 8));
        bits.CopyTo(v, 20 * Cluster);
        void Record(int n, byte[] r) => r.CopyTo(v, 4 * Cluster + n * 1024);
        Record(0, FileRecord(1, NameOf(5, "$MFT"), Attribute(0x80, 32 * 1024, (4, 8))));
        Record(5, FileRecord(3, NameOf(5, ".")));
        Record(6, FileRecord(1, NameOf(5, "$Bitmap"), Attribute(0x80, bits.Length, (20, 1))));
        Record(24, FileRecord(3, NameOf(5, "papers")));
        Record(25, FileRecord(1, NameOf(24, "big.bin"), Attribute(0x80, 160 * Cluster, pieces)));
        Record(26, FileRecord(1, NameOf(24, "safe.bin"), Attribute(0x80, "nothing to see"u8.ToArray())));
        foreach (var (c, n) in pieces) new Random((int)c).NextBytes(v.AsSpan((int)c * Cluster, (int)n * Cluster));
        new Random(1).NextBytes(v.AsSpan((int)(clusters * Cluster)));
        return v;
    }

    private static byte[] GptDisk()
    {
        var b = new byte[OldSize];
        var entries = new byte[128 * 128];
        void Entry(int i, string type, long at, long size, string name, long attributes = 0)
        {
            new Guid(type).TryWriteBytes(entries.AsSpan(i * 128));
            Guid.NewGuid().TryWriteBytes(entries.AsSpan(i * 128 + 16));
            Put64(entries, i * 128 + 32, at / Ss); Put64(entries, i * 128 + 40, (at + size) / Ss - 1); Put64(entries, i * 128 + 48, attributes);
            Encoding.Unicode.GetBytes(name).CopyTo(entries, i * 128 + 56);
        }
        Entry(0, EffigiTable.Efi, EfiAt, EfiSize, "EFI");
        Entry(1, EffigiTable.Msr, 3 * MiB, MiB, "MSR");
        Entry(2, EffigiTable.Data, WinAt, WinSize, "Basic data partition");
        Entry(3, EffigiTable.Recovery, RecAt, RecSize, "Windows RE", long.MinValue | 1);
        var total = OldSize / Ss;
        var disk = Guid.NewGuid();
        byte[] Header(long mine, long other, long at)
        {
            var h = new byte[Ss];
            "EFI PART"u8.CopyTo(h);
            Put32(h, 8, 0x10000); Put32(h, 12, 92); Put64(h, 24, mine); Put64(h, 32, other); Put64(h, 40, 34); Put64(h, 48, total - 34);
            disk.TryWriteBytes(h.AsSpan(56));
            Put64(h, 72, at); Put32(h, 80, 128); Put32(h, 84, 128); Put32(h, 88, PartBackup.Crc(entries)); Put32(h, 16, PartBackup.Crc(h.AsSpan(0, 92)));
            return h;
        }
        b[450] = 0xEE; Put32(b, 454, 1); Put32(b, 458, total - 1); Put16(b, 510, 0xAA55);
        Header(1, total - 1, 2).CopyTo(b, Ss);
        entries.CopyTo(b, 2 * Ss);
        entries.CopyTo(b, (total - 33) * Ss);
        Header(total - 1, 1, total - 33).CopyTo(b, (total - 1) * Ss);
        new Random(2).NextBytes(b.AsSpan((int)EfiAt, (int)EfiSize));
        Ntfs(WinSize).CopyTo(b, WinAt);
        new Random(3).NextBytes(b.AsSpan((int)RecAt, (int)RecSize));
        return b;
    }

    private static byte[] MbrDisk()
    {
        var b = new byte[16 * MiB];
        new Random(4).NextBytes(b.AsSpan(0, 440));
        Put32(b, 440, 0x12345678);
        b[446] = 0x80; b[450] = 7; Put32(b, 454, 2048); Put32(b, 458, 12 * MiB / Ss); Put16(b, 510, 0xAA55);
        Ntfs(12 * MiB).CopyTo(b, MiB);
        return b;
    }

    // Assert.All and Assert.Equal are far too slow for whole disks.
    private static void Only(byte value, ReadOnlySpan<byte> bytes) => Assert.Equal(-1, bytes.IndexOfAnyExcept(value));

    private static void Same(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> bytes) => Assert.True(expected.SequenceEqual(bytes), "the bytes differ");

    private string Write(string name, byte[] bytes)
    {
        var f = Path.Combine(dir, name);
        File.WriteAllBytes(f, bytes);
        return f;
    }

    private FakeStorage Storage(params object[] disks)
    {
        var f = Path.Combine(dir, "disks.json");
        File.WriteAllText(f, JsonSerializer.Serialize(disks));
        return new(f);
    }

    /// <summary>Disk 1 is the GPT disk, disk 2 a bigger one that holds 0xEE everywhere, as a used disk would.</summary>
    private FakeStorage Two()
    {
        Write("old.img", GptDisk());
        var b = new byte[NewSize];
        b.AsSpan().Fill(0xEE);
        Write("new.img", b);
        return Storage(new { Number = 1, Name = "Old Disk WD10", Serial = "WD-OLD123456", DiskImage = "old.img", Size = OldSize }, new { Number = 2, Name = "New Disk SSD", Serial = "S5NEW987654", DiskImage = "new.img", Size = NewSize });
    }

    private byte[] Image(string name) => File.ReadAllBytes(Path.Combine(dir, name));

    private static EffigiRequest Ask(FakeStorage s, int from = 1, int to = 2) => new() { Old = EffigiDisk.All(s).First(d => d.Number == from), New = EffigiDisk.All(s).First(d => d.Number == to), Root = EffigiFolder.Root(s) };

    private static string Run(EffigiJob job, CancellationToken stop = default)
    {
        job.Run(stop);
        return job.State + ": " + job.Message;
    }

    /// <summary>A disk with bad places, or one that stops answering, or is stopped by hand.</summary>
    private sealed class Pretend(IEffigiMedium inner, Action<long, int>? onRead = null, Action<long, int>? onWrite = null) : IEffigiMedium
    {
        public long Size => inner.Size;
        public void Read(long at, byte[] into, int count) { onRead?.Invoke(at, count); inner.Read(at, into, count); }
        public void Write(long at, byte[] from, int count) { onWrite?.Invoke(at, count); inner.Write(at, from, count); }
        public void Flush() => inner.Flush();
        public void Dispose() => inner.Dispose();

        public static Func<EffigiDisk, bool, IEffigiMedium> From(Action<long, int> read) => (d, w) => d.Number == 1 && !w ? new Pretend(EffigiMedium.Open(d, w), read) : EffigiMedium.Open(d, w);
        /// <summary>The same, from the moment the To disk is open for writing.</summary>
        public static Func<EffigiDisk, bool, IEffigiMedium> FromLater(Action<long, int> read)
        {
            var copying = false;
            return (d, w) => { copying |= w; return From((at, n) => { if (copying) read(at, n); })(d, w); };
        }

        public static Func<EffigiDisk, bool, IEffigiMedium> To(Action<long, int> write) => (d, w) => w ? new Pretend(EffigiMedium.Open(d, w), null, write) : EffigiMedium.Open(d, w);
    }

    private static Action<long, int> Bad(params (long Start, long End)[] runs) => (at, n) => { if (runs.Any(r => at < r.End && at + n > r.Start)) throw new IOException("bad sector"); };

    // ---- the table, the used space, the plan

    [Fact]
    public void The_table_is_read()
    {
        var old = EffigiDisk.All(Two())[0];
        Assert.Equal("GPT", old.Style);
        Assert.Equal(["efi", "msr", "data", "recovery"], old.Parts.Select(p => p.Kind));
        Assert.Equal([false, false, true, false], old.Parts.Select(p => p.IsNtfs));
        Assert.Equal("Windows RE", old.Parts[3].Name);
        Assert.Equal("serial:WD-OLD123456", old.Identity);
        Assert.Equal("Partition 3 (Data, NTFS)", old.Parts[2].Label);
    }

    [Fact]
    public void A_damaged_first_table_is_read_from_the_spare_one()
    {
        var s = Two();
        var b = Image("old.img");
        b.AsSpan(Ss, 33 * Ss).Clear();
        Write("old.img", b);
        var old = EffigiDisk.All(s)[0];
        Assert.Equal(4, old.Parts.Count);
        Assert.Equal("The disk's main partition table is damaged. A spare copy of it was used instead.", old.TableNote);
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s))));
        using var m = EffigiMedium.Open(EffigiDisk.All(s)[1], false);
        Assert.Empty(EffigiTableWriter.Problems(m, Ss));
    }

    [Fact]
    public void Only_the_used_clusters_are_found()
    {
        var old = EffigiDisk.All(Two())[0];
        using var m = EffigiMedium.Open(old, false);
        var u = EffigiNtfs.UsedSpace(m, WinAt, WinSize, Ss, Path.Combine(dir, "bitmap.bin"));
        Assert.True(u.Ok, u.Message);
        Assert.Equal((32 + 160) * Cluster, u.Bytes);
        Assert.Equal([new EffigiRun(WinAt, WinAt + 32 * Cluster), new(WinAt + 1000 * Cluster, WinAt + 1100 * Cluster), new(WinAt + 3000 * Cluster, WinAt + 3060 * Cluster), new(WinAt + 6143 * Cluster, WinAt + WinSize)], u.Runs);
    }

    [Fact]
    public void A_volume_that_claims_too_much_is_copied_whole()
    {
        var old = EffigiDisk.All(Two())[0];
        using var m = EffigiMedium.Open(old, false);
        Assert.Equal("the NTFS volume claims more than its partition: copied whole", EffigiNtfs.UsedSpace(m, WinAt, WinSize - MiB, Ss, Path.Combine(dir, "b1")).Message);
        Assert.Equal("no NTFS boot sector: copied whole", EffigiNtfs.UsedSpace(m, EfiAt, EfiSize, Ss, Path.Combine(dir, "b2")).Message);
    }

    [Fact]
    public void A_bitmap_that_cannot_be_read_means_a_whole_copy()
    {
        var s = Two();
        var job = new EffigiJob(s, Ask(s)) { Open = Pretend.From(Bad((WinAt + 20 * Cluster, WinAt + 20 * Cluster + Ss))) };
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal("$Bitmap not readable: copied whole", job.Plan!.Areas[1].Note);
        Assert.Equal(WinSize, job.Plan.Areas[1].Used);
    }

    [Fact]
    public void The_plan()
    {
        var s = Two();
        var (old, to) = (EffigiDisk.All(s)[0], EffigiDisk.All(s)[1]);
        using var m = EffigiMedium.Open(old, false);
        var plan = EffigiPlan.Make(old, to, false, p => EffigiNtfs.UsedSpace(m, p.Offset, p.Size, Ss, Path.Combine(dir, "bitmap.bin")));
        Assert.True(plan.Ok, plan.Message);
        Assert.Equal(["Partition table and boot code", "Partition 3 (Data, NTFS)", "Partition 1 (EFI system)", "Partition 4 (Recovery, Windows recovery)", "Partition 2 (Microsoft reserved)"], plan.Areas.Select(a => a.Name));
        // The last usable sector is the one before the spare table: 33 sectors from the end.
        var expected = (NewSize - 33 * Ss - RecSize) / MiB * MiB;
        Assert.Equal(new EffigiMove(4, RecAt, expected, RecSize), plan.Move);
        Assert.Equal(expected, plan.Areas[3].OutPos);
        Assert.Equal("Windows recovery: copied whole", plan.Areas[3].Note);
        Assert.Equal(3, plan.Windows!.Index);
        Assert.Equal(plan.DomainBytes, EffigiRun.Sum(plan.DomainMap(old.Size).Runs("+")));

        var every = EffigiPlan.Make(old, to, true, _ => throw new InvalidOperationException());
        Assert.Equal((0, OldSize, 0), (every.Areas.Single().InPos, every.Areas.Single().Size, every.Areas.Single().OutPos));
        Assert.Null(every.Move);

        var image = EffigiPlan.Make(old, EffigiImages.Stub(old, Path.Combine(dir, "x.img")), false, _ => new(false, "", [], 0));
        Assert.Null(image.Move);
        Assert.Equal("Backup partition table", image.Areas[^1].Name);
        Assert.Equal(OldSize, image.Areas[^1].InPos + image.Areas[^1].Size);
    }

    [Fact]
    public void A_partition_that_does_not_line_up_is_refused()
    {
        var s = Two();
        var old = EffigiDisk.All(s)[0];
        old = old with { Table = old.Table with { Parts = [new(1, MiB + 100, MiB, "data")] } };
        var plan = EffigiPlan.Make(old, EffigiDisk.All(s)[1], false, _ => throw new InvalidOperationException());
        Assert.False(plan.Ok);
        Assert.Contains("does not line up with the disk's sector size", plan.Message);
        old = old with { Table = old.Table with { Parts = [new(1, MiB, OldSize, "data")] } };
        Assert.Contains("past the end of the From disk", EffigiPlan.Make(old, EffigiDisk.All(s)[1], false, _ => throw new InvalidOperationException()).Message);
    }

    // ---- which disk may be the To disk

    private static EffigiDisk Real(int number, long size = 500L << 30, string bus = "SATA", string serial = "", string unique = "", int sector = 512, bool boot = false, bool readOnly = false, IReadOnlyList<EffigiPart>? parts = null) => new()
    {
        Disk = new() { Number = number, Name = "Pretend", Size = size, BusType = bus, Serial = serial, UniqueId = unique, SectorSize = sector, IsBoot = boot, IsReadOnly = readOnly },
        Target = $@"\\.\NotADisk{number}", Table = new() { Style = "GPT", Parts = parts ?? [] },
    };

    [Fact]
    public void Refusals_of_the_To_disk()
    {
        var old = Real(1, serial: "SERIAL0001");
        Assert.Empty(EffigiDisk.NewWhy(old, Real(2, serial: "SERIAL0002"), true));
        Assert.Equal("Outside IanitorPE only virtual test disks (VHD/VHDX) can be copied to.", Assert.Single(EffigiDisk.NewWhy(old, Real(2, serial: "SERIAL0002"), false)));
        Assert.Empty(EffigiDisk.NewWhy(old, Real(2, bus: "File Backed Virtual"), false));
        Assert.Equal("Too small: 400.0 GB, the From disk is 500.0 GB. The To disk must be at least as big.", Assert.Single(EffigiDisk.NewWhy(old, Real(2, 400L << 30), true)));
        Assert.Equal("The two disks use different sector sizes (4096-byte against 512-byte), so the copy cannot be started.", Assert.Single(EffigiDisk.NewWhy(old, Real(2, sector: 4096), true)));
        Assert.Equal("It is write-protected: unlock it first.", Assert.Single(EffigiDisk.NewWhy(old, Real(2, readOnly: true), true)));
        Assert.Contains("This is the From disk.", EffigiDisk.NewWhy(old, old, true));
        Assert.Contains("This is the From disk.", EffigiDisk.NewWhy(old, Real(2, serial: "SERIAL0001"), true));
        Assert.Contains("This is the disk the running Windows started from.", EffigiDisk.NewWhy(old, Real(2, boot: true), true));
    }

    [Fact]
    public void A_twin_without_a_serial_is_told_by_its_unique_id()
    {
        IReadOnlyList<EffigiPart> parts = [new(1, MiB, 100 * MiB, "data")];
        Assert.DoesNotContain("This is the From disk.", EffigiDisk.NewWhy(Real(1, unique: "AAA", parts: parts), Real(2, unique: "BBB", parts: parts), true));
        Assert.Contains("This is the From disk.", EffigiDisk.NewWhy(Real(1, unique: "AAA", parts: parts), Real(2, unique: "AAA", parts: parts), true));
    }

    [Fact]
    public void Nothing_opens_a_disk_for_writing_that_was_refused()
    {
        Assert.Contains("Outside IanitorPE", Assert.Throws<EffigiException>(() => EffigiMedium.Open(Real(99), true)).Message);
        Assert.Contains("running Windows", Assert.Throws<EffigiException>(() => EffigiMedium.Open(Real(99, bus: "File Backed Virtual", boot: true), true)).Message);
        Assert.Contains("stick", Assert.Throws<EffigiException>(() => EffigiMedium.Open(Real(99, bus: "File Backed Virtual") with { Refuse = [Words.Why("stick")] }, true)).Message);
        var f = Write("from.img", new byte[MiB]);
        Assert.Throws<EffigiException>(() => EffigiMedium.Open(EffigiImages.Source(f).Disk!, true));
        using var m = EffigiMedium.Open(EffigiImages.Source(f).Disk!, false);
        Assert.Throws<EffigiException>(() => m.Write(0, new byte[512], 512));
        Assert.Throws<EffigiException>(() => m.Read(MiB, new byte[512], 512));
    }

    [Fact]
    public void Going_on_takes_the_To_disk_with_the_copied_table_on_it()
    {
        IReadOnlyList<EffigiPart> from = [new(1, MiB, 100 * MiB, "data")], other = [new(1, MiB, 999, "data")];
        var old = Real(1, 80L << 30, parts: from);
        var picked = Real(2, 100L << 30).Identity;
        Assert.True(Real(2, 100L << 30).IsPicked(picked, old, false));
        Assert.True(Real(2, 100L << 30, parts: from).IsPicked(picked, old, true));
        Assert.False(Real(2, 100L << 30, parts: from).IsPicked(picked, old, false));
        Assert.False(Real(2, 100L << 30, parts: other).IsPicked(picked, old, true));
        Assert.False(Real(2, 200L << 30, parts: from).IsPicked(picked, old, true));
        Assert.False(Real(2, 100L << 30, parts: from).IsPicked("serial:ABCDEF99", old, true));
    }

    [Fact]
    public void The_job_refuses_what_the_window_would()
    {
        var s = Two();
        var ask = Ask(s);
        Assert.StartsWith("failed: Too small", Run(new EffigiJob(s, ask with { Old = ask.New!, New = ask.Old })));
        Assert.StartsWith("failed: No folder was set for Effigi's progress and logs", Run(new EffigiJob(s, ask with { Root = "" })));
        Assert.StartsWith("failed: Disk 2 is not the To disk that was picked.", Run(new EffigiJob(s, ask with { New = ask.New! with { Disk = ask.New!.Disk with { Serial = "OTHER12345" } } })));
        Assert.StartsWith("failed: Disk 1 is not the From disk that was picked.", Run(new EffigiJob(s, ask with { Old = ask.Old with { Disk = ask.Old.Disk with { Serial = "OTHER12345" } } })));
        Assert.StartsWith("failed: The From disk or the To disk is no longer there.", Run(new EffigiJob(s, ask with { New = ask.New! with { Disk = ask.New!.Disk with { Number = 9 } } })));
        Assert.StartsWith("failed: The copy tool and Windows do not see the same data on disk 1", Run(new EffigiJob(s, ask) { Open = (d, w) => EffigiMedium.Open(d.Number == 1 ? EffigiDisk.All(s)[1] with { Disk = d.Disk } : d, w) }));
        Only(0xEE, Image("new.img"));
    }

    [Fact]
    public void A_stick_or_an_empty_reader_is_refused()
    {
        Write("a.img", new byte[2 * MiB]);
        var s = Storage(new { Number = 1, Name = "Stick", Serial = "AAAAAA11", DiskImage = "a.img", Size = 2 * MiB, Stick = true }, new { Number = 2, Name = "Reader", Size = 0 });
        Assert.Equal(["This is the IanitorPE stick."], EffigiDisk.All(s)[0].Refuse);
        Assert.Equal(["There is no card or disk in this drive."], EffigiDisk.All(s)[1].Refuse);
    }

    // ---- the copy

    [Fact]
    public void Disk_to_disk()
    {
        var s = Two();
        var before = Image("old.img");
        var job = new EffigiJob(s, Ask(s));
        Assert.StartsWith("done: ", Run(job));
        Same(before, Image("old.img"));
        var (o, n) = (before, Image("new.img"));

        Same(o.AsSpan(0, 440), n.AsSpan(0, 440));
        Same(o.AsSpan((int)EfiAt, (int)EfiSize), n.AsSpan((int)EfiAt, (int)EfiSize));
        foreach (var r in job.Plan!.Areas[1].Runs) Same(o.AsSpan((int)r.Start, (int)r.Length), n.AsSpan((int)r.Start, (int)r.Length));
        // Free space: the From disk has 0xAA there, the To disk keeps what it had.
        Assert.Equal(0xAA, o[WinAt + 2000 * Cluster]);
        Assert.Equal(0xEE, n[WinAt + 2000 * Cluster]);

        var (a, b) = (EffigiDisk.All(s)[0].Table, EffigiDisk.All(s)[1].Table);
        Assert.NotEqual(a.DiskGuid, b.DiskGuid);
        Assert.Equal(a.Parts.Take(3).Select(p => (p.Index, p.Offset, p.Size)), b.Parts.Take(3).Select(p => (p.Index, p.Offset, p.Size)));
        var rec = b.Parts[3];
        Assert.Equal(job.Plan.Move!.To, rec.Offset);
        Assert.Equal(("Windows RE", EffigiTable.Recovery, a.Parts[3].Attributes, RecSize), (rec.Name, rec.TypeGuid, rec.Attributes, rec.Size));
        Same(o.AsSpan((int)RecAt, (int)RecSize), n.AsSpan((int)rec.Offset, (int)RecSize));
        using (var m = EffigiMedium.Open(EffigiDisk.All(s)[1], false)) Assert.Empty(EffigiTableWriter.Problems(m, Ss));
        Assert.Equal(["New disk ID", "Recovery partition moved to the end of the disk", "Partition table check", "Disk switched on", "Windows partition made bigger", "Start files written", "Damaged files"], job.Steps.Select(x => x.Step));
        Assert.All(job.Steps, x => Assert.True(x.Ok, x.Message));

        // Both tables were saved first: the To disk's own as it was before the copy.
        var saved = Directory.GetDirectories(Path.Combine(job.Folder, "tables"));
        Assert.Equal(2, saved.Length);
        var mine = saved.Single(x => File.Exists(Path.Combine(x, "effigi-new.txt")));
        Only(0xEE, File.ReadAllBytes(Path.Combine(mine, "head.bin")));
    }

    [Fact]
    public void The_same_pair_goes_on_in_its_folder_and_Start_fresh_makes_a_new_one()
    {
        var s = Two();
        var ask = Ask(s);
        Run(new EffigiJob(s, ask));
        var reads = 0L;
        var again = new EffigiJob(s, ask) { Open = (d, w) => d.Number == 2 && w ? new Pretend(EffigiMedium.Open(d, w), null, (_, n) => reads += n) : EffigiMedium.Open(d, w) };
        Assert.StartsWith("done: ", Run(again));
        Assert.True(reads < MiB, "only the tables are written again");
        Assert.Single(Directory.GetDirectories(ask.Root));
        Assert.Contains("going on in this folder", File.ReadAllText(again.LogFile));
        var info = EffigiFolder.About(again.Folder)!;
        Assert.True(info is { Done: true, Pct: 100, EveryByte: false });
        Assert.Equal("", EffigiFolder.Find(ask.Root, again.Old, again.To, true));
        Assert.StartsWith("done: ", Run(new EffigiJob(s, ask with { Fresh = true })));
        Assert.Equal(2, Directory.GetDirectories(ask.Root).Length);
    }

    [Theory]
    [InlineData("A", "B", true)]
    [InlineData("A", "C", false)]
    [InlineData("C", "B", false)]
    [InlineData("A", "", false)]
    public void Without_serials_only_the_same_two_disks_go_on(string from, string to, bool found)
    {
        var root = Path.Combine(dir, "copies");
        var folder = EffigiFolder.Make(root, Real(1, unique: "A"), Real(2, unique: "B"), true);
        Assert.Equal(found ? folder : "", EffigiFolder.Find(root, Real(1, unique: from), Real(2, unique: to), true));
    }

    [Fact]
    public void A_stopped_copy_goes_on_from_its_map()
    {
        var s = Two();
        using var stop = new CancellationTokenSource();
        long written = 0;
        var first = new EffigiJob(s, Ask(s)) { Open = Pretend.To((_, n) => { if ((written += n) > 2 * MiB) stop.Cancel(); }) };
        Assert.StartsWith("stopped: Stopped. What was copied is kept.", Run(first, stop.Token));
        var map = EffigiMap.Load(Path.Combine(first.Folder, "copy.map"), OldSize);
        var kept = EffigiRun.Sum(map.Runs("+"));
        Assert.InRange(kept, 1, first.Plan!.DomainBytes - 1);
        Assert.Equal(written, kept);

        // What the map calls copied is not read again for the copy.
        var have = map.Runs("+");
        var copying = false;
        var second = new EffigiJob(s, Ask(s)) { Open = (d, w) => { if (w) copying = true; return d.Number == 1 && !w ? new Pretend(EffigiMedium.Open(d, w), (at, n) => { if (copying && n >= 65536) Assert.Empty(EffigiRun.Common(have, [new(at, at + n)])); }) : EffigiMedium.Open(d, w); } };
        Assert.StartsWith("done: ", Run(second));
        Assert.Equal(first.Folder, second.Folder);
        Assert.Equal(first.Plan.DomainBytes, second.Progress.Rescued);
        Same(Image("old.img").AsSpan((int)EfiAt, (int)EfiSize), Image("new.img").AsSpan((int)EfiAt, (int)EfiSize));
    }

    [Fact]
    public void Bad_sectors_are_skipped_marked_and_filled_with_zeros_and_their_file_is_named()
    {
        var s = Two();
        var at = WinAt + 1010 * Cluster;
        (long Start, long End)[] bad = [(at, at + 3 * Ss), (at + 100 * Ss, at + 101 * Ss)];
        var tries = 0;
        var read = Bad(bad);
        var job = new EffigiJob(s, Ask(s)) { Open = Pretend.From((p, n) => { if (p == at && n == Ss) tries++; read(p, n); }) };
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(4 * Ss, job.Progress.Bad);
        Assert.Equal(0, job.Progress.Todo);
        var map = EffigiMap.Load(Path.Combine(job.Folder, "copy.map"), OldSize);
        Assert.Equal(bad.Select(b => new EffigiRun(b.Start, b.End)), map.Runs("-"));
        Assert.Empty(map.Runs("/*"));
        Assert.Equal(4, tries);

        var (o, n) = (Image("old.img"), Image("new.img"));
        foreach (var (start, end) in bad) Only(0, n[(int)start..(int)end]);
        foreach (var r in map.Runs("+").Where(r => r.Start >= WinAt && r.End <= WinAt + WinSize)) Same(o.AsSpan((int)r.Start, (int)r.Length), n.AsSpan((int)r.Start, (int)r.Length));
        var said = File.ReadAllLines(Path.Combine(job.Folder, "unreadable-files.txt"));
        Assert.Equal(["Partition 3 (Data, NTFS): 2 KB could not be read.", "    /papers/big.bin"], said);
        Assert.Contains(job.Steps, x => x is { Step: "Unreadable spots filled", Ok: true });
        Assert.Contains(job.Steps, x => x is { Step: "Damaged files", Message: "1 file (list in unreadable-files.txt)" });

        // The disk reads them after all: Go on takes them.
        var next = new EffigiJob(s, Ask(s));
        Assert.StartsWith("done: ", Run(next));
        Assert.Equal(0, next.Progress.Bad);
        Same(o.AsSpan((int)at, 101 * Ss), Image("new.img").AsSpan((int)at, 101 * Ss));
    }

    [Fact]
    public void A_wide_bad_place_is_jumped_over_first_and_tried_later()
    {
        var size = 32L * MiB;
        var (a, b) = (Write("a.bin", RandomNumberGenerator.GetBytes((int)size)), Write("b.bin", new byte[size]));
        var (from, to) = (EffigiImages.Source(Rename(a)).Disk!, EffigiImages.Stub(EffigiImages.Source(Rename(b)).Disk!, Path.ChangeExtension(b, ".img")));
        var order = new List<(long At, int N)>();
        var wrong = Bad((8 * MiB, 9 * MiB));
        using var x = new Pretend(EffigiMedium.Open(from, false), (at, n) => { order.Add((at, n)); wrong(at, n); });
        using var y = EffigiMedium.Open(to, true);
        var map = new EffigiMap(size);
        var area = new EffigiArea("All", "whole", 0, 0, size, 0, "");
        var copier = new EffigiCopier(x, y, map, area.Runs, Ss);
        copier.Fast(area, default);
        Assert.Equal(size - MiB, copier.Progress(area).Rescued);
        Assert.Equal(0, copier.Progress(area).Todo);
        // Far fewer reads than the 2048 bad sectors, and the good end of the disk comes before the bad place is split.
        Assert.InRange(order.Count(r => r.At < 9 * MiB && r.At + r.N > 8 * MiB), 1, 100);
        Assert.True(order.FindIndex(r => r.At + r.N == size) < order.FindIndex(r => r.N == Ss));
        copier.Retry(area, default);
        Assert.Equal([new EffigiRun(8 * MiB, 9 * MiB)], map.Runs("-"));
        string Rename(string f) { File.Move(f, Path.ChangeExtension(f, ".img")); return Path.ChangeExtension(f, ".img"); }
    }

    [Fact]
    public void A_disk_that_stops_answering_is_left_alone()
    {
        var s = Two();
        using var hang = new ManualResetEventSlim();
        var job = new EffigiJob(s, Ask(s)) { Timeout = TimeSpan.FromMilliseconds(300), Open = Pretend.FromLater((at, _) => { if (at >= WinAt + 1000 * Cluster) hang.Wait(); }) };
        Assert.Equal("quiet: The From disk stopped answering. Let it cool, then press Go on: the copy goes on from where it stopped.", Run(job));
        hang.Set();
        Assert.True(EffigiMap.Load(Path.Combine(job.Folder, "copy.map"), OldSize).Runs("+").Count > 0);
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s))));
    }

    [Fact]
    public void A_disk_that_is_pulled_out_is_not_called_unreadable()
    {
        var s = Two();
        var job = new EffigiJob(s, Ask(s)) { Open = Pretend.FromLater((at, _) => { if (at >= WinAt + 1000 * Cluster) throw new IOException("gone", unchecked((int)0x8007048F)); }) };
        Assert.StartsWith("quiet: ", Run(job));
        Assert.Empty(EffigiMap.Load(Path.Combine(job.Folder, "copy.map"), OldSize).Runs("-/*"));
    }

    [Fact]
    public void A_To_disk_that_cannot_be_written_ends_the_copy()
    {
        var s = Two();
        var job = new EffigiJob(s, Ask(s)) { Open = Pretend.To((at, _) => { if (at >= WinAt) throw new IOException("write fault"); }) };
        Assert.Equal("failed: The copy stopped with an error on Partition 3 (Data, NTFS). Open the log for the details, then pick the same two disks again to go on.", Run(job));
        Assert.Empty(job.Steps);
        Assert.Contains("write fault", File.ReadAllText(job.LogFile));
    }

    [Fact]
    public void An_MBR_disk_gets_a_new_signature_and_nothing_else()
    {
        Write("old.img", MbrDisk());
        Write("new.img", new byte[20 * MiB]);
        var s = Storage(new { Number = 1, Name = "Old MBR", DiskImage = "old.img", Size = 1 }, new { Number = 2, Name = "New MBR", DiskImage = "new.img", Size = 1 });
        Assert.StartsWith("done: ", Run(new EffigiJob(s, Ask(s))));
        var (o, n) = (Image("old.img"), Image("new.img"));
        Same(o.AsSpan(0, 440), n.AsSpan(0, 440));
        Same(o.AsSpan(444, 68), n.AsSpan(444, 68));
        var sig = BinaryPrimitives.ReadUInt32LittleEndian(n.AsSpan(440));
        Assert.True(sig is not (0 or 0x12345678));
        Same(o.AsSpan(MiB + 1000 * Cluster, 100 * Cluster), n.AsSpan(MiB + 1000 * Cluster, 100 * Cluster));
    }

    [Fact]
    public void Every_byte_is_copied_hashed_compared_and_reported()
    {
        var s = Two();
        var job = new EffigiJob(s, Ask(s) with { EveryByte = true, Verify = true, Notes = "Case 7\nby me" });
        Assert.StartsWith("done: ", Run(job));
        var (o, n) = (Image("old.img"), Image("new.img"));
        Same(o, n[..(int)OldSize]);
        Only(0xEE, n[(int)OldSize..]);
        var report = File.ReadAllText(job.ReportFile);
        Assert.Contains("SHA-256: " + Convert.ToHexString(SHA256.HashData(o)), report);
        Assert.Contains("done: the From disk was read a second time and gives the same SHA-256", report);
        Assert.Contains("  Case 7\r\n  by me\r\n", report);
        Assert.Contains("Hidden space was NOT checked", report);
        Assert.Equal(["Hashes of the copy", "Second read of the From disk", "Copy kept exactly", "Unread areas", "Damaged files"], job.Steps.Select(x => x.Step));
        Assert.Empty(Directory.GetFiles(job.Folder, "bitmap*"));
    }

    [Fact]
    public void An_every_byte_copy_with_bad_sectors_says_so_and_is_not_read_twice()
    {
        var s = Two();
        var job = new EffigiJob(s, Ask(s) with { EveryByte = true, Verify = true }) { Open = Pretend.From(Bad((20 * MiB, 20 * MiB + Ss))) };
        Assert.StartsWith("done: ", Run(job));
        Assert.Contains("a disk that fails is never read twice", File.ReadAllText(job.ReportFile));
        Assert.Contains($"{20 * MiB} to {20 * MiB + Ss}", File.ReadAllText(Path.Combine(job.Folder, "unreadable-areas.txt")));
        Assert.Contains("they hold zeros", File.ReadAllText(Path.Combine(job.Folder, "unreadable-areas.txt")));
    }

    // ---- the map

    [Fact]
    public void The_map_is_ddrescues_own()
    {
        var map = new EffigiMap(0x100000);
        map.Set(0, 0x1000, '+');
        map.Set(0x1000, 0x1200, '-');
        map.Set(0x1200, 0x2000, '/');
        map.Set(0x1800, 0x9000, '+');
        var f = Path.Combine(dir, "x.map");
        map.Save(f);
        var lines = File.ReadAllLines(f).Where(l => l[0] != '#').ToList();
        Assert.Equal(["0x00000000     ?               1", "0x00000000  0x00001000  +", "0x00001000  0x00000200  -", "0x00001200  0x00000600  /", "0x00001800  0x00007800  +", "0x00009000  0x000F7000  ?"], lines);
        Assert.Equal(map.Blocks(), EffigiMap.Load(f, 0x100000).Blocks());

        // One that ddrescue itself has made.
        File.WriteAllText(f, "# Mapfile. Created by GNU ddrescue version 1.28\n# Command line: ddrescue\n0x00010000     *               1\n0x00000000  0x00008000  +\n0x00008000  0x00008000  *\n0x00010000  0x000F0000  ?\n");
        Assert.Equal([new EffigiRun(0x8000, 0x10000)], EffigiMap.Load(f, 0x100000).Runs("*"));
        File.WriteAllText(f, "0x0 ? 1\n0x0 0xFFFFFFFFF +\n");
        Assert.Contains("Press Start fresh", Assert.Throws<EffigiException>(() => EffigiMap.Load(f, 0x100000)).Message);
        File.WriteAllText(f, "0x0 ? 1\nrubbish\n");
        Assert.Throws<EffigiException>(() => EffigiMap.Load(f, 0x100000));
    }

    [Fact]
    public void The_map_stays_whole_whatever_is_set()
    {
        var map = new EffigiMap(1000);
        var plain = new char[1000];
        Array.Fill(plain, '?');
        var rnd = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var (at, n, c) = (rnd.Next(1000), rnd.Next(1, 60), "+-/*?"[rnd.Next(5)]);
            map.Set(at, at + n, c);
            for (var k = at; k < Math.Min(1000, at + n); k++) plain[k] = c;
        }
        var blocks = map.Blocks();
        Assert.Equal(new string(plain), string.Concat(blocks.Select(b => new string(b.State, (int)(b.End - b.Start)))));
        for (var i = 1; i < blocks.Count; i++) Assert.True(blocks[i].Start == blocks[i - 1].End && blocks[i].State != blocks[i - 1].State);
    }

    // ---- the GPT

    [Fact]
    public void A_GPT_that_is_wrong_is_found_out()
    {
        var f = Write("gpt.img", GptDisk());
        IReadOnlyList<string> Look(Action<byte[]> change)
        {
            var b = File.ReadAllBytes(f);
            change(b);
            Write("bad.img", b);
            using var m = EffigiMedium.Open(EffigiImages.Source(Path.Combine(dir, "bad.img")).Disk!, false);
            return EffigiTableWriter.Problems(m, Ss);
        }
        Assert.Empty(Look(_ => { }));
        Assert.Equal(["no protective MBR"], Look(b => b[450] = 0));
        Assert.Equal(["main table: entries checksum wrong"], Look(b => b[2 * Ss + 40]++));
        Assert.Equal(["spare table: no header"], Look(b => b[^Ss] = 0));
        Assert.Contains("main table: header checksum wrong", Look(b => b[Ss + 56]++));
        Assert.Contains("the spare table is not at the end of the disk", Look(b => { Put64(b, Ss + 32, 99); Put32(b, Ss + 16, 0); Put32(b, Ss + 16, PartBackup.Crc(b.AsSpan(Ss, 92))); }));
        Assert.Contains("partitions 1 and 2 overlap", Look(b =>
        {
            Put64(b, 2 * Ss + 40, 4 * MiB / Ss - 5);
            var e = PartBackup.Crc(b.AsSpan(2 * Ss, 128 * 128));
            Put32(b, Ss + 88, e); Put32(b, Ss + 16, 0); Put32(b, Ss + 16, PartBackup.Crc(b.AsSpan(Ss, 92)));
        }));
    }

    [Fact]
    public void A_partition_that_would_run_into_the_spare_table_is_not_written()
    {
        var old = EffigiImages.Source(Write("old.img", GptDisk())).Disk!;
        var f = Write("to.img", new byte[OldSize - 2 * MiB]);
        using (var m = EffigiMedium.Open(EffigiImages.Stub(EffigiImages.Source(f).Disk!, f), true))
            Assert.Throws<EffigiException>(() => EffigiTableWriter.NewGpt(m, old.Table, Ss, null));
        Only(0, Image("to.img"));
    }

    // ---- image files

    private static IReadOnlyList<EffigiVolume> Volume(string root, string fs = "NTFS", long free = 1L << 40, params int[] disks) => [new("E", root, "Backup", fs, 2L << 40, free, disks, false, false)];

    [Theory]
    [InlineData("img")]
    [InlineData("vhd")]
    public void To_an_image_file_and_back_to_a_disk(string format)
    {
        var s = Two();
        var volumes = Volume(dir);
        var file = EffigiImages.PathOn(volumes[0], EffigiDisk.All(s)[0], format, new(2026, 12, 10));
        Assert.Equal(Path.Combine(dir, "Effigi images", "2026-12-10 Old Disk WD10 123456." + format), file);
        var make = new EffigiJob(s, Ask(s) with { New = null, NewImage = file, Volumes = () => volumes });
        Assert.StartsWith("done: ", Run(make));
        Assert.Equal(OldSize + (format == "vhd" ? Ss : 0), new FileInfo(file).Length);
        Assert.Equal(["Partition table check", "Image file", "Damaged files"], make.Steps.Select(x => x.Step));
        Assert.Equal(format == "img", File.GetAttributes(file).HasFlag(FileAttributes.SparseFile));
        // The same one is not made twice, and the next gets a number.
        Assert.StartsWith("failed: A different file is already there", Run(new EffigiJob(s, Ask(s) with { New = null, NewImage = file, Volumes = () => volumes, Fresh = true })));
        Assert.EndsWith(" (2)." + format, EffigiImages.PathOn(volumes[0], EffigiDisk.All(s)[0], format, new(2026, 12, 10)));

        var (source, why) = EffigiImages.Source(file);
        Assert.True(source is not null, why);
        Assert.Equal((OldSize, "GPT", 4), (source.Size, source.Style, source.Parts.Count));
        Assert.Equal(file, Assert.Single(EffigiImages.Find(volumes)).Path);
        var image = File.ReadAllBytes(file);
        var back = new EffigiJob(s, Ask(s) with { Old = source });
        Assert.StartsWith("done: ", Run(back));
        Same(image, File.ReadAllBytes(file));
        var (o, n) = (Image("old.img"), Image("new.img"));
        Same(o.AsSpan((int)EfiAt, (int)EfiSize), n.AsSpan((int)EfiAt, (int)EfiSize));
        Same(o.AsSpan((int)(WinAt + 1000 * Cluster), 100 * Cluster), n.AsSpan((int)(WinAt + 1000 * Cluster), 100 * Cluster));
        Same(o.AsSpan((int)RecAt, (int)RecSize), n.AsSpan((int)back.Plan!.Move!.To, (int)RecSize));
    }

    [Theory]
    [InlineData("img")]
    [InlineData("vhd")]
    public void An_image_is_read_back_when_asked_also_after_a_stop(string format)
    {
        var s = Two();
        var volumes = Volume(dir);
        var ask = Ask(s) with { New = null, NewImage = Path.Combine(dir, "made." + format), Volumes = () => volumes, Verify = true };
        EffigiStep Step(EffigiJob j) => j.Steps.Single(x => x.Step == "Copy read back");

        // Stopped on the way: the first part's checksums are kept.
        using var stop = new CancellationTokenSource();
        var first = new EffigiJob(s, ask) { Open = Pretend.FromLater((at, _) => { if (at >= WinAt) stop.Cancel(); }) };
        Assert.StartsWith("stopped: ", Run(first, stop.Token));
        var second = new EffigiJob(s, ask);
        Assert.StartsWith("done: ", Run(second));
        Assert.Equal(first.Folder, second.Folder);
        Assert.EndsWith("the same as what was read from the From disk", Step(second).Message);
        Assert.StartsWith(Words.Size(second.Progress.Rescued), Step(second).Message);

        // A byte of the first part that did not land.
        using (var f = File.OpenHandle(ask.NewImage, FileMode.Open, FileAccess.ReadWrite)) RandomAccess.Write(f, [0x77], EfiAt + 5000);
        var third = new EffigiJob(s, ask);
        Assert.Contains("these steps failed: Copy read back", Run(third));
        Assert.Contains("DIFFERENT", Step(third).Message);

        // Not asked for, and so said.
        var plain = new EffigiJob(s, ask with { Verify = false, NewImage = Path.Combine(dir, "plain." + format) });
        Assert.StartsWith("done: ", Run(plain));
        Assert.Contains("not read back and compared", plain.Steps.Single(x => x.Step == "Image file").Message);
    }

    [Fact]
    public void One_image_file_into_another()
    {
        var from = Write("from.img", GptDisk());
        var volumes = Volume(dir);
        var ask = new EffigiRequest { Old = EffigiImages.Source(from).Disk!, NewImage = Path.Combine(dir, "made.vhd"), Root = Path.Combine(dir, "copies"), Volumes = () => volumes };
        Assert.StartsWith("done: Converted into vhd and compared", Run(new EffigiJob(Storage(), ask)));
        var made = Image("made.vhd");
        Same(GptBytes(from), made[..^Ss]);
        Assert.Equal((true, "vhd", OldSize), (EffigiImages.About(ask.NewImage).Ok, EffigiImages.About(ask.NewImage).Format, EffigiImages.About(ask.NewImage).DiskSize));
        Assert.StartsWith("failed: A file with this name is already there.", Run(new EffigiJob(Storage(), ask)));
        Assert.StartsWith("failed: This is the From image file itself.", Run(new EffigiJob(Storage(), ask with { NewImage = from })));

        using var stop = new CancellationTokenSource();
        var half = Path.Combine(dir, "half.img");
        Assert.StartsWith("stopped: ", Run(new EffigiJob(Storage(), ask with { NewImage = half }) { Open = Pretend.To((_, _) => stop.Cancel()) }, stop.Token));
        Assert.False(File.Exists(half));
        static byte[] GptBytes(string f) => File.ReadAllBytes(f);
    }

    [Fact]
    public void A_VHD_that_is_damaged_or_of_another_kind_is_refused()
    {
        string Why(Action<byte[]> change)
        {
            var b = new byte[MiB + Ss];
            EffigiImages.VhdFooter(MiB).CopyTo(b, MiB);
            change(b);
            return EffigiImages.About(Write("x.vhd", b)).Message;
        }
        Assert.Equal("", Why(_ => { }));
        Assert.Contains("not finished or not a VHD", Why(b => b[MiB] = 0));
        Assert.Contains("checksum", Why(b => b[MiB + 100]++));
        Assert.Contains("growing .vhd", Why(b => { b[MiB + 63] = 3; b.AsSpan(MiB + 64, 4).Clear(); BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(MiB + 64), ~(uint)b.Skip(MiB).Sum(x => x)); }));
    }

    [Fact]
    public void Where_an_image_may_go()
    {
        var old = Real(1, 100L << 30);
        string Why(string name, IReadOnlyList<EffigiVolume> v, long need = 0) => string.Join(' ', EffigiImages.TargetWhy(old, name.Length > 0 ? Path.Combine(dir, name) : "", v, need));
        Assert.Equal("", Why("x.img", Volume(dir)));
        Assert.Equal("Type where the image file goes.", Why("", Volume(dir)));
        Assert.Equal("The file name must end in .vhdx, .vhd, .img, .qcow2, .vmdk, .vdi, .hdd, .E01, .Ex01, .aff4, .zst, .lz4 or .clonezilla.", Why("x.dd", Volume(dir)));
        Assert.Equal("Effigi cannot use this kind of image yet: that needs qemu-img.exe.", Why("x.vhdx", Volume(dir)));
        Assert.Equal("This folder is not on a volume Effigi can see. Pick one of the volumes.", Why("x.img", []));
        Assert.Equal("This volume is on the From disk.", Why("x.img", Volume(dir, disks: 1)));
        Assert.Contains("FAT32: a file there can be at most 4 GB.", Why("x.img", Volume(dir, "FAT32")));
        Assert.Equal("Too little room on E: (Backup): the image needs about 2.0 GB, 1.0 GB is free.", Why("x.img", Volume(dir, free: 1L << 30), 2L << 30));
        Assert.Equal("Too little room on E: (Backup): a .img file on exFAT takes the whole disk, 100.0 GB; 1.0 GB is free.", Why("x.img", Volume(dir, "exFAT", 1L << 30)));
        Write("x.img", [1]);
        Assert.Equal("A file with this name is already there. Change the name.", Why("x.img", Volume(dir)));
        Assert.Contains("512-byte sectors only", string.Join(' ', EffigiImages.TargetWhy(Real(1, sector: 4096), Path.Combine(dir, "y.vhd"), Volume(dir))));
    }

    [Fact]
    public void An_image_of_another_kind_says_what_it_needs()
    {
        Write("a.E01", new byte[MiB]);
        Write("b.tib", new byte[MiB]);
        Write("c.img", [0x28, 0xB5, 0x2F, 0xFD, .. new byte[MiB]]);
        Write("d.img", new byte[700]);
        Assert.Equal("Effigi cannot use E01 files yet: that needs ewfacquire.exe.", EffigiImages.About(Path.Combine(dir, "a.E01")).Message);
        Assert.StartsWith("This is an Acronis True Image backup (.tib).", EffigiImages.About(Path.Combine(dir, "b.tib")).Message);
        Assert.Contains("another kind (zstd: compressed raw image", EffigiImages.About(Path.Combine(dir, "c.img")).Message);
        Assert.Contains("whole sector", EffigiImages.About(Path.Combine(dir, "d.img")).Message);
    }

    // ---- a real disk's steps, with a storage that only writes down what it was told

    private sealed class Recorder(List<Disk> disks, List<string> did) : IStorage
    {
        public List<Disk> Disks => disks;
        public Func<int, Disk, Disk> After { get; set; } = (_, d) => d;
        public bool IsTest => false;
        public IReadOnlyList<Disk> Read() => disks;
        public string Signature() => "";
        public Disk? Again(int number) => disks.FirstOrDefault(d => d.Number == number);
        public IReadOnlyList<DiskHealth> Health() => [];
        public (long, long)? SupportedSize(int disk, int partition) => (0, 40L * MiB);
        private void Change(int number, string what, Func<Disk, Disk> change) { did.Add(what); var i = disks.FindIndex(d => d.Number == number); disks[i] = After(number, change(disks[i])); }
        public void Rescan() => did.Add("rescan");
        public void SetOffline(int disk, bool offline) => Change(disk, $"disk {disk} offline {offline}", d => d with { IsOffline = offline });
        public void SetReadOnly(int disk, bool readOnly) => Change(disk, $"disk {disk} read-only {readOnly}", d => d with { IsReadOnly = readOnly });
        public void Resize(int disk, int partition, long size) => Change(disk, $"disk {disk} partition {partition} to {size / MiB} MiB", d => d with { Partitions = d.Partitions.Select(p => p.Number == partition ? p with { Size = size } : p).ToList() });
        public void SetLetter(int disk, int partition, string oldLetter, string? letter) => Change(disk, $"disk {disk} partition {partition} letter {letter ?? "any"}", d => d);
        public void Initialise(int disk, bool gpt) => throw new InvalidOperationException();
        public void NewPartition(int disk, string label = "") => throw new InvalidOperationException();
        public void Format(int disk, int partition, string fileSystem, string label) => throw new InvalidOperationException();
        public void SetActive(int disk, int partition) => throw new InvalidOperationException();
        public void Delete(int disk, int partition) => throw new InvalidOperationException();
    }

    /// <summary>Two disks that count as real, over two files: nothing but those files can be opened.</summary>
    private (EffigiJob Job, Recorder Storage, List<string> Did) AsReal()
    {
        var (old, to) = (Write("old.img", GptDisk()), Write("new.img", new byte[NewSize]));
        var did = new List<string>();
        Disk D(int n, string file, long size, string bus) => new() { Number = n, Name = "Pretend " + n, Size = size, BusType = bus, Serial = "SERIAL000" + n, UniqueId = "EFFIGI-TEST-" + n, ImagePath = file, Partitions = [new() { Number = 1, Offset = EfiAt, Size = EfiSize, GptType = EffigiTable.Efi }, new() { Number = 3, Offset = WinAt, Size = WinSize, GptType = EffigiTable.Data, FileSystem = "NTFS" }] };
        var storage = new Recorder([D(901, old, OldSize, "SATA"), D(902, to, NewSize, "File Backed Virtual")], did);
        var ask = new EffigiRequest { Old = As(storage.Disks[0]), New = As(storage.Disks[1]), Root = Path.Combine(dir, "copies") };
        var job = new EffigiJob(storage, ask)
        {
            Settle = TimeSpan.Zero, Disks = () => storage.Disks.Select(As).ToList(), DeviceCheck = _ => (true, ""), Bcdboot = (_, _) => throw new InvalidOperationException(),
            Open = (d, w) => { did.Add($"open {d.Number} {(w ? "to write" : "to read")}"); return EffigiMedium.Open(AsFile(d), w); },
        };
        return (job, storage, did);
        EffigiDisk AsFile(EffigiDisk d) => new() { Disk = d.Disk, Target = d.Disk.ImagePath, IsFile = true };
        EffigiDisk As(Disk d) => AsFile(new() { Disk = d }).WithTable() with { IsFile = false, Target = "not a disk " + d.Number };
    }

    [Fact]
    public void A_real_To_disk_is_offline_while_it_is_written_and_the_From_disk_read_only()
    {
        var (job, _, did) = AsReal();
        Assert.StartsWith("failed: The data was copied", Run(job));
        Assert.Equal(["disk 901 read-only True", "open 901 to read", "disk 902 offline True", "open 902 to write", "open 902 to write", "open 902 to read", "rescan", "disk 902 offline False", "disk 902 partition 3 to 40 MiB", "disk 902 partition 3 letter any", "disk 901 read-only False"], did.Where(d => !d.StartsWith("open 902 to read ", StringComparison.Ordinal)));
        Assert.Equal([("Windows partition made bigger", "24 MB to 40 MB", true), ("Start files written", "failed (open the log for details)", false)], job.Steps.Where(x => x.Step.StartsWith("Windows", StringComparison.Ordinal) || x.Step.StartsWith("Start", StringComparison.Ordinal)).Select(x => (x.Step, x.Message, x.Ok)));
        Assert.Empty(InUse.Notes(new() { Number = 902, UniqueId = "EFFIGI-TEST-902" }, true));
    }

    [Theory]
    [InlineData("AAA", "BBB", true, "is not the disk that was picked")]
    [InlineData("", "", true, "cannot be told apart")]
    [InlineData("AAA", "BBB", false, "")]
    public void Going_on_never_copies_back_onto_the_From_disk(string fromId, string toId, bool swapped, string refusal)
    {
        // Twins without a serial, stopped halfway: the To disk has the From disk's table already.
        var (from, half) = (Write("from.img", GptDisk()), Write("half.img", GptDisk()));
        File.WriteAllBytes(half, [.. File.ReadAllBytes(half).Select((x, i) => i is >= (int)WinAt + MiB and < (int)WinAt + 2 * MiB ? (byte)0 : x)]);
        Disk D(int n, string file, string id) => new() { Number = n, Name = "Twin", Size = OldSize, BusType = "File Backed Virtual", UniqueId = id, ImagePath = file };
        EffigiDisk AsFile(EffigiDisk d) => new() { Disk = d.Disk, Target = d.Disk.ImagePath, IsFile = true };
        EffigiDisk As(Disk d) => AsFile(new() { Disk = d }).WithTable() with { IsFile = false, Target = "not a disk " + d.Number };
        var (old, to) = (As(D(901, from, fromId)), As(D(902, half, toId)));
        var root = Path.Combine(dir, "copies");
        EffigiFolder.Make(root, old, to, false);
        var before = File.ReadAllBytes(from);

        var storage = new Recorder(swapped ? [D(902, from, fromId), D(901, half, toId)] : [D(901, from, fromId), D(902, half, toId)], []);
        var written = new List<string>();
        var said = Run(new EffigiJob(storage, new() { Old = old, New = to, Root = root, GoingOn = true })
        {
            Settle = TimeSpan.Zero, Disks = () => storage.Disks.Select(As).ToList(), DeviceCheck = _ => (true, ""), Bcdboot = (_, _) => throw new InvalidOperationException(),
            Open = (d, w) => { if (w) written.Add(d.Disk.ImagePath); return EffigiMedium.Open(AsFile(d), w); },
        });
        Assert.Equal(before, File.ReadAllBytes(from));
        if (refusal.Length > 0) { Assert.Contains(refusal, said); Assert.Empty(written); }
        else { Assert.NotEmpty(written); Assert.All(written, x => Assert.Equal(half, x)); }
    }

    [Fact]
    public void Nothing_is_opened_for_writing_when_the_disk_changed_or_stays_in_use()
    {
        // Another disk came under that number, or Windows does not let go of it.
        var (job, storage, did) = AsReal();
        storage.After = (n, d) => n == 902 ? d with { UniqueId = "ANOTHER" } : d;
        Assert.StartsWith("failed: Disk 902 changed since it was picked", Run(job));
        Assert.DoesNotContain("open 902 to write", did);
        (job, storage, did) = AsReal();
        storage.After = (n, d) => n == 902 ? d with { IsOffline = false } : d;
        Assert.StartsWith("failed: Windows is still using the To disk (disk 902)", Run(job));
        Assert.DoesNotContain("open 902 to write", did);
        Assert.Contains("disk 901 read-only False", did);

        (job, storage, did) = AsReal();
        InUse.Set("footgun", storage.Disks[1], "wiping this disk", true, 4);
        try
        {
            var said = Run(job);
            Assert.StartsWith("failed: In use: Viper is wiping this disk", said);
            Assert.EndsWith("Nothing was done.", said);
            Assert.DoesNotContain("open 902 to write", did);
            Assert.DoesNotContain("disk 902 offline True", did);
        }
        finally { InUse.Clear("footgun", 902, 4); }
    }

    // ---- the boot list

    [Theory]
    [InlineData(true, @"EFI\Microsoft\Boot")]
    [InlineData(false, "Boot")]
    public void The_old_boot_list_is_moved_away_and_put_back(bool uefi, string where)
    {
        var (root, folder) = (Path.Combine(dir, "sys"), Path.Combine(dir, "copyf"));
        var boot = Directory.CreateDirectory(Path.Combine(root, where)).FullName;
        Directory.CreateDirectory(folder);
        foreach (var n in new[] { "BCD", "BCD.LOG", "BCD.LOG1", "bootmgfw.efi", "BCD-Template" }) File.WriteAllText(Path.Combine(boot, n), "x" + n);
        File.SetAttributes(Path.Combine(boot, "BCD"), FileAttributes.Hidden | FileAttributes.System);
        Assert.True(EffigiJob.MoveOldBcd(root, uefi, folder));
        Assert.Equal(["BCD-Template", "bootmgfw.efi"], Directory.GetFiles(boot).Select(f => Path.GetFileName(f)!).Order());
        Assert.Equal("xBCD", File.ReadAllText(Path.Combine(folder, "bcd-old", "BCD")));
        Assert.True(EffigiJob.RestoreOldBcd(root, uefi, folder));
        Assert.Equal("xBCD", File.ReadAllText(Path.Combine(boot, "BCD")));
        Assert.False(EffigiJob.MoveOldBcd(Path.Combine(dir, "none"), uefi, folder));
    }

    [Fact]
    public void Split_raw_image_is_read_restored_and_converted()
    {
        var raw = GptDisk();
        var chunk = raw.Length / 3 / Ss * Ss;
        var p1 = Write("disk.dd.001", raw[..chunk]);
        var p2 = Write("disk.dd.002", raw[chunk..(2 * chunk)]);
        Write("disk.dd.003", raw[(2 * chunk)..]);

        var (d, why) = EffigiImages.Source(p1);
        Assert.Equal("", why);
        Assert.NotNull(d);
        Assert.Equal(("001", raw.Length, "GPT", 4, false), (d!.ImageFormat, d.Size, d.Style, d.Parts.Count, d.WholeOnly));
        Assert.StartsWith("This is a later part of a split raw image (.002).", EffigiImages.Source(p2).Why);

        // Restoring .001 directly to a disk works without unpacking and uses NTFS used space.
        var to = Write("target.img", Enumerable.Repeat((byte)0xEE, (int)NewSize).ToArray());
        var s = Storage(new { Number = 1, Name = "To", Serial = "BBBB2222", DiskImage = "target.img", Size = NewSize });
        var job = new EffigiJob(s, new() { Old = d, New = EffigiDisk.All(s)[0], Root = Path.Combine(dir, "copies") });
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(0xEE, File.ReadAllBytes(to)[WinAt + 2000 * Cluster]);

        // Converting .001 to .img produces an exact byte-for-byte match.
        var outImg = Path.Combine(dir, "out.img");
        var conv = new EffigiJob(s, new() { Old = d, NewImage = outImg, Root = Path.Combine(dir, "copies2"), Volumes = () => [new("T", dir, "Test", "NTFS", 1L << 32, 1L << 32, [], false, false)] });
        Assert.StartsWith("done: ", Run(conv));
        Same(raw, File.ReadAllBytes(outImg));

        // A missing middle part is reported clearly.
        File.Delete(p2);
        Assert.StartsWith("A part of this split raw image is missing (disk.dd.002)", EffigiImages.Source(p1).Why);
    }

    [Fact]
    public void Macrium_X_image_explains_closed_format_by_extension_and_footer()
    {
        var fake = new byte[2048];
        "MACRIUM_FILE"u8.CopyTo(fake.AsSpan(fake.Length - 12));
        var byExt = Write("backup.mrimgx", new byte[2048]);
        var byFooter = Write("renamed.bin", fake);
        Assert.Contains("Macrium Reflect", EffigiImages.Source(byExt).Why);
        Assert.DoesNotContain("img_to_vhdx", EffigiImages.Source(byExt).Why);
        Assert.Contains("Macrium Reflect", EffigiImages.Source(byFooter).Why);
        Assert.DoesNotContain("img_to_vhdx", EffigiImages.Source(byFooter).Why);
    }

    [Fact]
    public void Raw_img_restore_uses_NTFS_used_space()
    {
        var raw = Write("from.img", GptDisk());
        var (d, why) = EffigiImages.Source(raw);
        Assert.Equal("", why);
        Assert.False(d!.WholeOnly);
        var to = Write("to.img", Enumerable.Repeat((byte)0xEE, (int)NewSize).ToArray());
        var s = Storage(new { Number = 1, Name = "To", Serial = "CCCC3333", DiskImage = "to.img", Size = NewSize });
        var job = new EffigiJob(s, new() { Old = d, New = EffigiDisk.All(s)[0], Root = Path.Combine(dir, "copies") });
        Assert.StartsWith("done: ", Run(job));
        Assert.Equal(0xEE, File.ReadAllBytes(to)[WinAt + 2000 * Cluster]);
    }

    private sealed class HangMedium : IEffigiMedium
    {
        public readonly ManualResetEventSlim Cancelled = new(false);
        public long Size => 64 * 1024;
        public void Read(long at, byte[] into, int count) { Cancelled.Wait(); throw new IOException("cancelled"); }
        public void Write(long at, byte[] from, int count) { }
        public void Flush() { }
        public void CancelPendingIo() => Cancelled.Set();
        public void Dispose() => Cancelled.Dispose();
    }

    private sealed class SplitProbeMedium(long size, long badSector) : IEffigiMedium
    {
        public int Reads;
        public long Size => size;
        public void Read(long at, byte[] into, int count)
        {
            Reads++;
            if (at <= badSector && at + count > badSector) throw new IOException("bad sector");
            into.AsSpan(0, count).Fill(0x5A);
        }
        public void Write(long at, byte[] from, int count) { }
        public void Flush() { }
        public void Dispose() { }
    }

    private sealed class NullMedium(long size) : IEffigiMedium
    {
        public long Size => size;
        public void Read(long at, byte[] into, int count) { }
        public void Write(long at, byte[] from, int count) { }
        public void Flush() { }
        public void Dispose() { }
    }

    [Fact]
    public void Copier_cancels_hung_io_on_timeout_and_splits_bad_zones_logarithmically()
    {
        using var hang = new HangMedium();
        using var sink = new NullMedium(hang.Size);
        var map = new EffigiMap(hang.Size);
        var area = new EffigiArea("Test", "whole", 0, 0, hang.Size, 0, "");
        var copier = new EffigiCopier(hang, sink, map, [new(0, hang.Size)], Ss) { Timeout = TimeSpan.FromMilliseconds(80) };
        Assert.Throws<EffigiQuietException>(() => copier.Fast(area, default));
        Assert.True(hang.Cancelled.IsSet);

        // 64 KiB (128 sectors) with 1 bad sector in the middle: binary split rescues 127 good sectors in ~15 reads instead of 128.
        using var probe = new SplitProbeMedium(64 * 1024, 64 * Ss);
        using var outSink = new NullMedium(probe.Size);
        var map2 = new EffigiMap(probe.Size);
        map2.Set(0, probe.Size, '/');
        var c2 = new EffigiCopier(probe, outSink, map2, [new(0, probe.Size)], Ss) { Retries = 0 };
        c2.Retry(new("Test", "whole", 0, 0, probe.Size, 0, ""), default);
        Assert.Equal(probe.Size - Ss, map2.Runs("+").Sum(r => r.Length));
        Assert.Equal([new EffigiRun(64 * Ss, 65 * Ss)], map2.Runs("-"));
        Assert.True(probe.Reads < 30, $"Expected logarithmic split (<30 reads), got {probe.Reads}");
    }

    [Fact]
    public void Ntfs_used_space_follows_attribute_list_for_bitmap()
    {
        // Build a minimal 1 MiB NTFS volume where $Bitmap (record 6) stores its $DATA in extension record 10 via $ATTRIBUTE_LIST (0x20).
        var raw = new byte[MiB];
        const int cs = 4096, rec = 1024, mftCluster = 4, bitmapCluster = 16;
        "NTFS    "u8.CopyTo(raw.AsSpan(3));
        BitConverter.GetBytes((ushort)Ss).CopyTo(raw, 11);
        raw[13] = cs / Ss;
        BitConverter.GetBytes((long)(raw.Length / Ss)).CopyTo(raw, 0x28);
        BitConverter.GetBytes((long)mftCluster).CopyTo(raw, 0x30);
        raw[0x40] = unchecked((byte)(sbyte)-10); // 1024-byte MFT records

        void StampRecord(int index, Action<byte[], int> writeAttrs, long baseRef = 0)
        {
            var r = new byte[rec];
            "FILE"u8.CopyTo(r);
            BitConverter.GetBytes((ushort)48).CopyTo(r, 4); // USA offset
            BitConverter.GetBytes((ushort)3).CopyTo(r, 6);  // USA count (1 + 2 sectors)
            BitConverter.GetBytes((ushort)56).CopyTo(r, 0x14); // first attr offset
            BitConverter.GetBytes((ushort)1).CopyTo(r, 22); // in use
            BitConverter.GetBytes(baseRef).CopyTo(r, 0x20);
            writeAttrs(r, 56);
            // Apply fixup sequence number (1)
            r[48] = 1; r[49] = 0;
            r[50] = r[510]; r[51] = r[511]; r[510] = 1; r[511] = 0;
            r[52] = r[1022]; r[53] = r[1023]; r[1022] = 1; r[1023] = 0;
            r.CopyTo(raw, mftCluster * cs + index * rec);
        }

        static int WriteNonResidentData(byte[] r, int at, long startCluster, long clusterCount, long size)
        {
            const int len = 72;
            BitConverter.GetBytes((uint)0x80).CopyTo(r, at);
            BitConverter.GetBytes(len).CopyTo(r, at + 4);
            r[at + 8] = 1; // non-resident
            BitConverter.GetBytes((ushort)64).CopyTo(r, at + 32); // data runs offset
            BitConverter.GetBytes(size).CopyTo(r, at + 48);
            r[at + 64] = 0x11; // 1 byte count, 1 byte offset
            r[at + 65] = (byte)clusterCount;
            r[at + 66] = (byte)startCluster;
            r[at + 67] = 0;
            return at + len;
        }

        // Record 0 ($MFT): covers 4 clusters (16 records) at mftCluster.
        StampRecord(0, (r, at) =>
        {
            at = WriteNonResidentData(r, at, mftCluster, 4, 16 * rec);
            BitConverter.GetBytes(uint.MaxValue).CopyTo(r, at);
        });

        // Record 6 ($Bitmap): resident $ATTRIBUTE_LIST (0x20) pointing to extension record 10.
        StampRecord(6, (r, at) =>
        {
            var entry = new byte[32];
            BitConverter.GetBytes((uint)0x80).CopyTo(entry, 0);
            BitConverter.GetBytes((ushort)32).CopyTo(entry, 4);
            BitConverter.GetBytes((long)10).CopyTo(entry, 16); // extension record 10
            const int attrLen = 24 + 32;
            BitConverter.GetBytes((uint)0x20).CopyTo(r, at);
            BitConverter.GetBytes(attrLen).CopyTo(r, at + 4);
            r[at + 8] = 0; // resident
            BitConverter.GetBytes(entry.Length).CopyTo(r, at + 16);
            BitConverter.GetBytes((ushort)24).CopyTo(r, at + 20);
            entry.CopyTo(r, at + 24);
            BitConverter.GetBytes(uint.MaxValue).CopyTo(r, at + attrLen);
        });

        // Record 10 (extension record for $Bitmap): non-resident $DATA at bitmapCluster.
        StampRecord(10, (r, at) =>
        {
            at = WriteNonResidentData(r, at, bitmapCluster, 1, 32);
            BitConverter.GetBytes(uint.MaxValue).CopyTo(r, at);
        }, baseRef: 6);

        // Mark only clusters 0..7 as used in $Bitmap.
        raw[bitmapCluster * cs] = 0xFF;

        var f = Write("attrlist.img", raw);
        using var m = EffigiMedium.Open(EffigiImages.Source(f).Disk!, false);
        var used = EffigiNtfs.UsedSpace(m, 0, raw.Length, Ss, Path.Combine(dir, "bmp.bin"));
        Assert.True(used.Ok, used.Message);
        Assert.Equal(8 * cs, used.Bytes);
    }

    [Fact]
    public void Hidden_space_report_formats_HPA_DCO_and_NVMe()
    {
        Assert.Contains("none found", EffigiJob.FormatHidden(new() { HpaSupported = true, DcoSupported = true, UserSectors = 1000, NativeSectors = 1000, DcoSectors = 1000 }, 512));
        Assert.Contains("no hidden-area feature", EffigiJob.FormatHidden(new() { UserSectors = 1000 }, 512));
        var hpa = EffigiJob.FormatHidden(new() { HpaSupported = true, UserSectors = 1000, NativeSectors = 3048 }, 512);
        Assert.Contains("FOUND hidden space", hpa);
        Assert.Contains("HPA", hpa);
        var both = EffigiJob.FormatHidden(new() { HpaSupported = true, DcoSupported = true, UserSectors = 1000, NativeSectors = 2000, DcoSectors = 4000 }, 512);
        Assert.Contains("HPA", both);
        Assert.Contains("DCO", both);
        var nvme = new EffigiDisk { Disk = new() { Number = 1, BusType = "NVMe", Size = 1L << 30 }, Target = @"\\.\PhysicalDrive1" };
        Assert.Contains("NVMe drive", EffigiJob.HiddenText(nvme));
    }

    [Fact]
    public void Vhdx_v2_create_params_support_512_and_4Kn_sectors()
    {
        var p512 = EffigiVhdx.BuildCreateParamsV2(10L << 30, 512);
        Assert.Equal(2u, BitConverter.ToUInt32(p512, 0));
        Assert.Equal(10UL << 30, BitConverter.ToUInt64(p512, 24));
        Assert.Equal(512u, BitConverter.ToUInt32(p512, 36));
        Assert.Equal(512u, BitConverter.ToUInt32(p512, 40));

        var p4k = EffigiVhdx.BuildCreateParamsV2(20L << 30, 4096);
        Assert.Equal(2u, BitConverter.ToUInt32(p4k, 0));
        Assert.Equal(20UL << 30, BitConverter.ToUInt64(p4k, 24));
        Assert.Equal(4096u, BitConverter.ToUInt32(p4k, 36));
        Assert.Equal(4096u, BitConverter.ToUInt32(p4k, 40));
    }

    [Fact]
    public void Ova_inspects_single_vmdk_and_rejects_empty_or_multi_disk()
    {
        string MakeOva(string name, params (string Entry, byte[] Data)[] entries)
        {
            var path = Path.Combine(dir, name);
            using var fs = File.Create(path);
            using var tar = new System.Formats.Tar.TarWriter(fs, System.Formats.Tar.TarEntryFormat.Ustar);
            foreach (var (e, data) in entries)
            {
                var item = new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, e) { DataStream = new MemoryStream(data) };
                tar.WriteEntry(item);
            }
            return path;
        }

        // Minimal KDMV sparse VMDK header reporting 2048 sectors (1 MiB).
        var kdmv = new byte[512];
        "KDMV"u8.CopyTo(kdmv);
        BitConverter.GetBytes(3u).CopyTo(kdmv, 4);
        BitConverter.GetBytes(2048L).CopyTo(kdmv, 12);

        var good = MakeOva("appliance.ova", ("vm.ovf", "<Envelope/>"u8.ToArray()), ("vm-disk1.vmdk", kdmv));
        var (info, why) = EffigiOva.Inspect(good);
        Assert.Equal("", why);
        Assert.NotNull(info);
        Assert.Equal(("vm-disk1.vmdk", 2048L * 512), (info!.VmdkName, info.DiskSize));

        var empty = MakeOva("empty.ova", ("vm.ovf", "<Envelope/>"u8.ToArray()));
        Assert.Contains("no virtual disk", EffigiOva.Inspect(empty).Why);

        var multi = MakeOva("multi.ova", ("d1.vmdk", kdmv), ("d2.vmdk", kdmv));
        Assert.Contains("more than one disk", EffigiOva.Inspect(multi).Why);
    }

    [Fact]
    public void Lz4_and_bzip2_compressed_raw_images_round_trip_and_convert()
    {
        var raw = GptDisk();
        var srcImg = Write("src.img", raw);
        var src = EffigiImages.Source(srcImg).Disk!;
        var vols = new[] { new EffigiVolume("T", dir, "Test", "NTFS", 1L << 32, 1L << 32, [], false, false) };

        // .img -> .img.lz4 -> .img
        var lz4 = Path.Combine(dir, "out.img.lz4");
        var toLz4 = new EffigiJob(Storage(), new() { Old = src, NewImage = lz4, Root = Path.Combine(dir, "c1"), Volumes = () => vols });
        Assert.StartsWith("done: ", Run(toLz4));
        Assert.Equal(raw.Length, EffigiTools.PackedSize(lz4, "lz4"));
        var (dLz4, whyLz4) = EffigiImages.Source(lz4);
        Assert.Equal("", whyLz4);
        Assert.Equal(("lz4", raw.Length, "GPT", 4), (dLz4!.ImageFormat, dLz4.Size, dLz4.Style, dLz4.Parts.Count));
        var backLz4 = Path.Combine(dir, "back-lz4.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), new() { Old = dLz4, NewImage = backLz4, Root = Path.Combine(dir, "c2"), Volumes = () => vols })));
        Same(raw, File.ReadAllBytes(backLz4));

        // Damaged later: a byte that is stored as it is unpacks without an error, so only the checksum can tell.
        var noise = new byte[1 << 20];
        new Random(5).NextBytes(noise);
        EffigiTools.PackLz4(s => s.Write(noise), noise.Length, lz4, "fast", default);
        Assert.Equal(noise.Length, EffigiTools.PackedSize(lz4, "lz4"));
        var packed = File.ReadAllBytes(lz4);
        // The middle is a block's length; 100 further on is data.
        foreach (var at in new[] { packed.Length / 2, packed.Length / 2 + 100 })
        {
            packed[at] ^= 1;
            File.WriteAllBytes(lz4, packed);
            Assert.ThrowsAny<IOException>(() => EffigiTools.PackedSize(lz4, "lz4"));
            packed[at] ^= 1;
        }

        // .img.bz2 -> .img
        var bz2 = Path.Combine(dir, "disk.img.bz2");
        using (var fs = File.Create(bz2))
        using (var bzs = new ICSharpCode.SharpZipLib.BZip2.BZip2OutputStream(fs)) bzs.Write(raw);
        var (dBz2, whyBz2) = EffigiImages.Source(bz2);
        Assert.Equal("", whyBz2);
        Assert.Equal(("bz2", raw.Length, "GPT", 4), (dBz2!.ImageFormat, dBz2.Size, dBz2.Style, dBz2.Parts.Count));
        var backBz2 = Path.Combine(dir, "back-bz2.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), new() { Old = dBz2, NewImage = backBz2, Root = Path.Combine(dir, "c3"), Volumes = () => vols })));
        Same(raw, File.ReadAllBytes(backBz2));
    }

    [Fact]
    public void Android_sparse_image_is_inspected_and_converted()
    {
        const int bs = 4096;
        // 4 blocks (16 KiB): block 0 RAW (0x11), block 1 FILL (0xAABBCCDD), block 2 DONT_CARE (zeros), block 3 FILL (zeros) + CRC32 chunk.
        var expected = new byte[4 * bs];
        expected.AsSpan(0, bs).Fill(0x11);
        for (var i = bs; i < 2 * bs; i += 4) new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }.CopyTo(expected, i);

        var simg = Path.Combine(dir, "system.simg");
        using (var fs = File.Create(simg))
        {
            var hdr = new byte[28];
            BitConverter.GetBytes(EffigiSimg.Magic).CopyTo(hdr, 0);
            BitConverter.GetBytes((ushort)1).CopyTo(hdr, 4);
            BitConverter.GetBytes((ushort)28).CopyTo(hdr, 8);
            BitConverter.GetBytes((ushort)12).CopyTo(hdr, 10);
            BitConverter.GetBytes((uint)bs).CopyTo(hdr, 12);
            BitConverter.GetBytes(4u).CopyTo(hdr, 16);
            BitConverter.GetBytes(5u).CopyTo(hdr, 20);
            fs.Write(hdr);

            void Chunk(ushort type, uint blocks, byte[] payload)
            {
                var c = new byte[12];
                BitConverter.GetBytes(type).CopyTo(c, 0);
                BitConverter.GetBytes(blocks).CopyTo(c, 4);
                BitConverter.GetBytes((uint)(12 + payload.Length)).CopyTo(c, 8);
                fs.Write(c);
                if (payload.Length > 0) fs.Write(payload);
            }
            Chunk(0xCAC1, 1, expected[..bs]);
            Chunk(0xCAC2, 1, [0xAA, 0xBB, 0xCC, 0xDD]);
            Chunk(0xCAC3, 1, []);
            Chunk(0xCAC2, 1, [0, 0, 0, 0]);
            Chunk(0xCAC4, 0, [0, 0, 0, 0]);
        }

        var (d, why) = EffigiImages.Source(simg);
        Assert.Equal("", why);
        Assert.Equal(("simg", expected.Length), (d!.ImageFormat, d.Size));
        var outImg = Path.Combine(dir, "from-simg.img");
        var vols = new[] { new EffigiVolume("T", dir, "Test", "NTFS", 1L << 32, 1L << 32, [], false, false) };
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), new() { Old = d, NewImage = outImg, Root = Path.Combine(dir, "cs"), Volumes = () => vols })));
        Same(expected, File.ReadAllBytes(outImg));
    }

    [Fact]
    public void Aff4_forensic_image_round_trips_verifies_hashes_and_detects_tampering()
    {
        var raw = GptDisk();
        var src = EffigiImages.Source(Write("aff4-src.img", raw)).Disk!;
        var vols = new[] { new EffigiVolume("T", dir, "Test", "NTFS", 1L << 32, 1L << 32, [], false, false) };
        var aff4 = Path.Combine(dir, "evidence.aff4");

        var make = new EffigiJob(Storage(), new()
        {
            Old = src, NewImage = aff4, Root = Path.Combine(dir, "ca1"), Volumes = () => vols,
            Ewf = new() { Compression = "fast", Case = "CASE-42", Evidence = "EV-1", Examiner = "Tester", Description = "Test disk" },
            Notes = "Unit test acquisition",
        });
        Assert.StartsWith("done: ", Run(make));

        var (info, why) = EffigiAff4.Inspect(aff4);
        Assert.Equal("", why);
        Assert.NotNull(info);
        Assert.Equal(raw.Length, info!.Size);
        Assert.Equal(System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)), info.Sha256);
        Assert.Equal(System.Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(raw)), info.Sha512);

        var (d, srcWhy) = EffigiImages.Source(aff4);
        Assert.Equal("", srcWhy);
        Assert.Equal(("aff4", raw.Length, "GPT", 4), (d!.ImageFormat, d.Size, d.Style, d.Parts.Count));

        var back = Path.Combine(dir, "from-aff4.img");
        Assert.StartsWith("done: ", Run(new EffigiJob(Storage(), new() { Old = d, NewImage = back, Root = Path.Combine(dir, "ca2"), Volumes = () => vols })));
        Same(raw, File.ReadAllBytes(back));

        // Corrupt the stored SHA-256 in information.turtle and verify EffigiAff4.Verify catches it.
        var tampered = Path.Combine(dir, "tampered.aff4");
        File.Copy(aff4, tampered);
        using (var zip = System.IO.Compression.ZipFile.Open(tampered, System.IO.Compression.ZipArchiveMode.Update))
        {
            var e = zip.GetEntry("information.turtle")!;
            string txt;
            using (var r = new StreamReader(e.Open())) txt = r.ReadToEnd();
            txt = txt.Replace(info.Sha256.ToLowerInvariant(), new string('0', 64), StringComparison.Ordinal);
            e.Delete();
            using var w = new StreamWriter(zip.CreateEntry("information.turtle").Open());
            w.Write(txt);
        }
        Assert.Throws<IOException>(() => EffigiAff4.Verify(tampered, _ => { }, default));
    }
}
