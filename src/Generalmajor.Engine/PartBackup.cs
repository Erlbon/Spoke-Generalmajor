using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>A saved partition table, in the same files as Ianitor's own: each can read the other's.</summary>
public sealed record TableBackup(string Folder, string Made, string Reason, string Style, string Model, string Serial, long Size, bool Restorable)
{
    /// <summary>'3 Dec 09:12  before "Delete partition 3"  GPT, 4 partitions'.</summary>
    public string Text
    {
        get
        {
            var s = DateTime.TryParse(Made, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture) : Made;
            if (Regex.Replace(Reason, @"^Disks:\s*", "") is { Length: > 0 } why) s += $"  before \"{why}\"";
            s += "  " + Style;
            var list = Path.Combine(Folder, "partitions.txt");
            if (File.Exists(list) && File.ReadLines(list).Count(l => l.StartsWith("partition ", StringComparison.Ordinal)) is var n) s += $", {n} partition" + (n == 1 ? "" : "s");
            return s;
        }
    }
}

/// <summary>Saves a disk's partition table, and puts a saved one back. Saving only reads the disk.</summary>
public static class PartBackup
{
    public sealed record Result(bool Ok, string Message, string Folder = "", string Style = "");

    public sealed class FileEntry { public string File { get; set; } = ""; public long DiskOffset { get; set; } public long Length { get; set; } public string Sha256 { get; set; } = ""; }

    public sealed class Area { public string File { get; set; } = ""; public long FileOffset { get; set; } public long DiskOffset { get; set; } public long Length { get; set; } }

    public sealed class DiskEntry
    {
        public int Number { get; set; }
        public string? Model { get; set; }
        public string? Serial { get; set; }
        public long Size { get; set; }
        public int SectorSize { get; set; }
        public string? WindowsStyle { get; set; }
        public string? Guid { get; set; }
        public string? Signature { get; set; }
        public bool IsDisk { get; set; }
    }

    public sealed class Info
    {
        public string? Tool { get; set; }
        public string? Made { get; set; }
        public string? Reason { get; set; }
        public DiskEntry Disk { get; set; } = new();
        public string? Style { get; set; }
        public bool Dynamic { get; set; }
        public List<FileEntry>? Files { get; set; }
        public List<Area>? Restore { get; set; }
        public List<string>? Notes { get; set; }
    }

    /// <summary>A disk, or a test's image file.</summary>
    public sealed record Target(string Path, Disk? Disk, long Size, int Sector)
    {
        public bool IsDisk => Disk is not null;
        public string Model => Disk?.Model ?? "image file " + System.IO.Path.GetFileName(Path);
        public string Serial => Disk?.Serial.Trim() ?? "";

        public static Target Of(Disk disk) => disk.ImagePath.Length > 0 ? Image(disk.ImagePath) : new(RawDisk.Name(disk.Number), disk, disk.Size, disk.SectorSize);

        public static Target Image(string path, int sector = 512) => new(System.IO.Path.GetFullPath(path), null, new FileInfo(path).Length, sector);

        internal Microsoft.Win32.SafeHandles.SafeFileHandle Open(bool write) => IsDisk ? write ? RawDisk.OpenWrite(Path) : RawDisk.OpenRead(Path)
            : File.OpenHandle(Path, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
    }

    private const int MiB = 1 << 20;
    private const string LogName = "ianitor-partbackup.log";
    private static readonly JsonSerializerOptions json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static byte[] Read(Microsoft.Win32.SafeHandles.SafeFileHandle h, long at, int count)
    {
        var b = new byte[count];
        var got = 0;
        while (got < count && RandomAccess.Read(h, b.AsSpan(got), at + got) is > 0 and var r) got += r;
        return got == count ? b : throw new IOException($"short read at {at}: {got} of {count} bytes");
    }

    private static readonly uint[] crcTable = Enumerable.Range(0, 256).Select(n => { var c = (uint)n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; return c; }).ToArray();

    internal static uint Crc(ReadOnlySpan<byte> b) => ~CrcRaw(b);

    /// <summary>Without the last step, so that it can go on with more bytes.</summary>
    internal static uint CrcRaw(ReadOnlySpan<byte> b, uint c = uint.MaxValue)
    {
        foreach (var x in b) c = crcTable[(c ^ x) & 255] ^ c >> 8;
        return c;
    }

