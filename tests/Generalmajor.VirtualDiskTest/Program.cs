using System.Diagnostics;
using System.Security.Cryptography;
using Generalmajor.Engine;

// Tries every change of Disk Generalmajor's tools on virtual disks: files this program makes, and deletes again at the end.
// It needs administrator rights, shows nothing, and says everything in <folder>\log.txt:
//   Generalmajor.VirtualDiskTest.exe <an empty folder>
// It leaves two images there, for TestDisk-I and Salvage. Trying those needs no rights, but the programs a publish puts beside the app:
//   Generalmajor.VirtualDiskTest.exe <that folder> <the publish folder>
// Guarded.Mine is asked before every change: a disk that is not one of those files is never touched.

if (args is not [{ Length: > 0 } root, ..] || !Path.IsPathRooted(root)) return 2;
Directory.CreateDirectory(root);
var tools = args.ElementAtOrDefault(1);
var logFile = Path.Combine(root, tools is null ? "log.txt" : "images.txt");
int good = 0, bad = 0;
void Say(string text) => File.AppendAllText(logFile, $"{DateTime.Now:HH:mm:ss}  {text}\r\n");
void Is(string what, bool ok, string detail = "")
{
    detail = detail.Trim();
    if (ok) good++; else bad++;
    Say($"{(ok ? "ok  " : "FAIL")}  {what}{(detail.Length > 0 ? "  [" + detail + "]" : "")}");
}

Environment.SetEnvironmentVariable("IANITOR_INUSE_DIR", Path.Combine(root, "inuse"));
Environment.SetEnvironmentVariable("GENERALMAJOR_LOGS", Path.Combine(root, "logs"));
using var watchdog = new Timer(_ => { Say("STOPPED: it took more than 25 minutes."); Environment.Exit(3); }, null, TimeSpan.FromMinutes(25), Timeout.InfiniteTimeSpan);

if (tools is not null)
{
    var images = new Images(root, tools, Say, Is);
    foreach (var (name, work) in new[] { ("TestDisk", images.TestDisk), ("Salvage", (Action)images.Salvage) })
        try { Say("---- " + name); work(); } catch (Exception e) { Is(name, false, e.ToString()); }
    Say($"END  {good} ok, {bad} failed");
    return bad == 0 ? 0 : 1;
}

if (!Pc.IsAdmin) { Say("It needs administrator rights."); return 2; }
var storage = new Guarded();
var made = new List<string>();
const long MiB = 1 << 20;
Say("Disks before: " + string.Join("; ", storage.Read().Select(d => $"{d.Number} {d.Name} {d.BusType}")));

void Try(string name, Action work)
{
    Say("---- " + name);
    var clock = Stopwatch.StartNew();
    try { work(); }
    catch (Exception e) { Is(name, false, e.ToString()); }
    Say($"      {clock.Elapsed.TotalSeconds:0.0} s");
}

VirtualDisk New(string name, long size)
{
    var f = Path.Combine(root, name);
    made.Add(f);
    var v = new VirtualDisk(f, size);
    storage.Own.Add(v);
    Settle(() => v.Number >= 0 && storage.Again(v.Number) is not null);
    storage.Mine(v.Number);
    Say($"{name} is disk {v.Number}, {size} bytes");
    return v;
}

void Drop(VirtualDisk v)
{
    storage.Own.Remove(v);
    v.Dispose();
    Thread.Sleep(1000);
}

// These virtual disks are attached without letters, so Windows gives them none when they come back.
void Lettered(VirtualDisk v)
{
    Settle(() => Parts(v).Count > 0);
    if (Part(v).Letter == "") storage.SetLetter(v.Number, Part(v).Number, "", null);
    Settle(() => Part(v).Letter.Length == 1);
}

void Settle(Func<bool> ready)
{
    for (var i = 0; i < 50 && !ready(); i++) { storage.Rescan(); Thread.Sleep(200); }
}

Disk Now(VirtualDisk v) => storage.Read().Single(d => d.Number == v.Number);
List<Partition> Parts(VirtualDisk v) => Now(v).Partitions.Where(p => p.Type != "Reserved").ToList();
Partition Part(VirtualDisk v, int index = 0) => Parts(v)[index];
string LetterOf(VirtualDisk v, string label) => Now(v).Partitions.Single(p => p.Label == label).Letter;

