using System.Diagnostics;

namespace Generalmajor.Engine;

// After the copy: what makes it a disk of its own. Only the To disk is touched.
public sealed partial class EffigiJob
{
    private const string SeeLog = "failed (open the log for details)";

    private List<EffigiStep> After()
    {
        var all = new List<EffigiStep>();
        void Add(string step, bool ok, string message, string detail = "")
        {
            all.Add(new(step, ok, message));
            Log($"{step}: {(ok ? "OK" : "FAILED")} - {message}{(detail.Length > 0 ? $" [{detail}]" : "")}");
        }
        if (to.StillSame(storage) is { Length: > 0 } changed) { Add("Check new disk", false, changed); return all; }

        if (Plan!.EveryByte)
        {
            // Never changed afterwards. A disk stays offline, so that Windows does not write to it either.
            Add("Copy kept exactly", true, "every byte as it was read from the From disk; nothing was changed on the copy afterwards");
            if (!to.IsFile) Add("Disk kept hidden from Windows", true, "it stays offline, so Windows does not write to it; TestDisk reads it as it is");
            var unread = EffigiRun.Common(Map!.Runs("-/*?"), Plan.Domain);
            if (unread.Count == 0) Add("Unread areas", true, "none: every byte of the From disk was read");
            else
            {
                File.WriteAllLines(Path.Combine(Folder, "unreadable-areas.txt"),
                    unread.Select(r => $"{r.Start} to {r.End} ({Words.Size(r.Length)})").Prepend("Areas of the From disk that could not be read (byte positions, start to end). " + (filled ? "On the copy they hold zeros (Effigi filled them, so no old data is left there)." : "They were not written on the copy: there it holds what was there before (zeros in a new image file).")));
                Add("Unread areas", true, $"{Words.Size(EffigiRun.Sum(unread))} in {unread.Count}{(unread.Count == 1 ? " area" : " areas")} (list in unreadable-areas.txt)");
            }
        }
        else if (to.IsImageTarget)
        {
            if (old.Style == "GPT") CheckTable(Add);
            Add("Image file", true, ReadsBack(to) ? $"a copy of the used space of the From disk, {readBack} (disk IDs not changed)" : "a copy of the used space of the From disk (disk IDs not changed)");
        }
        else AfterDisk(Add);

        try
        {
            var (lines, count, note) = BadFiles();
            File.WriteAllLines(Path.Combine(Folder, "unreadable-files.txt"), note.Length > 0 ? [note] : lines);
            Add("Damaged files", true, note.Length > 0 ? note : count == 1 ? "1 file (list in unreadable-files.txt)" : $"{count} files (list in unreadable-files.txt)");
        }
        catch (Exception e) when (e is IOException or EffigiException) { Add("Damaged files", false, "could not be listed (open the log for details)", e.Message); }
        return all;
    }

    private bool CheckTable(Action<string, bool, string, string> add)
    {
        using var m = Open(to, false);
        var bad = EffigiTableWriter.Problems(m, to.Sector);
        add("Partition table check", bad.Count == 0, bad.Count == 0 ? "no problems found" : "problems found (open the log for details)", string.Join("; ", bad));
        return bad.Count == 0;
    }

