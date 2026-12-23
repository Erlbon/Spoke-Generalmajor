using System.Diagnostics;
using System.Security.Cryptography;
using Generalmajor.Engine;

/// <summary>TestDisk-I and Salvage, on copies of the images the virtual-disk test left in the folder. No disk is opened, and no rights are needed.</summary>
internal sealed class Images(string root, string tools, Action<string> say, Action<string, bool, string> check) : ITdAsk
{
    private const int S = 512;
    private readonly (long Offset, long Size) part = File.ReadAllText(Path.Combine(root, "image-part.txt")).Split(' ') is [var o, var s] ? (long.Parse(o), long.Parse(s)) : default;
    private readonly HashSet<string> files = File.ReadLines(Path.Combine(root, "image-files.txt")).Select(l => l[..64]).ToHashSet();
    private string Work => Path.Combine(root, "images");

    public bool Go(string question) { say("      asked: " + question.ReplaceLineEndings(" ")); return true; }
    public bool WithoutBackup(string question) => false;
    public bool Write(string want) => true;
    public bool Typed(string question, string want) => true;
    public string BackupFolder() => Path.Combine(Work, "saved");
    public string CopyFolder() => Directory.CreateDirectory(copied = Path.Combine(Work, $"copied {++copies} blåbær")).FullName;
    private string copied = "";
    private int copies;

    private void Is(string what, bool ok, string detail = "") => check(what, ok, detail);

    private string Copy(string of, string name)
    {
        var to = Path.Combine(Work, name);
        File.Copy(Path.Combine(root, of), to, true);
        return to;
    }

    private static byte[] Get(string file, long at, int count)
    {
        using var f = File.OpenRead(file);
        f.Position = at;
        var b = new byte[count];
        f.ReadExactly(b);
        return b;
    }

    private static void Put(string file, long at, byte[] b)
    {
        using var f = File.Open(file, FileMode.Open, FileAccess.Write);
        f.Position = at;
        f.Write(b);
    }

    private static void Wait(TdSession s)
    {
        var clock = Stopwatch.StartNew();
        while (s.Busy && clock.Elapsed.TotalMinutes < 4) if (!s.Tick()) Thread.Sleep(100);
        if (s.Busy) { s.Close(); throw new TimeoutException($"TestDisk's {s.Step} did not end"); }
    }

    private TdSession Open(string image)
    {
        var none = Path.Combine(Work, "none.json");
        File.WriteAllText(none, "[]");
        var s = new TdSession(new FakeStorage(none), this, Path.Combine(tools, @"tools\testdisk\testdisk_win.exe"), Path.Combine(Work, "testdisk"), false);
        s.Look();
        s.OpenImage(image);
        s.Search();
        Wait(s);
        return s;
    }