var tables = Path.Combine(root, "tables");
var lastTable = "";
var changes = new Changes(storage, (d, reason) =>
{
    var r = PartBackup.Save(PartBackup.Target.Of(d), tables, reason);
    lastTable = r.Folder;
    return (r.Ok, r.Message);
});

// As the window does it: the disk as it was shown, the in-use note, the saved table.
void Do(string what, VirtualDisk v, Partition? p, Action<Disk> work, bool table = false)
{
    var d = Now(v);
    storage.Mine(d.Number);
    var r = table ? changes.RunTable(d, p, "change", what, "done", () => work(d)) : changes.Run(d, p, "change", "done", () => work(d));
    Is(what, r.Ok, r.Text);
    Thread.Sleep(300);
}

Dictionary<string, string> Fill(string letter, int files, int seed, int most = 900_000)
{
    if (letter.Length != 1) throw new InvalidOperationException("no letter to put files on");
    var rnd = new Random(seed);
    for (var i = 0; i < files; i++)
    {
        var dir = Directory.CreateDirectory($@"{letter}:\Folder {i % 7}\sub");
        var b = new byte[rnd.Next(1000, most)];
        rnd.NextBytes(b);
        // Some that PhotoRec knows: a picture's first and last bytes.
        var picture = i % 3 == 0;
        if (picture)
        {
            new byte[] { 0x42, 0x4D }.CopyTo(b, 0);
            BitConverter.GetBytes(b.Length).CopyTo(b, 2);
            new byte[] { 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0 }.CopyTo(b, 6);
        }
        File.WriteAllBytes(Path.Combine(dir.FullName, $"file {i} blåbær.{(picture ? "bmp" : "bin")}"), b);
    }
    return Hashes(letter);
}

Dictionary<string, string> Hashes(string letter) => new DirectoryInfo(letter + @":\").GetDirectories("Folder*").SelectMany(d => d.GetFiles("*", SearchOption.AllDirectories))
    .ToDictionary(f => f.FullName[2..], f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName))));

static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count > 0 && a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var h) && h == x.Value);

static string FreeLetter() => "ZYWVUTSRQP".First(c => DriveInfo.GetDrives().All(d => d.Name[0] != c)).ToString();

void Image(VirtualDisk v, string name)
{
    storage.SetOffline(v.Number, true);
    using (var from = RawDisk.OpenRead(RawDisk.Name(v.Number)))
    using (var to = File.Create(Path.Combine(root, name)))
    {
        var b = new byte[MiB];
        for (long at = 0; at < v.Size;)
        {
            var n = RandomAccess.Read(from, b, at);
            if (n <= 0) throw new IOException("short read");
            to.Write(b, 0, n);
            at += n;
        }
    }
    storage.SetOffline(v.Number, false);
}