    private sealed record Gpt(bool Ok, string Why, byte[] Header, long EntriesAt, long EntriesLength, int Rel);

    private static Gpt Check(byte[] buf, int at, long bufAt, int sector)
    {
        static Gpt No(string why) => new(false, why, [], 0, 0, 0);
        if (at < 0 || at + 92 > buf.Length) return No("header outside the saved area");
        if (!buf.AsSpan(at, 8).SequenceEqual("EFI PART"u8)) return No("no EFI PART signature");
        var size = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(at + 12));
        if (size < 92 || size > sector || at + size > buf.Length) return No($"header size {size} is not valid");
        var h = buf.AsSpan(at, (int)size).ToArray();
        var zeroed = h.ToArray();
        zeroed.AsSpan(16, 4).Clear();
        if (Crc(zeroed) != BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(16))) return No("header checksum wrong");
        var lba = BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(72));
        var bytes = (long)BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(80)) * BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(84));
        if (bytes is <= 0 or > MiB) return No($"entry array size {bytes} is not valid");
        if (lba > (ulong)(long.MaxValue / sector)) return No("entry array outside the saved area");
        var entries = (long)lba * sector;
        var length = (bytes + sector - 1) / sector * sector;
        var rel = entries - bufAt;
        if (rel < 0 || rel + length > buf.Length) return No("entry array outside the saved area");
        if (Crc(buf.AsSpan((int)rel, (int)bytes)) != BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(88))) return No("entry array checksum wrong");
        return new(true, "", h, entries, length, (int)rel);
    }

    /// <summary>A Windows dynamic disk keeps its layout elsewhere.</summary>
    private static bool Dynamic(byte[] buf, Gpt g)
    {
        var (n, size) = (BinaryPrimitives.ReadInt32LittleEndian(g.Header.AsSpan(80)), BinaryPrimitives.ReadInt32LittleEndian(g.Header.AsSpan(84)));
        for (var i = 0; i < n; i++)
            if (new Guid(buf.AsSpan(g.Rel + i * size, 16)).ToString() is "5808c8aa-7e8f-42e0-85d2-e1e90434cfb3" or "af9b60a0-1431-4f62-bc68-3311714a69ad") return true;
        return false;
    }

    /// <summary>Sector 0 is an MBR with partitions and no 0xEE: Windows goes by it, whatever an old GPT on the disk says.</summary>
    private static bool MbrInUse(byte[] head) => head[510] == 0x55 && head[511] == 0xAA && Enumerable.Range(0, 4).Select(e => head[450 + 16 * e]).ToList() is var types && !types.Contains(0xEE) && types.Exists(t => t != 0);

    /// <summary>The first folder that is not on this disk: a backup there could go with what it is a backup of. Empty when there is none.</summary>
    public static string FolderFor(Disk d, IEnumerable<string> folders) =>
        folders.FirstOrDefault(f => !d.Letters.Contains(f[..1], StringComparer.OrdinalIgnoreCase)) ?? "";

    public static Result Save(Target t, string outDir, string reason = "")
    {
        try
        {
            var ss = t.Sector;
            if (t.Size < 2 * ss) return new(false, "The disk is too small to hold a partition table.");
            var serial = Regex.Replace(t.Serial, "[^A-Za-z0-9_-]", "");
            if (serial.Length > 24) serial = serial[^24..];
            var name = $"{DateTime.Now:yyyyMMdd-HHmmss}-disk{t.Disk?.Number ?? -1}" + (serial.Length > 0 ? "-" + serial : "");
            var folder = Path.Combine(outDir, name);
            for (var i = 2; Directory.Exists(folder); i++) folder = Path.Combine(outDir, $"{name}-{i}");

            var (files, areas, notes) = (new List<FileEntry>(), new List<Area>(), new List<string>());
            var (style, dynamic) = ("RAW", false);
            using var h = t.Open(false);
            var head = Read(h, 0, (int)Math.Min(MiB, t.Size));
            var tailAt = t.Size - Math.Min(MiB, t.Size);
            var tail = Read(h, tailAt, (int)(t.Size - tailAt));
            Directory.CreateDirectory(folder);
            void Keep(string file, long at, byte[] bytes)
            {
                File.WriteAllBytes(Path.Combine(folder, file), bytes);
                files.Add(new() { File = file, DiskOffset = at, Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) });
            }
            Keep("head.bin", 0, head);
            Keep("tail.bin", tailAt, tail);

            var mbr = head[510] == 0x55 && head[511] == 0xAA;
            var types = Enumerable.Range(0, 4).Select(e => head[446 + 16 * e + 4]).ToList();
            var protective = mbr && types.Contains(0xEE);
            var first = Check(head, ss, 0, ss);
            var last = Check(tail, (int)(t.Size - ss - tailAt), tailAt, ss);
            var seen = protective || head.AsSpan(ss, 8).SequenceEqual("EFI PART"u8);
            void End() => areas.Add(new() { File = "tail.bin", FileOffset = last.EntriesAt - tailAt, DiskOffset = last.EntriesAt, Length = t.Size - last.EntriesAt });
            var old = MbrInUse(head) && (first.Ok || seen);
            if (old) notes.Add("Traces of an old GPT are on this disk too. The MBR is the table in use, so that is what is saved for restore.");
            if (first.Ok && !old)
            {
                style = "GPT";
                if (first.EntriesAt < 2 * ss) throw new InvalidDataException($"primary GPT entries start inside the header ({first.EntriesAt})");
                areas.Add(new() { File = "head.bin", Length = first.EntriesAt + first.EntriesLength });
                if (last.Ok) End(); else notes.Add($"Backup GPT at the end of the disk not usable ({last.Why}): only the primary table is saved for restore.");
                dynamic = Dynamic(head, first);
            }
            else if (seen && last.Ok && !old)
            {
                style = "GPT";
                notes.Add($"Primary GPT damaged when saved ({first.Why}): it was rebuilt from the backup GPT at the end of the disk.");
                var nh = last.Header.ToArray();
                BinaryPrimitives.WriteUInt64LittleEndian(nh.AsSpan(24), 1);
                BinaryPrimitives.WriteUInt64LittleEndian(nh.AsSpan(32), (ulong)(t.Size / ss - 1));
                BinaryPrimitives.WriteUInt64LittleEndian(nh.AsSpan(72), 2);
                nh.AsSpan(16, 4).Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(nh.AsSpan(16), Crc(nh));
                var rebuilt = new byte[ss + last.EntriesLength];
                nh.CopyTo(rebuilt, 0);
                Array.Copy(tail, last.Rel, rebuilt, ss, last.EntriesLength);
                if (2 * ss + last.EntriesLength > MiB) throw new InvalidDataException("rebuilt primary GPT would not fit in the first MiB");
                Keep("gpt-primary-rebuilt.bin", ss, rebuilt);
                if (protective) areas.Add(new() { File = "head.bin", Length = ss }); else notes.Add("No protective MBR in sector 0: sector 0 is not part of the restore.");
                areas.Add(new() { File = "gpt-primary-rebuilt.bin", DiskOffset = ss, Length = rebuilt.Length });
                End();
                dynamic = Dynamic(tail, last);
            }
            else if (seen && !old)
            {
                style = "GPT-damaged";
                notes.Add($"GPT damaged in both copies (primary: {first.Why}; backup: {last.Why}). The raw first and last MiB are saved; there is nothing safe to restore.");
            }
            else if (mbr)
            {
                style = "MBR";
                dynamic = types.Contains(0x42);
                areas.Add(new() { File = "head.bin", Length = ss });
                static bool Extended(byte type) => type is 0x05 or 0x0F or 0x85;
                var e = types.FindIndex(Extended);
                var ext = e < 0 ? 0 : (long)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(446 + 16 * e + 8));
                var visited = new HashSet<long>();
                for (var ebr = ext; ebr > 0;)
                {
                    var at = ebr * ss;
                    if (visited.Count >= 256) { notes.Add("More than 256 extended boot records: chain stopped there"); break; }
                    if (!visited.Add(at)) { notes.Add($"EBR chain loops back to {at}: chain stopped there"); break; }
                    if (at + ss > t.Size) { notes.Add($"EBR chain points outside the disk at {at}"); break; }
                    var b = Read(h, at, ss);
                    if (b[510] != 0x55 || b[511] != 0xAA) { notes.Add($"EBR at {at} has no 55AA signature; chain stopped there"); break; }
                    dynamic |= b[450] == 0x42;
                    Keep($"ebr-{at}.bin", at, b);
                    areas.Add(new() { File = $"ebr-{at}.bin", DiskOffset = at, Length = ss });
                    ebr = Extended(b[466]) ? ext + BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(470)) : 0;
                }
                if (areas.Count - 1 is > 0 and var n) notes.Add(n + (n == 1 ? " extended boot record saved" : " extended boot records saved"));
            }
            else notes.Add("No MBR signature and no GPT header: the disk has no partition table. The raw first and last MiB are saved.");
            if (dynamic) notes.Add("Dynamic disk (LDM): saved for the record; Restore refuses it.");

            if (t.Disk is { } d) File.WriteAllLines(Path.Combine(folder, "partitions.txt"), d.Partitions.Select(p => $"partition {p.Number}  offset {p.Offset}  size {p.Size}  type {p.Type}  gpt {p.GptType}  mbr {p.MbrType}  letter {p.Letter}"));
            var info = new Info
            {
                Tool = "IanitorPartBackup 2", Made = DateTime.Now.ToString("s"), Reason = reason, Style = style, Dynamic = dynamic, Files = files, Restore = areas, Notes = notes,
                Disk = new() { Number = t.Disk?.Number ?? -1, Model = t.Model, Serial = t.Serial, Size = t.Size, SectorSize = ss, WindowsStyle = t.Disk?.Style ?? "", Guid = t.Disk?.DiskGuid ?? "", Signature = t.Disk?.Signature?.ToString() ?? "", IsDisk = t.IsDisk },
            };
            File.WriteAllText(Path.Combine(folder, "info.json"), JsonSerializer.Serialize(info, json), new UTF8Encoding(true));
            return new(true, $"Partition table saved ({style}) to {folder}", folder, style);
        }
        catch (Exception e)
        {
            return new(false, $"Partition table NOT saved: the disk could not be read as expected. Details in {Pc.Log(LogName, "Partition table NOT saved: " + e.Message)}.");
        }
    }

    private static Info? ReadInfo(string folder) => JsonSerializer.Deserialize<Info>(File.ReadAllText(Path.Combine(folder, "info.json")), json);

    /// <summary>Every file there, and unchanged since it was saved.</summary>
    public static (bool Ok, string Message, Info? Info) Verify(string folder)
    {
        static (bool, string, Info?) Bad(string detail, string why = "") => (false, "This backup is damaged and cannot be used" + (why.Length > 0 ? $" ({why})" : "") + $". Details in {Pc.Log(LogName, detail)}.", null);
        if (!File.Exists(Path.Combine(folder, "info.json"))) return Bad("No info.json in " + folder, "it is incomplete");
        Info info;
        try { info = ReadInfo(folder) ?? throw new JsonException("empty"); } catch (Exception e) when (e is IOException or JsonException) { return Bad("info.json cannot be read: " + e.Message); }
        foreach (var f in info.Files ?? [])
        {
            if (!Regex.IsMatch(f.File, @"^[A-Za-z0-9._-]+\z")) return Bad("Bad file name in info.json: " + f.File);
            var p = Path.Combine(folder, f.File);
            if (!File.Exists(p)) return Bad("Missing: " + f.File, "a file is missing");
            if (!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) return Bad("Changed since the backup: " + f.File, "a checksum does not match");
        }
        return (true, $"Backup intact ({info.Files?.Count ?? 0} files)", info);
    }

    private sealed record Step(long At, byte[] Bytes, string Label);

    /// <summary>Every area checked before the first write. Where an area may go follows from its file's name, not from info.json.</summary>
    private static List<Step> Plan(Info info, Target t, string folder)
    {
        var plan = new List<Step>();
        foreach (var r in info.Restore ?? [])
        {
            if ((info.Files ?? []).Where(x => x.File == r.File).ToList() is not [var f]) throw new InvalidDataException("restore area names a file that is not listed with a hash: " + r.File);
            var bytes = File.ReadAllBytes(Path.Combine(folder, r.File));
            if (bytes.Length != f.Length) throw new InvalidDataException($"{r.File} is {bytes.Length} bytes, info.json says {f.Length}");
            var at = r.File switch
            {
                "head.bin" => 0,
                "tail.bin" => t.Size - bytes.Length,
                "gpt-primary-rebuilt.bin" => t.Sector,
                _ => Regex.Match(r.File, @"^ebr-(\d+)\.bin$") is { Success: true } m ? long.Parse(m.Groups[1].Value) : throw new InvalidDataException("restore area from an unknown kind of file: " + r.File),
            };
            if (f.DiskOffset != at) throw new InvalidDataException($"{r.File} was read at {at}, info.json says {f.DiskOffset}");
            var label = $"{r.File} -> {r.DiskOffset}+{r.Length}";
            if (r.Length <= 0 || r.FileOffset < 0 || r.FileOffset > bytes.Length - r.Length) throw new InvalidDataException("outside its file: " + label);
            if (r.DiskOffset - at != r.FileOffset) throw new InvalidDataException("not where the file was read from: " + label);
            if (r.DiskOffset < 0 || r.DiskOffset + r.Length > t.Size) throw new InvalidDataException("outside the disk: " + label);
            if (r.DiskOffset % t.Sector != 0 || r.Length % t.Sector != 0) throw new InvalidDataException("not sector aligned: " + label);
            plan.Add(new(r.DiskOffset, bytes.AsSpan((int)r.FileOffset, (int)r.Length).ToArray(), label));
        }
        for (var i = 0; i < plan.Count; i++)
            for (var j = i + 1; j < plan.Count; j++)
                if (plan[i].At < plan[j].At + plan[j].Bytes.Length && plan[j].At < plan[i].At + plan[i].Bytes.Length) throw new InvalidDataException($"restore areas overlap: {plan[i].Label} and {plan[j].Label}");
        return plan;
    }

    /// <summary>Writes the disk. The caller has asked the user. <paramref name="noSerialConfirmed"/>: the disk has no serial, and the user typed its size.</summary>
    public static Result Restore(string folder, Target t, IStorage? storage = null, bool noSerialConfirmed = false)
    {
        static Result No(string why) => new(false, $"Not restored: {why} Nothing written.");
        var written = new List<string>();
        Result? before = null;
        var offline = false;
        try
        {
            var (ok, message, info) = Verify(folder);
            if (!ok || info is null) return new(false, "Not restored: " + message);
            if (!t.IsDisk) t = t with { Sector = info.Disk.SectorSize };
            if (info.Disk.Size != t.Size) return No($"the backup is of a disk of {info.Disk.Size} bytes, this one has {t.Size}.");
            if (info.Disk.IsDisk != t.IsDisk) return No($"the backup is of a {(info.Disk.IsDisk ? "disk" : "image file")}.");
            if (info.Disk.SectorSize != t.Sector || t.Sector < 512) return No("sector size differs.");
            if (info.Dynamic) return No("this is a dynamic disk. Its layout is kept elsewhere and cannot be restored here.");
            if (t.Disk is { } d)
            {
                if (storage is null) return No("the disk cannot be taken offline.");
                if ((info.Disk.Model ?? "").Trim() != t.Model) return No($"the backup is of a \"{info.Disk.Model}\", this disk is a \"{t.Model}\".");
                var serial = info.Disk.Serial ?? "";
                if (serial != t.Serial) return No($"serial \"{t.Serial}\" is not the backup's \"{serial}\".");
                if (serial.Length == 0)
                {
                    if (!noSerialConfirmed) return No("this disk reports no serial; the size must be confirmed first.");
                    var newest = List(Path.GetDirectoryName(Path.GetFullPath(folder))!).FirstOrDefault(b => b.Serial.Length == 0 && b.Model.Trim() == t.Model && b.Size == t.Size);
                    if (newest is null || !Path.GetFullPath(newest.Folder).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) return No("for a disk without a serial only the newest backup of that model and size can be used.");
                }
                if (d.IsBoot || d.IsSystem) return No("Windows is running from this disk.");
                if (d.IsReadOnly) return No("the disk is read-only. Switch read-only off first.");
                if (d.Letters.Contains(Path.GetFullPath(folder)[..1].ToUpperInvariant())) return No("the backup itself is on this disk.");
            }
            if (info.Restore is not { Count: > 0 }) return No($"the backup holds no partition table that can be put back ({info.Style}).");
            if (info.Style == "GPT" && MbrInUse(File.ReadAllBytes(Path.Combine(folder, "head.bin")))) return No("the backup took an old GPT for the disk's table, while its MBR was in use. Putting it back could overwrite files at the end of the disk.");
            List<Step> plan;
            try { plan = Plan(info, t, folder); }
            catch (Exception e) when (e is InvalidDataException or IOException) { return No($"this backup cannot be used safely on this disk. Details in {Pc.Log(LogName, "Not restored (restore plan refused): " + e.Message)}."); }

            before = Save(t, Path.GetDirectoryName(Path.GetFullPath(folder))!, "before restore of " + Path.GetFileName(folder));
            if (!before.Ok) return No($"the current table could not be saved first ({Regex.Replace(before.Message, @"^Partition table NOT saved:\s*", "").TrimEnd('.')}).");
            if (t.Disk is { IsOffline: false } disk)
            {
                // Offline while it is written, so that Windows lets go of every volume on it.
                try { storage!.SetOffline(disk.Number, true); offline = true; } catch (Exception e) { return No($"the disk could not be taken offline ({e.Message})."); }
            }
            using (var h = t.Open(true))
            {
                foreach (var s in plan)
                {
                    written.Add(s.Label);
                    RandomAccess.Write(h, s.Bytes, s.At);
                }
                RandomAccess.FlushToDisk(h);
            }
            using (var h = t.Open(false))
                foreach (var s in plan)
                    if (!Read(h, s.At, s.Bytes.Length).AsSpan().SequenceEqual(s.Bytes)) throw new IOException("read-back differs in " + s.Label);
            return new(true, $"Partition table restored ({plan.Count}{(plan.Count == 1 ? " area)" : " areas)")} and read back OK ({info.Style}) from {folder}. The table as it was before: {before.Folder}", folder, info.Style ?? "");
        }
        catch (Exception e)
        {
            var log = Pc.Log(LogName, "Restore stopped: " + e.Message + (written.Count > 0 ? " | writing began: " + string.Join("; ", written) : " | nothing written"));
            return new(false, "Restore stopped: the disk could not be written or read back as expected." + (written.Count > 0 ? " Part of the table was already written." : " Nothing was written.") + $" Details in {log}." + (before is { Ok: true } ? " The table as it was before this restore: " + before.Folder : ""));
        }
        finally
        {
            if (t.Disk is { } d && storage is not null)
            {
                if (offline) try { storage.SetOffline(d.Number, false); } catch (Exception e) { Pc.Log(LogName, $"Disk {d.Number} could not be brought online again: {e.Message}"); }
                if (written.Count > 0)
                {
                    try { RawDisk.Refresh(d.Number); } catch (System.ComponentModel.Win32Exception) { }
                    storage.Rescan();
                }
            }
        }
    }

    /// <summary>The backups in a folder that can be put back, newest first.</summary>
    public static IReadOnlyList<TableBackup> List(string outDir, bool all = false)
    {
        var list = new List<TableBackup>();
        if (!Directory.Exists(outDir)) return list;
        foreach (var folder in Directory.GetDirectories(outDir).OrderByDescending(x => x, StringComparer.Ordinal))
        {
            try
            {
                if (!File.Exists(Path.Combine(folder, "info.json")) || ReadInfo(folder) is not { } i) continue;
                var can = i.Restore is { Count: > 0 } && !i.Dynamic;
                if (can || all) list.Add(new(folder, i.Made ?? "", i.Reason ?? "", i.Style ?? "", i.Disk.Model ?? "", i.Disk.Serial ?? "", i.Disk.Size, can));
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }

    /// <summary>This disk's own backups. A disk with no serial gets only the newest of its model and size.</summary>
    public static IReadOnlyList<TableBackup> For(Disk disk, IEnumerable<string> dirs)
    {
        var mine = dirs.SelectMany(d => List(d)).Where(b => disk.ImagePath.Length > 0 ? b.Model == "image file " + Path.GetFileName(disk.ImagePath)
            : b.Serial == disk.Serial.Trim() && b.Model.Trim() == disk.Model && b.Size == disk.Size).OrderByDescending(b => b.Made, StringComparer.Ordinal).ToList();
        return disk.ImagePath.Length == 0 && disk.Serial.Trim().Length == 0 ? mine.Take(1).ToList() : mine;
    }
}