    public void TestDisk()
    {
        Directory.CreateDirectory(Work);
        // The table is gone: both copies.
        var lost = Copy("image.img", "lost.img");
        var size = new FileInfo(lost).Length;
        Put(lost, 0, new byte[34 * S]);
        Put(lost, size - 33 * S, new byte[33 * S]);
        var s = Open(lost);
        if (s.Table != "gpt") { s.SetTable("gpt"); s.Search(); Wait(s); }
        Is("TestDisk finds the lost partition", s.MissingParts.Any(p => p.Start * S == part.Offset && p.Size * S == part.Size), $"{s.Note} {string.Join("; ", s.MissingParts.Select(p => $"{p.Start}+{p.Size} {p.Fs}"))}; it was {part.Offset / S}+{part.Size / S}");
        if (s.MissingParts.FirstOrDefault(p => p.Start * S == part.Offset) is { } found)
        {
            s.ShowFiles(found);
            Wait(s);
            Is("it lists the files of it", s.Files?.Any(f => f.Name == "Folder 3") == true, $"{s.Files?.Count}: {string.Join(", ", (s.Files ?? []).Take(4).Select(f => f.Name))} {s.Note}");
            CopyOut(s, found, "before its table is written");
        }
        s.WriteTable();
        Wait(s);
        Is("it writes the table", s.Done is { Ok: true }, s.Done?.Text ?? s.Note);
        s = Open(lost);
        Is("the partition is in the table again", s.Result?.Current.Any(p => p.Start * S == part.Offset && p.Size * S == part.Size) == true);
        // The window's rows are the proposed ones: only they say which file system it is.
        if (s.Result?.Proposed.FirstOrDefault(p => p.Start * S == part.Offset) is { } again)
        {
            s.ShowFiles(again);
            Wait(s);
            CopyOut(s, again, "from the partition");
            s.ShowDeleted(again);
            Wait(s);
            var gone = s.Deleted?.FirstOrDefault(f => f.Name.Contains("slettet blåbær.bin"));
            Is("it lists the deleted file", gone is not null, $"{s.Deleted?.Count}: {string.Join(", ", (s.Deleted ?? []).Take(4).Select(f => f.Name))} {s.Note}");
            if (gone is not null)
            {
                s.DeletedTicks.Add(gone.Key);
                s.Copy(again, true);
                Wait(s);
                Is("it copies the deleted file out, right to the last byte", Hashes(copied).SequenceEqual([File.ReadAllText(Path.Combine(root, "image-gone.txt"))]), s.Note);
            }
        }
        Is("the partition itself is untouched", Same(lost, Path.Combine(root, "image.img"), part.Offset, part.Size));

        // A broken boot sector.
        var boot = Copy("image.img", "boot.img");
        var right = Get(boot, part.Offset, S);
        Put(boot, part.Offset, new byte[S]);
        s = Open(boot);
        if (s.Result?.Current.FirstOrDefault(p => p.Start * S == part.Offset) is { } b)
        {
            Is("it sees the broken boot sector", s.Boot(b) is { First: "bad", Backup: "ok" }, $"{s.Boot(b)}");
            s.MendBoot(b);
            Wait(s);
            Is("it mends it", s.Done is { Ok: true } && Get(boot, part.Offset, S).SequenceEqual(right), s.Done?.Text ?? s.Note);
        }
        else Is("the partition with the broken boot sector", false, s.Note);

        // Both boot sectors.
        Put(boot, part.Offset, new byte[S]);
        Put(boot, part.Offset + part.Size - S, new byte[S]);
        s = Open(boot);
        if (s.Result?.Current.FirstOrDefault(p => p.Start * S == part.Offset) is { } r)
        {
            s.Rebuild(r);
            Wait(s);
            Is("it works out a new boot sector", s.Rebuilt(r) is { CanWrite: true }, s.Rebuilt(r)?.Text ?? s.Note);
            Is("and has written nothing yet", Get(boot, part.Offset, S).All(x => x == 0));
            s.WriteRebuilt(r);
            Wait(s);
            Is("it writes it", s.Done is { Ok: true }, s.Done?.Text ?? s.Note);
            // The geometry words are not NTFS's: sector size to cluster size, length, MFT, mirror, record sizes.
            var now = Get(boot, part.Offset, S);
            Is("it is as it was", now.AsSpan(0x0B, 3).SequenceEqual(right.AsSpan(0x0B, 3)) && now.AsSpan(0x28, 0x1D).SequenceEqual(right.AsSpan(0x28, 0x1D)));
            Is("its backup too", Get(boot, part.Offset + part.Size - S, S).SequenceEqual(now));
            s = Open(boot);
            if (s.Result?.Current.FirstOrDefault(p => p.Start * S == part.Offset) is { } open)
            {
                s.ShowFiles(open);
                Wait(s);
                CopyOut(s, open, "from the rebuilt partition");
            }
            else Is("the rebuilt partition", false, s.Note);
        }
        else Is("the partition without boot sectors", false, s.Note);

        // The MFT's mirror.
        var mft = Copy("image.img", "mft.img");
        var cluster = right[0x0D] * S;
        var mirror = part.Offset + BitConverter.ToInt64(right, 0x38) * cluster;
        var before = Get(mft, mirror, 4096);
        Put(mft, mirror, new byte[4096]);
        s = Open(mft);
        if (s.Result?.Current.FirstOrDefault(p => p.Start * S == part.Offset) is { } m)
        {
            Is("it sees that the MFT's copies differ", s.MftDiffers(m));
            s.MendMft(m);
            Wait(s);
            Is("it mends the MFT", s.Done is { Ok: true } && Get(mft, mirror, 4096).SequenceEqual(before), s.Done?.Text ?? s.Note);
            s = Open(mft);
            m = s.Result!.Proposed.First(p => p.Start * S == part.Offset);
            s.ShowFiles(m);
            Wait(s);
            Is("files of the mended partition", s.Files is { Count: > 0 }, s.Note);
            s.ShowDeleted(m);
            Wait(s);
            Is("deleted files: it answers", s.Deleted is not null, $"{s.Deleted?.Count} {s.Note}");
        }
        else Is("the partition with the broken MFT", false, s.Note);
        foreach (var f in new[] { lost, boot, mft }) File.Delete(f);
    }