try
{
    // ------------------------------------------------------------ Disk Generalmajor's own buttons
    var a = New("a.vhdx", 1536 * MiB);
    Dictionary<string, string> files = [];

    Try("New disk: GPT, a partition, files", () =>
    {
        Is("it is blank", Now(a) is { IsRaw: true, Partitions.Count: 0 });
        Do("initialise as GPT", a, null, d => storage.Initialise(d.Number, true));
        Is("it is GPT", Now(a).Style == "GPT");
        Do("new partition", a, null, d => storage.NewPartition(d.Number), table: true);
        var p = Part(a);
        Is("NTFS with a letter", p is { FileSystem: "NTFS", Letter.Length: 1 }, p.Line);
        files = Fill(p.Letter, 60, 1);
        Is("60 files", files.Count == 60);
    });

    Try("Shrink, a second partition, formats, letters", () =>
    {
        var p = Part(a);
        var can = storage.SupportedSize(a.Number, p.Number);
        Is("Windows says how far", can is { Min: > 0 }, $"{can}");
        Do("shrink to 900 MB", a, p, d => storage.Resize(d.Number, p.Number, 900 * MiB), table: true);
        Is("it is 900 MB", Part(a).Size == 900 * MiB, Part(a).Size.ToString());
        Is("files intact", Same(files, Hashes(Part(a).Letter)));
        var ran = false;
        var again = changes.Run(Now(a), p, "change", "", () => ran = true);
        Is("a click on what it was before is refused", !again.Ok && !ran, again.Text);
        Do("new partition in the rest", a, null, d => storage.NewPartition(d.Number), table: true);
        var q = Part(a, 1);
        foreach (var (fs, label) in new[] { ("exFAT", "EXF"), ("FAT32", "FAT"), ("NTFS", "Navn æøå") })
        {
            Do("format as " + fs, a, Part(a, 1), d => storage.Format(d.Number, q.Number, fs, label));
            Is(fs + " with its name", Part(a, 1) is var f && f.FileSystem == fs && f.Label == label, Part(a, 1).Line);
        }
        using (File.Create(Part(a, 1).Letter + @":\open.txt"))
            Do("format while a program has a file open there", a, Part(a, 1), d => storage.Format(d.Number, q.Number, "NTFS", "Open"));
        Is("it is empty, with its new name", Part(a, 1).Label == "Open" && !File.Exists(Part(a, 1).Letter + @":\open.txt"), Part(a, 1).Line);
        var (old, l) = (Part(a, 1).Letter, FreeLetter());
        Do("change its letter", a, Part(a, 1), d => storage.SetLetter(d.Number, q.Number, old, l));
        Is("it is " + l, Part(a, 1).Letter == l);
        Do("take its letter away", a, Part(a, 1), d => storage.SetLetter(d.Number, q.Number, l, ""));
        Is("it has none", Part(a, 1).Letter == "");
        Do("give it the next free one", a, Part(a, 1), d => storage.SetLetter(d.Number, q.Number, "", null));
        Is("it has one", Part(a, 1).Letter.Length == 1);
        var (has, mine) = (Part(a, 1).Letter, Part(a).Letter);
        var taken = changes.Run(Now(a), Part(a, 1), "change", "", () => storage.SetLetter(a.Number, q.Number, has, mine));
        Is("a letter in use is refused", !taken.Ok, taken.Text);
        Is("and it keeps its own", Part(a, 1).Letter == has);
    });

    Try("Delete, and put the saved table back", () =>
    {
        var (p1, p2) = (Part(a), Part(a, 1));
        Do("delete partition 1", a, p1, d => storage.Delete(d.Number, p1.Number), table: true);
        var saved = lastTable;
        Is("one is left", Parts(a).Count == 1);
        Is("the backup is listed", PartBackup.For(Now(a), [tables]).Any());
        var d = Now(a);
        if (d.Serial.Trim().Length == 0)
        {
            storage.Mine(d.Number);
            var asks = PartBackup.Restore(saved, PartBackup.Target.Of(d), storage);
            Is("no serial: it asks for the size first", !asks.Ok, asks.Message);
        }
        storage.Mine(d.Number);
        var r = PartBackup.Restore(saved, PartBackup.Target.Of(d), storage, noSerialConfirmed: true);
        Is("restore", r.Ok, r.Message);
        Settle(() => Parts(a).Count == 2);
        var back = Parts(a).FirstOrDefault(p => p.Offset == p1.Offset);
        Is("both are back", back is not null && back.Size == p1.Size && Parts(a).Any(p => p.Offset == p2.Offset));
        if (back is { Letter: "" }) Do("a letter for it", a, back, x => storage.SetLetter(x.Number, back.Number, "", null));
        Settle(() => Part(a).Letter.Length == 1);
        Is("files intact", Same(files, Hashes(Part(a).Letter)));
    });

    Try("Delete and grow", () =>
    {
        var q = Part(a, 1);
        Do("delete partition 2", a, q, d => storage.Delete(d.Number, q.Number), table: true);
        var p = Part(a);
        var max = storage.SupportedSize(a.Number, p.Number)!.Value.Max;
        Do("grow to the most", a, p, d => storage.Resize(d.Number, p.Number, max), table: true);
        Is("it grew", Part(a).Size == max && max > 1400 * MiB, max.ToString());
        Is("files intact", Same(files, Hashes(Part(a).Letter)));
    });

    Try("The name of another Windows, from its registry", () =>
    {
        var config = Directory.CreateDirectory(Part(a).Letter + @":\Windows\System32\config").FullName;
        using (var save = Process.Start(new ProcessStartInfo("reg.exe", $"save HKLM\\SYSTEM \"{Path.Combine(config, "SYSTEM")}\" /y") { CreateNoWindow = true })!) save.WaitForExit();
        string State() => string.Join("; ", new DirectoryInfo(config).GetFiles().OrderBy(f => f.Name).Select(f => $"{f.Name} {f.LastWriteTimeUtc.Ticks} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))}"));
        var before = State();
        var name = OfflineHive.ComputerName(Part(a).Letter);
        Is("it is read", name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase), name);
        Is("nothing on that disk has changed", before.Length > 0 && State() == before);
        Is("the copy is gone", Directory.GetDirectories(Path.GetTempPath(), "generalmajor-hive*").Length == 0);
    });

    Try("Offline and read-only", () =>
    {
        var l = Part(a).Letter;
        Do("read-only", a, null, d => storage.SetReadOnly(d.Number, true));
        var wrote = true;
        // Past Windows' memory, to the disk itself.
        try { using var no = new FileStream(l + @":\no.txt", FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough); no.Write(new byte[65536]); no.Flush(true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { wrote = false; Say("      " + e.Message); }
        Is("it says it is read-only", Now(a).IsReadOnly);
        Is("nothing can be written", !wrote);
        Do("writable again", a, null, d => storage.SetReadOnly(d.Number, false));
        Do("offline", a, null, d => storage.SetOffline(d.Number, true));
        var off = Now(a);
        Is("it is offline", off.IsOffline, $"Windows lists {off.Partitions.Count} partitions of it now");
        Do("online again", a, null, d => storage.SetOffline(d.Number, false));
        Lettered(a);
        Is("files intact", Same(files, Hashes(Part(a).Letter)));
    });

    Try("Check and repair", () =>
    {
        foreach (var repair in new[] { false, true })
        {
            storage.Mine(a.Number);
            var c = Chkdsk.Run(Part(a).Letter, repair, Path.Combine(root, "logs"));
            c.Process.WaitForExit();
            var v = c.Verdict(Chkdsk.Read(c.Log));
            Is(repair ? "repair" : "check", v.Kind == "good", v.Text);
        }
    });

    Try("Images for TestDisk and Salvage", () =>
    {
        // Small: one NTFS partition. Its files are listed beside it.
        var s = New("s.vhdx", 300 * MiB);
        Do("GPT", s, null, d => storage.Initialise(d.Number, true));
        Do("partition", s, null, d => storage.NewPartition(d.Number), table: true);
        var f = Fill(Part(s).Letter, 900, 5, 60_000);
        // One that is deleted, to get back.
        var gone = new byte[40_000];
        new Random(6).NextBytes(gone);
        var goneFile = Part(s).Letter + @":\slettet blåbær.bin";
        using (var w = File.Create(goneFile)) { w.Write(gone); w.Flush(true); }
        File.Delete(goneFile);
        File.WriteAllText(Path.Combine(root, "image-gone.txt"), Convert.ToHexString(SHA256.HashData(gone)));
        File.WriteAllLines(Path.Combine(root, "image-files.txt"), f.Select(x => x.Value + " " + x.Key));
        File.WriteAllText(Path.Combine(root, "image-part.txt"), $"{Part(s).Offset} {Part(s).Size}");
        Image(s, "image.img");
        Lettered(s);
        var p = Part(s);
        Do("quick format", s, p, d => storage.Format(d.Number, p.Number, "NTFS", "Formatted"));
        Image(s, "formatted.img");
        Drop(s);
    });

    // ------------------------------------------------------------ MBR
    var c = New("c.vhdx", 400 * MiB);
    Try("MBR and the active mark", () =>
    {
        Do("initialise as MBR", c, null, d => storage.Initialise(d.Number, false));
        Do("new partition", c, null, d => storage.NewPartition(d.Number), table: true);
        Is("it is MBR", Now(c).Style == "MBR");
        var p = Part(c);
        Do("make it active", c, p, d => storage.SetActive(d.Number, p.Number), table: true);
        Is("it is active", Part(c).IsActive);
        var f = Fill(p.Letter, 20, 2);
        Do("delete it", c, p, d => storage.Delete(d.Number, p.Number), table: true);
        storage.Mine(c.Number);
        var r = PartBackup.Restore(lastTable, PartBackup.Target.Of(Now(c)), storage, noSerialConfirmed: true);
        Is("restore", r.Ok, r.Message);
        Settle(() => Parts(c).Count == 1);
        if (Part(c).Letter == "") Do("a letter for it", c, Part(c), x => storage.SetLetter(x.Number, Part(c).Number, "", null));
        Settle(() => Part(c).Letter.Length == 1);
        Is("it is still active", Part(c).IsActive);
        Is("files intact", Same(f, Hashes(Part(c).Letter)), $"{Hashes(Part(c).Letter).Count} of {f.Count}");
    });

    // ------------------------------------------------------------ Litmus
    var litmus = Path.Combine(root, "litmus");
    LitmusStatus Check(LitmusWork work, LitmusProbeResult? probe = null)
    {
        storage.Mine(c.Number);
        var drive = Litmus.Drives(storage, false).Single(d => d.Number == c.Number);
        return new LitmusJob(work, drive, storage, false, new LitmusWindowsHands())
        {
            Probe = probe, JournalPath = Path.Combine(litmus, "journal.bin"), ReportDir = litmus, LogPath = Path.Combine(litmus, "log.txt"), Code = "ABC", Typed = "ABC", FileBytes = 64 * MiB,
        }.Run();
    }

    Try("Litmus: probe, fill, fix", () =>
    {
        var f = Hashes(Part(c).Letter);
        var probe = Check(LitmusWork.Probe);
        Is("the probe says real", probe is { State: "done", Probe.Verdict: "real" }, probe.Message);
        Settle(() => Now(c).Letters.Any());
        Is("the files on it are untouched", Same(f, Hashes(Part(c).Letter)));
        var fill = Check(LitmusWork.Fill, probe.Probe);
        Is("the fill test", fill.State == "done", fill.Message);
        Is("its test files are gone", Same(f, Hashes(Part(c).Letter)) && new DriveInfo(Part(c).Letter).AvailableFreeSpace > 200 * MiB);
        var no = Check(LitmusWork.Fix, probe.Probe);
        Is("a fix of a real drive is refused", no.State == "failed", no.Message);
        var fix = Check(LitmusWork.Fix, new() { Claimed = c.Size, Real = 200 * MiB, Verdict = "fake", Kind = "wrap" });
        Is("the fix (told that only 200 MB are real)", fix.State == "done", fix.Message);
        Settle(() => Now(c).Letters.Any());
        Is("one small partition", Now(c) is { Style: "MBR", Partitions: [{ FileSystem: "FAT32" } only] } && only.Size == 198 * MiB, string.Join("; ", Now(c).Partitions.Select(p => p.Line)));
    });

    // ------------------------------------------------------------ Viper
    Try("Viper", () =>
    {
        Fill(Part(c).Letter, 10, 3);
        var all = WipeTarget.Look();
        Is("it refuses every real disk", all.Where(d => storage.Own.All(v => v.Number != d.Number)).All(d => d.Refuse.Count > 0), string.Join("; ", all.Select(d => $"{d.Number}: {d.Refuse.FirstOrDefault() ?? "may be wiped"}")));
        var w = all.Single(d => d.Number == c.Number);
        Is("it takes the virtual one", w.Refuse.Count == 0, w.Line);
        var method = WipeMethods.For(w).Overwrite[0];
        storage.Mine(c.Number);
        var early = new WipeConsent(w);
        early.Type(early.Code);
        early.StartCountdown();
        var soon = new Wipe(new(w, method, early, Path.Combine(root, "cert-early.txt")));
        soon.Run();
        Is("before the countdown ends it is refused", soon.Status.State == "failed" && Now(c).Letters.Any(), soon.Status.Message);

        w = WipeTarget.Look().Single(d => d.Number == c.Number);
        var consent = new WipeConsent(w);
        consent.Type(consent.Code);
        consent.StartCountdown();
        Thread.Sleep(10_500);
        storage.Mine(c.Number);
        var wipe = new Wipe(new(w, method, consent, Path.Combine(root, "cert.txt")) { FullCheck = true });
        wipe.Run();
        Is("the wipe", wipe.Status.State == "done", $"{method}: {wipe.Status.Message}");
        var after = Now(c);
        Is("online again, and blank", after is { IsOffline: false, IsRaw: true, Partitions.Count: 0 }, $"{after.Style}, offline {after.IsOffline}, {after.Partitions.Count} partitions");
        Is("the certificate", File.Exists(Path.Combine(root, "cert.txt")));
        storage.Mine(c.Number);
        var (ok, text) = wipe.MakeUsable();
        Is("make it usable", ok, text);
        Settle(() => Now(c).Letters.Any());
        Is("one empty NTFS partition", Part(c) is { FileSystem: "NTFS", Label: var l } && l.StartsWith("Wiped", StringComparison.Ordinal), Part(c).Line);
    });
    Drop(c);

    // ------------------------------------------------------------ Effigi
    var b = New("b.vhdx", 2200 * MiB);
    Dictionary<string, string> source = [];
    var effigi = Path.Combine(root, "effigi");
    Try("Effigi: a disk like a Windows one", () =>
    {
        storage.Mine(a.Number);
        var (code, said) = new LitmusWindowsHands().Diskpart(string.Join("\r\n", "select disk " + a.Number, "clean", "convert gpt", "select partition 1", "delete partition override",
            "create partition efi size=100", "format quick fs=fat32 label=System", "create partition msr size=16", "create partition primary size=900", "format quick fs=ntfs label=Source", "assign",
            "create partition primary size=300", "format quick fs=ntfs label=Recovery", "set id=de94bba4-06d1-4d40-a16a-bfd50179d6ac"));
        Say("diskpart: " + code + " " + string.Join(" | ", said.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).TakeLast(14)));
        Settle(() => Now(a).Partitions.Any(p => p.Label == "Source" && p.Letter.Length > 0));
        Say(string.Join("; ", Now(a).Partitions.Select(p => p.Type + " " + p.Line)));
        source = Fill(LetterOf(a, "Source"), 120, 4);
        Is("its files", source.Count == 120);
    });

    EffigiDisk E(VirtualDisk v) => EffigiDisk.All(storage).Single(d => d.Number == v.Number);
    IReadOnlyList<EffigiVolume> Volumes()
    {
        var d = storage.Read();
        return EffigiImages.Volumes(d, Stick.Find(storage, d));
    }
    EffigiJob Run(EffigiRequest ask)
    {
        if (ask.New is { IsFile: false } n) storage.Mine(n.Number);
        var job = new EffigiJob(storage, ask with { Root = effigi, Volumes = Volumes });
        job.Run();
        foreach (var s in job.Steps) Say($"      {(s.Ok ? "ok" : "NOT OK")}  {s.Step}: {s.Message}");
        return job;
    }
    bool CopiedFiles()
    {
        Settle(() => Now(b).Partitions.Any(p => p.Label == "Source"));
        var s = Now(b).Partitions.Single(p => p.Label == "Source");
        if (s.Letter == "") storage.SetLetter(b.Number, s.Number, "", null);
        Settle(() => LetterOf(b, "Source").Length > 0);
        return Same(source, Hashes(LetterOf(b, "Source")));
    }

    Try("Effigi: disk to disk", () =>
    {
        var job = Run(new() { Old = E(a), New = E(b) });
        Is("the copy", job.State == "done" && job.Steps.All(s => s.Ok), job.Message);
        Is("files the same", CopiedFiles());
        Say(string.Join("; ", Now(b).Partitions.Select(p => p.Type + " " + p.Line)));
        Is("it grew", Now(b).Partitions.Single(p => p.Label == "Source").Size > 1600 * MiB);
        Is("recovery is last", E(b).Parts.MaxBy(p => p.Offset) is { Kind: "recovery" });
        Is("another disk ID", E(a).Table.DiskGuid != E(b).Table.DiskGuid && E(b).Table.DiskGuid != Guid.Empty);
        Is("the From disk is writable again", Now(a) is { IsReadOnly: false, IsOffline: false });
        var c2 = Chkdsk.Run(LetterOf(b, "Source"), false, Path.Combine(root, "logs"));
        c2.Process.WaitForExit();
        var v = c2.Verdict(Chkdsk.Read(c2.Log));
        Is("chkdsk of the copy", v.Kind == "good", v.Text);
        Is("no real disk can be its To disk", EffigiDisk.All(storage).Where(d => storage.Own.All(x => x.Number != d.Number)).All(d => EffigiDisk.NeverWrite(d, Pc.IsPe).Length > 0));
    });

    Try("Effigi: every byte, read twice", () =>
    {
        var job = Run(new() { Old = E(a), New = E(b), EveryByte = true, Verify = true, Fresh = true });
        Is("the copy", job.State == "done" && job.Steps.All(s => s.Ok), job.Message);
        Is("the copy stays hidden", Now(b).IsOffline);
        Is("a report", job.ReportFile.Length > 0 && File.Exists(job.ReportFile));
        using var x = RawDisk.OpenRead(RawDisk.Name(a.Number));
        using var y = RawDisk.OpenRead(RawDisk.Name(b.Number));
        var (p, q) = (new byte[4 * MiB], new byte[4 * MiB]);
        // Windows has the From disk again and writes a little on it: so counted, not demanded.
        var differ = 0;
        for (long at = 0; at < a.Size; at += p.Length)
        {
            var n = (int)Math.Min(p.Length, a.Size - at);
            if (RandomAccess.Read(x, p.AsSpan(0, n), at) != n || RandomAccess.Read(y, q.AsSpan(0, n), at) != n || !p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, n))) differ++;
        }
        Is("the bytes are the same but for a few", differ < 8, $"{differ} blocks of 4 MB differ");
    });

    var vhd = Path.Combine(root, "copy.vhd");
    var img = Path.Combine(root, "copy.img");
    var vhdx = Path.Combine(root, "copy.vhdx");
    made.AddRange([vhd, img, vhdx]);
    Try("Effigi: to image files", () =>
    {
        foreach (var file in new[] { vhd, img, vhdx })
        {
            var job = Run(new() { Old = E(a), NewImage = file, Fresh = true, Verify = true });
            Is("to a " + Path.GetExtension(file), job.State == "done" && job.Steps.All(s => s.Ok), job.Message);
            Is("read back, all of it", job.Steps.Any(s => s.Step == "Copy read back" && s.Message == $"{Words.Size(job.Progress.Rescued)} read back: the same as what was read from the From disk"));
        }
        Is("the .vhdx was written directly", EffigiJob.ReadsBack(EffigiImages.Stub(E(a), vhdx)));
    });

    foreach (var file in new[] { vhd, img })
        Try("Effigi: from " + Path.GetFileName(file) + " to a disk", () =>
        {
            if (Now(b).IsOffline) storage.SetOffline(b.Number, false);
            Settle(() => !Now(b).IsOffline);
            var (image, why) = EffigiImages.Source(file);
            Is("the image is read", image is not null, why);
            var job = Run(new() { Old = image!, New = E(b), Fresh = true });
            Is("the copy", job.State == "done" && job.Steps.All(s => s.Ok), job.Message);
            Is("files the same", CopiedFiles());
        });

    Try("Windows opens the .vhd", () =>
    {
        Drop(a);
        Drop(b);
        using var look = new VirtualDisk(vhd);
        Settle(() => look.Number >= 0 && storage.Again(look.Number) is { Partitions.Count: > 0 });
        Is("with its four partitions", storage.Again(look.Number) is { Partitions.Count: 4 }, $"disk {look.Number}, {storage.Again(look.Number)?.Partitions.Count} partitions");
    });
}
catch (Exception e) { Is("the test itself", false, e.ToString()); }
finally
{
    foreach (var v in storage.Own.ToList()) try { Drop(v); } catch (Exception e) { Say("not let go: " + e.Message); }
    foreach (var f in made) try { File.Delete(f); } catch (Exception e) { Say($"not deleted: {f}: {e.Message}"); }
    Say("Disks after: " + string.Join("; ", storage.Read().Select(d => $"{d.Number} {d.Name} {d.BusType}")));
    Say($"END  {good} ok, {bad} failed");
}
return bad == 0 ? 0 : 1;