    private void AfterDisk(Action<string, bool, string, string> add)
    {
        var ok = true;
        if (old.Style == "GPT")
        {
            try
            {
                using (var m = Open(to, true)) EffigiTableWriter.NewGpt(m, old.Table, to.Sector, Plan!.Move);
                add("New disk ID", true, "done", "");
                if (Plan.Move is { } move) add("Recovery partition moved to the end of the disk", true, "done", $"entry {move.Index} now at byte {move.To}");
            }
            catch (Exception e) when (e is IOException or EffigiException) { ok = false; add("New disk ID", false, SeeLog, e.Message); }
            ok = CheckTable(add) && ok;
        }
        else if (old.Style == "MBR")
        {
            try
            {
                using var m = Open(to, true);
                add("New disk ID", true, "done", "MBR signature " + EffigiTableWriter.NewSignature(m, old.Table.Signature, to.Sector).ToString("X8"));
            }
            catch (Exception e) when (e is IOException or EffigiException) { ok = false; add("New disk ID", false, SeeLog, e.Message); }
        }
        else add("New disk identity", true, "no partition table: nothing to change", "");

        if (to.IsFile)
        {
            foreach (var s in new[] { "Disk switched on", "Windows partition made bigger", "Start files written" }) add(s, true, "skipped (image file)", "");
            return;
        }

        // ---- Windows sees the copy as it now is
        var online = false;
        if (ok)
        {
            try
            {
                storage.Rescan();
                Thread.Sleep(Settle);
                if (storage.Again(to.Number) is { IsOffline: true }) storage.SetOffline(to.Number, false);
                if (storage.Again(to.Number) is { IsReadOnly: true }) storage.SetReadOnly(to.Number, false);
                online = storage.Again(to.Number) is { IsOffline: false, IsReadOnly: false };
                add("Disk switched on", online, online ? "done" : SeeLog, "");
            }
            catch (StorageException e) { add("Disk switched on", false, SeeLog, e.Message); }
        }
        if (Plan!.Windows is not { } w) return;
        if (!online)
        {
            add("Windows partition made bigger", false, "not done: the disk is not switched on", "");
            add("Start files written", false, "not done: the disk is not switched on", "");
            return;
        }

        // ---- Windows grows into the new space
        try
        {
            var part = Parts().First(p => p.Offset == w.Offset);
            if (storage.SupportedSize(to.Number, part.Number) is { } can && can.Max > part.Size + EffigiPlan.MiB)
            {
                storage.Resize(to.Number, part.Number, can.Max);
                var now = Parts().First(p => p.Offset == w.Offset).Size;
                add("Windows partition made bigger", now > part.Size, $"{Words.Size(part.Size)} to {Words.Size(now)}", "");
            }
            else add("Windows partition made bigger", true, "not needed (no room to grow)", "");
        }
        catch (Exception e) when (e is StorageException or InvalidOperationException) { add("Windows partition made bigger", false, SeeLog, e.Message); }

        StartFiles(w, add);
    }

    private IReadOnlyList<Partition> Parts() => storage.Read().FirstOrDefault(d => d.Number == to.Number)?.Partitions ?? [];

    /// <summary>The copy's own boot files: a fresh list of what it can start, with only the copy in it.</summary>
    private void StartFiles(EffigiPart windows, Action<string, bool, string, string> add)
    {
        var given = new List<(int Part, string Letter)>();
        var (root, moved) = ("", false);
        var uefi = old.Style == "GPT";
        try
        {
            string LetterOf(Partition p)
            {
                if (p.Letter.Length > 0) return p.Letter;
                storage.SetLetter(to.Number, p.Number, "", null);
                var l = Parts().FirstOrDefault(x => x.Offset == p.Offset)?.Letter ?? "";
                if (l.Length == 0) throw new StorageException("no free drive letter");
                given.Add((p.Number, l));
                return l;
            }
            var parts = Parts();
            var candidates = old.Parts.Where(p => p.Kind == "data" && p.IsNtfs)
                .OrderByDescending(p => p.Offset == windows.Offset)
                .Select(p => parts.FirstOrDefault(x => x.Offset == p.Offset))
                .OfType<Partition>()
                .ToList();
            if (candidates.Count == 0) { add("Start files written", false, "Windows or system partition not found on the copy", ""); return; }
            Partition? w = null;
            var wl = "";
            foreach (var c in candidates)
            {
                var l = LetterOf(c);
                if (!File.Exists(l + @":\Windows\System32\config\SYSTEM")) continue;
                (w, wl) = (c, l);
                break;
            }
            if (w is null) { add("Start files written", true, "no Windows on the copy: nothing to do", ""); return; }
            var s = uefi ? parts.FirstOrDefault(p => EffigiTable.KindOf(p.GptType, p.MbrType) == "efi") : parts.FirstOrDefault(p => p.IsActive) ?? w;
            if (s is null) { add("Start files written", false, "Windows or system partition not found on the copy", ""); return; }
            root = (s.Offset == w.Offset ? wl : LetterOf(s)) + @":\";
            moved = MoveOldBcd(root, uefi, Folder);
            var (code, said) = Bcdboot(wl + @":\Windows", $"/s {root.TrimEnd('\\')} /f {(uefi ? "UEFI" : "BIOS")} /c");
            var back = code != 0 && moved && RestoreOldBcd(root, uefi, Folder);
            add("Start files written", code == 0, code == 0 ? "done" : back ? "failed (the copy's old boot list was put back; open the log for details)" : SeeLog, $"bcdboot: exit {code} {said}");
        }
        catch (Exception e) when (e is StorageException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (moved) RestoreOldBcd(root, uefi, Folder);
            add("Start files written", false, SeeLog, e.Message);
        }
        finally
        {
            foreach (var (p, l) in given)
                try { storage.SetLetter(to.Number, p, l, ""); } catch (StorageException e) { Log($"the letter {l}: could not be taken away again: {e.Message}"); }
        }
    }