    private void CopyOut(TdSession s, TdPart p, string when)
    {
        s.FileTicks.Add("Folder 3");
        s.Copy(p, false);
        Wait(s);
        var want = File.ReadLines(Path.Combine(root, "image-files.txt")).Where(l => l[65..].StartsWith(@"\Folder 3\")).Select(l => l[..64]).Order().ToList();
        Is($"it copies a folder out, {when}: every file right to the last byte", want.Count > 0 && Hashes(copied).SequenceEqual(want), $"{want.Count} files; {s.Note}");
    }

    private static List<string> Hashes(string folder) => new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))).Order().ToList();

    private static bool Same(string a, string b, long at, long count)
    {
        for (long end = at + count; at < end; at += 1 << 20)
        {
            var n = (int)Math.Min(1 << 20, end - at);
            if (!Get(a, at, n).SequenceEqual(Get(b, at, n))) return false;
        }
        return true;
    }

    private int Right(string folder) => new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))).Where(files.Contains).Distinct().Count();

    public void Salvage()
    {
        // The same partition before its format: every file, or the scan itself is wrong.
        foreach (var whole in new[] { true, false }) Salvage(whole);
    }

    private void Salvage(bool whole)
    {
        say(whole ? "      as it was" : "      after a quick format");
        var work = Path.Combine(Work, whole ? "salvage-whole" : "salvage");
        var t = new SalvageTools(root: tools, stick: "", path: "");
        Is("its programs are beside it", t.Engine && t.PhotoRec.Length > 0, $"{t.Python} | {t.Worker} | {t.PhotoRec}");
        var p = SalvagePatient.OfFile(Path.Combine(root, whole ? "image.img" : "formatted.img"), 100);
        var probe = SalvageJob.Probe(t, p, work);
        Is("the probe sees NTFS", probe.HasNtfs, probe.Error + string.Join("; ", probe.Parts.Select(x => x.Line)));
        WorkerStatus Run(string mode, params string[] rest)
        {
            var job = new SalvageJob(t, mode, p, rest, work);
            WorkerStatus? end;
            var clock = Stopwatch.StartNew();
            while ((end = job.Ended()) is null) { if (clock.Elapsed.TotalMinutes > 8) job.Stop(); Thread.Sleep(200); }
            return end;
        }
        var (state, tree) = (p.StateFile(work), p.TreeFile(work));
        p.SaveOwner(work);
        var scan = Run("scan", "--state", state, "--tree", tree);
        Is("the scan", scan.State == "done", $"{scan.Message} {scan.Scan}");
        var list = SalvageTree.Load(tree);
        // The new file system's own index has taken the place of the old one's first 256 entries.
        var least = whole ? files.Count : (files.Count - 256) / 2;
        Is("it finds the files", list.Count(null) >= least, $"{list.Count(null)} files, {list.LostFolders} lost folders");
        var (select, to) = (Path.Combine(work, "select.txt"), Path.Combine(work, "restored"));
        File.WriteAllLines(select, list.Selection);
        var back = Run("restore", "--state", state, "--select", select, "--out", to, "--report", Path.Combine(to, "recovery-report.txt"));
        Is("the restore", back.State == "done", $"{back.Message} {back.Restore}");
        if (whole)
        {
            Is("every file is right, to the last byte", Right(to) == files.Count, $"{Right(to)} of {files.Count}");
            Is("the deleted one too", Hashes(to).Contains(File.ReadAllText(Path.Combine(root, "image-gone.txt"))));
            return;
        }
        // The format told the virtual disk to forget what was on it (as it tells an SSD): those read as zeros, and that is said.
        Is("the files are right, to the last byte, or said to be zeros", Right(to) + RestoreResult.Zeros(to) >= list.Count(null) - 5 && Right(to) > 0, $"{RestoreResult.Zeros(to)} zeros; {Right(to)} of {files.Count}");

        var main = probe.Main?.Number ?? 0;
        var rec = new SalvagePhotoRec(t.PhotoRec, p, main, Path.Combine(work, "photorec"), work);
        var most = Stopwatch.StartNew();
        while (!rec.Update() && most.Elapsed.TotalMinutes < 5) Thread.Sleep(1000);
        if (!rec.Done) rec.Stop(true);
        var result = rec.Result();
        Is("PhotoRec ends by itself, and is Ianitor's own", rec is { Done: true, Patched: true } && result.Error.Length == 0, result.Error);
        Is("it finds pictures", result.Kinds[FileKind.Pictures] > 0, $"{result.Total} files, {Right(Path.Combine(work, "photorec"))} right to the last byte");
    }
}