    private static string BcdDir(string root, bool uefi) => Path.Combine(root, uefi ? @"EFI\Microsoft\Boot" : "Boot");

    /// <summary>The copied boot list points at the From disk: it goes to the copy folder, and bcdboot makes a new one.</summary>
    internal static bool MoveOldBcd(string root, bool uefi, string folder)
    {
        var dir = BcdDir(root, uefi);
        var files = !Directory.Exists(dir) ? [] : Directory.GetFiles(dir, "BCD*").Where(f => Path.GetFileName(f) is var n && (n == "BCD" || n.StartsWith("BCD.LOG", StringComparison.OrdinalIgnoreCase))).ToList();
        if (files.Count == 0) return false;
        var kept = Directory.CreateDirectory(Path.Combine(folder, "bcd-old")).FullName;
        foreach (var f in files) CopyPlain(f, Path.Combine(kept, Path.GetFileName(f)));
        foreach (var f in files)
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
        }
        return true;
    }

    internal static bool RestoreOldBcd(string root, bool uefi, string folder)
    {
        try
        {
            var dir = Directory.CreateDirectory(BcdDir(root, uefi)).FullName;
            foreach (var f in Directory.GetFiles(Path.Combine(folder, "bcd-old"))) CopyPlain(f, Path.Combine(dir, Path.GetFileName(f)));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void CopyPlain(string from, string to)
    {
        if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
        File.Copy(from, to, true);
        File.SetAttributes(to, FileAttributes.Normal);
    }

    private static (int, string) RunBcdboot(string windows, string args)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "bcdboot.exe");
        using var p = Process.Start(new ProcessStartInfo(exe, $"{windows} {args}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = p.StandardError.ReadToEndAsync();
        var said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, (said + " " + error.Result).Trim());
    }

    /// <summary>The files on the copy that lie where the From disk could not be read.</summary>
    private (List<string> Lines, int Count, string Note) BadFiles()
    {
        var bad = EffigiRun.Common(Map!.Runs("-/*"), Plan!.Domain);
        if (bad.Count == 0) return ([], 0, "Every byte that was to be copied was read.");
        var (lines, count) = (new List<string>(), 0);
        using var m = Open(to, false);
        foreach (var p in old.Parts)
        {
            var mine = EffigiRun.Common(bad, [new(p.Offset, p.Offset + p.Size)]);
            if (mine.Count == 0) continue;
            lines.Add($"{p.Label}: {Words.Size(EffigiRun.Sum(mine))} could not be read.");
            if (!p.IsNtfs) { lines.Add("    not NTFS: the damaged files cannot be named."); continue; }
            var at = Plan.Move?.Index == p.Index ? Plan.Move.To : p.Offset;
            var files = EffigiNtfs.FilesOn(m, at, to.Sector, mine.Select(r => new EffigiRun(r.Start - p.Offset, r.End - p.Offset)).ToList());
            if (files is null) { lines.Add("    the file table of this partition could not be read, so the damaged files cannot be named."); continue; }
            if (files.Count == 0) lines.Add("    no file is stored there (free space or system data).");
            lines.AddRange(files.Select(f => "    " + f));
            count += files.Count;
        }
        var outside = EffigiRun.Sum(bad) - old.Parts.Sum(p => EffigiRun.Sum(EffigiRun.Common(bad, [new(p.Offset, p.Offset + p.Size)])));
        if (outside > 0) lines.Add($"Outside the partitions: {Words.Size(outside)} could not be read.");
        return (lines, count, "");
    }
}
