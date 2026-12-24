using System.Globalization;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>The questions TestDisk-I asks. Whatever is closed or cancelled is a no.</summary>
public interface ITdAsk
{
    /// <summary>OK or Cancel.</summary>
    bool Go(string question);

    /// <summary>Go on without a backup? Yes or no.</summary>
    bool WithoutBackup(string question);

    /// <summary>The table now and after, and Write or Cancel. True only when exactly this was typed; an image file asks for nothing.</summary>
    bool Write(string want);

    /// <summary>True only when exactly this was typed.</summary>
    bool Typed(string question, string want);

    string BackupFolder();
    string CopyFolder();
}

/// <summary>One sitting with TestDisk-I: the disk, the run that is going on, what was found, and what may be done with it.</summary>
public sealed class TdSession(IStorage storage, ITdAsk ask, string exe, string work, bool isPe)
{
    /// <summary>How a write came out.</summary>
    public sealed record Outcome(bool Ok, string Text);

    /// <summary>The table as it was before a write.</summary>
    public sealed record Saved(string Folder, bool CanRestore);

    public const string Missing = "TestDisk (testdisk_win.exe) is not on this PC, so nothing can be searched. Put Ianitor's build of it in the folder tools\\testdisk beside this program.";
    public const string OldBuild = "The TestDisk beside this program is an older build of Ianitor's that cannot do this. Put the newest one in the folder tools\\testdisk.";

    private static readonly string[] searches = ["quick", "deeper"];
    private static readonly string[] stoppable = ["quick", "deeper", "list", "listdeep", "partlist", "bsdry", "deleted", "deletedls", "copyfirst", "copydeep", "copypart", "copydel"];
    private static readonly string[] writes = ["write", "writedeep", "mendmbr", "bsfix", "mftfix"];

    private readonly TdDisks door = new(storage, isPe);
    private readonly List<Disk> images = [];
    private readonly Dictionary<string, TdBootState> boots = [];
    private readonly Dictionary<string, bool?> mfts = [];
    private readonly Dictionary<string, TdBoot> rebuilds = [];
    private Dictionary<int, DiskHealth> health = [];
    private Stick? stick;
    private bool readOnce;
    private string askedFolder = "";

    // What the run that is going on is for.
    private TdPart? part;
    private IReadOnlyList<TdPart> planned = [];
    private TdBoot? rebuild;
    private TdMft? repair;
    private string folder = "", guidNote = "", unsure = "";
    private (string Dest, bool Deleted) copying;
    private bool wentOffline;

    public string Exe => exe;
    public string Work => work;
    public IReadOnlyList<Disk> Disks { get; private set; } = [];
    public Disk? Cur { get; private set; }
    public HandOff? Hand { get; private set; }
    public bool Folded { get; set; }

    /// <summary>"idle", or the job that is running ("verify": reading back what was written).</summary>
    public string Step { get; private set; } = "idle";

    public TdRun? Run { get; private set; }
    public bool Busy => Step != "idle";

    /// <summary>Nothing may stop it now.</summary>
    public bool Writing => Step == "verify" || writes.Contains(Step);

    public bool CanStop => stoppable.Contains(Step);
    public bool Searching => searches.Contains(Step);

    /// <summary>"gpt" or "mbr"; <see cref="Guess"/> is what the disk shows.</summary>
    public string Table { get; private set; } = "gpt";

    public string Guess { get; private set; } = "";
    public bool SmartOk { get; set; }
    public string Kind { get; internal set; } = "";
    public int Seconds { get; internal set; }
    public IReadOnlyList<TdTick> Ticks { get; private set; } = [];
    public IReadOnlyList<TdFile>? Files { get; private set; }
    public string FilesFor { get; private set; } = "";
    public IReadOnlyList<TdFile>? Deleted { get; private set; }
    public string DeletedFor { get; private set; } = "";
    public HashSet<string> FileTicks { get; } = [];
    public HashSet<string> DeletedTicks { get; } = [];
    public Saved? Backup { get; internal set; }
    public Outcome? Done { get; internal set; }
    public string Note { get; private set; } = "";
    public bool NoteBad { get; private set; }

    /// <summary>The search behind <see cref="Result"/> was stopped early. A write searches the whole disk again and would find, and number, other partitions than these.</summary>
    public bool Partial { get; private set; }

    public TdLog? Result
    {
        get;
        internal set
        {
            field = value;
            Partial = false;
            Ticks = value is null ? [] : TdTable.Plan(value);
        }
    }

    public int Sector => Cur is { } d ? PartBackup.Target.Of(d).Sector : 512;

    private PartBackup.Target Target => PartBackup.Target.Of(Cur!);

    public void Say(string text, bool bad = false) => (Note, NoteBad) = (text, bad);

    /// <summary>A picture of the window: sample results, with nothing run and nothing written.</summary>
    public void Sample(TdLog? result, string kind = "quick", int seconds = 2, Saved? backup = null, Outcome? done = null, string step = "idle")
    {
        if (!storage.IsTest) throw new InvalidOperationException("Samples are for test disks.");
        (Result, Kind, Seconds, Backup, Done, Step) = (result, kind, seconds, backup, done, step);
    }

    // ---------------------------------------------------------------- the disks

    public string Why(Disk d) => door.Why(d, stick ??= Stick.Find(storage, Disks));

    /// <summary>Reads the disks. The first time, the disk the window was opened with is chosen, if it is the same one and may be used.</summary>
    public void Look(int number = -1, string key = "", string from = "")
    {
        var was = Cur;
        var note = "";
        try
        {
            Disks = [.. storage.Read(), .. images];
            stick = Stick.Find(storage, Disks);
            health = storage.Health().GroupBy(h => h.Number).ToDictionary(g => g.Key, g => g.First());
        }
        catch (Exception e) when (e is IOException or StorageException or System.Text.Json.JsonException or System.Management.ManagementException)
        {
            Disks = [];
            note = "Could not list the disks: " + e.Message;
        }
        Cur = null;
        if (!readOnce && number >= 0)
        {
            Hand = HandOff.Resolve(Disks, number, key, from, "search", Why);
            (Folded, Cur) = (Hand.Fold, Hand.Chosen);
        }
        else if (was is not null)
        {
            // Kept only when it is still the same disk and may still be used.
            var d = Disks.FirstOrDefault(x => TdDisks.IsImage(was) ? x.ImagePath == was.ImagePath : !TdDisks.IsImage(x) && x.Number == was.Number);
            if (d is null) note = $"Disk {was.Number} is not here any more. Choose the disk again.";
            else if (d.Key != was.Key) note = $"Disk {d.Number} is another disk now (a disk was plugged in or out). Choose the disk again.";
            else if (Why(d) is { Length: > 0 } why) note = Words.Refusal(d.Number, "search", why);
            else Cur = d;
        }
        readOnce = true;
        Reset();
        if (note.Length > 0) Say(note, true);
    }

    private void Reset()
    {
        (Step, Run, SmartOk, Result, Kind, Backup, Done) = ("idle", null, false, null, "", null, null);
        Say("");
        ForgetFiles();
        ForgetLooks();
        Guess = Cur is { } d && Why(d).Length == 0 ? TdSectors.TableKind(PartBackup.Target.Of(d)) : "";
        Table = Guess.Length > 0 ? Guess : "gpt";
        ExactCopy = Cur is { } c && Why(c).Length == 0 ? FindCopy(c) : null;
    }

    private void ForgetFiles()
    {
        (Files, FilesFor, Deleted, DeletedFor) = (null, "", null, "");
        FileTicks.Clear();
        DeletedTicks.Clear();
    }

    private void ForgetLooks()
    {
        boots.Clear();
        mfts.Clear();
        rebuilds.Clear();
    }

    public void Choose(int number)
    {
        if (Busy || Disks.FirstOrDefault(d => d.Number == number) is not { } d || Why(d).Length > 0) return;
        (Cur, Folded) = (d, true);
        Reset();
    }

    public void OpenImage(string path)
    {
        if (Busy) return;
        if (Regex.IsMatch(path, @"\.vhdx?$", RegexOptions.IgnoreCase))
        {
            Say("A .vhd or .vhdx is not a plain image. Convert it to an .img file in Effigi first, and open that file here.", true);
            return;
        }
        Disk d;
        try { d = TdDisks.OpenImage(path, 100 + images.Count); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("The image file could not be opened: " + e.Message, true); return; }
        if (images.Find(x => x.ImagePath == d.ImagePath) is { } same) d = same; else images.Add(d);
        (Cur, Folded) = (d, true);
        Look();
    }

    public (string Level, IReadOnlyList<string> Lines) Health(Disk d) => TdDisks.Health(d, TdDisks.IsFile(d) ? null : health.GetValueOrDefault(d.Number));

    public void SetTable(string table)
    {
        if (Busy || table == Table) return;
        (Table, Result, Files, Done) = (table, null, null, null);
    }

    /// <summary>Why a search may not start; nothing when it may.</summary>
    public string Gate => Cur is not { } d || Why(d).Length > 0 ? "TestDisk-I does not change this disk."
        : exe.Length == 0 ? Missing
        : door.Device(d).Length == 0 ? "TestDisk cannot reach this disk (disk numbers above 25)."
        : Health(d).Level == "warn" && !SmartOk ? "Choose \"Copy it first\" or \"Search anyway\" in step 1." : "";

    /// <summary>What other tools do with the disk meanwhile; our own run is not another tool.</summary>
    public (string Text, bool Wipe) InUseBy(Disk d) => TdDisks.IsFile(d) || Run is { } r && InUse.Notes(d).All(n => n.Pid == r.Pid) ? ("", false) : InUse.Reading(d, "search");

    /// <summary>Nothing when the disk is free to write, else the line that says by what it is not.</summary>
    private string TakenBy(Disk d) => !TdDisks.IsFile(d) && InUse.Writing(d) is { Length: > 0 } why ? Words.Refusal(d.Number, "change", why) : "";

    // ---------------------------------------------------------------- what was found

    public IReadOnlyList<TdPart> MissingParts => Result is { } r ? TdTable.NotIn(r.Proposed, r.Current) : [];

    public IReadOnlyList<TdTick> ToWrite => Ticks.Where(t => !t.InTable && t.On).ToList();

    /// <summary>The table after the write: what is in it now, and the ticked finds.</summary>
    public IReadOnlyList<TdPart> Planned => Ticks.Where(t => t.InTable || t.On).Select(t => t.Part).ToList();

    /// <summary>What the write would take out of the table.</summary>
    public IReadOnlyList<TdPart> Dropped => Result is { } r ? TdTable.NotIn(r.Current, Planned) : [];

    /// <summary>The partition's number in the disk's table, or 0.</summary>
    public int NumberOf(TdPart p) => Result?.Current.Find(c => c.Key == p.Key)?.No ?? 0;

    /// <summary>In the table, but not found by a search, since both its boot sectors are gone.</summary>
    public IReadOnlyList<TdPart> Unreadable => Result is { } r ? TdTable.NotIn(r.Current, r.Proposed).Where(p => p.MaybeNtfs && Boot(p) is { First: "bad", Backup: "bad" }).ToList() : [];

    public TdBootState Boot(TdPart p) => boots.TryGetValue(p.Key, out var b) ? b : boots[p.Key] = TdSectors.Boot(Target, p.Start, p.Size);

    public bool MftDiffers(TdPart p) => (mfts.TryGetValue(p.Key, out var m) ? m : mfts[p.Key] = TdSectors.MftDiffers(Target, p.Start, p.Size)) == true;

    public TdBoot? Rebuilt(TdPart p) => rebuilds.GetValueOrDefault(p.Key);

    public void LeaveRebuilt(TdPart p) => rebuilds.Remove(p.Key);

    // ---------------------------------------------------------------- jobs

    private bool Start(string job, int number = 1, IEnumerable<int>? drop = null, string copyTo = "", IEnumerable<string>? copy = null)
    {
        var d = Cur!;
        var writing = writes.Contains(job);
        try { Run = TdRun.Start(exe, door.Device(d), job, work, Table, number, drop, copyTo, copy); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (writing) LeaveOffline();
            Step = "idle";
            Say($"TestDisk could not be started: {e.Message.TrimEnd('.')}." + (writing ? " Nothing was written." : ""), true);
            return false;
        }
        Step = job;
        if (TdDisks.IsFile(d)) return true;
        var doing = job switch
        {
            "mendmbr" => "mending a boot sector on this disk", "bsfix" => "rebuilding a boot sector on this disk", "mftfix" => "mending the MFT on this disk",
            _ => Words.Doing(writing ? "writetable" : "search"),
        };
        // The note goes with the process that reads or writes the disk.
        try { InUse.Set("testdisk", d, doing, writing, Run.Pid); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }

    private void LeaveOffline()
    {
        if (Cur is { } d) door.Leave(d, wentOffline);
        wentOffline = false;
    }

    private void ClearNote(TdRun run)
    {
        if (Cur is { } d && !TdDisks.IsFile(d)) InUse.Clear("testdisk", d.Number, run.Pid);
    }

    public void Search(bool deeper = false)
    {
        if (Busy) return;
        if (Gate is { Length: > 0 } why) { Say(why, true); return; }
        Say("");
        Done = null;
        ForgetFiles();
        ForgetLooks();
        Start(deeper ? "deeper" : "quick");
    }

    /// <summary>A search is asked to stop and show what it found; anything else is stopped.</summary>
    public void StopRun()
    {
        if (!CanStop) return;
        if (Searching) Run?.AskToStop(); else Run?.Stop();
    }

    /// <summary>The window closes.</summary>
    public void Close()
    {
        if (Run is not { } run || Writing) return;
        run.Stop();
        ClearNote(run);
    }

    public void ShowFiles(TdPart p)
    {
        if (Busy || exe.Length == 0) return;
        var no = NumberOf(p);
        ForgetFiles();
        FilesFor = p.Key;
        // Before the table is written, TestDisk lists only the first find.
        if (no > 0) Start("partlist", no); else Start(Kind == "deeper" ? "listdeep" : "list");
    }

    public void ShowDeleted(TdPart p)
    {
        var no = NumberOf(p);
        if (no <= 0 || exe.Length == 0 || Busy) return;
        Say("");
        (Deleted, DeletedFor) = (null, p.Key);
        DeletedTicks.Clear();
        Start(p.Fs == "NTFS" ? "deleted" : "deletedls", no);
    }

    public void Copy(TdPart p, bool deleted)
    {
        if (Busy) return;
        var no = NumberOf(p);
        var byNumber = deleted && p.Fs == "NTFS";
        var some = deleted ? (Deleted ?? []).Where(f => DeletedTicks.Contains(f.Key)).ToList() : (Files ?? []).Where(f => FileTicks.Contains(f.Key)).ToList();
        if (some.Count == 0) return;
        if (!TdRun.CanCopy(exe)) { Say(OldBuild, true); return; }
        var to = ask.CopyFolder();
        if (to.Length == 0) return;
        if (CopyRefusal(Cur!, to) is { Length: > 0 } no2) { Say(no2, true); return; }
        Say("");
        copying = (to, deleted);
        Start(byNumber ? "copydel" : no > 0 ? "copypart" : Kind == "deeper" ? "copydeep" : "copyfirst", no, null, to, some.Select(f => byNumber ? f.Inode.ToString(CultureInfo.InvariantCulture) : "/" + f.Name));
    }

    /// <summary>A copy never goes to the disk that is read.</summary>
    internal static string CopyRefusal(Disk from, string to, IEnumerable<(int, string[])>? partitions = null)
    {
        if (TdDisks.IsImage(from)) return "";
        var on = TdDisks.DiskOf(to, partitions);
        return on == -1 ? "Nothing was copied: could not tell which disk that folder is on. Pick a folder on a drive with a letter, on another disk or on the stick."
            : on == from.Number ? "Nothing was copied: that folder is on the disk being read. Pick a folder on another disk or on the stick." : "";
    }

    /// <summary>A finished copy of this disk that is here: it can be searched instead.</summary>
    public TdCopy? ExactCopy { get; private set; }

    private TdCopy? FindCopy(Disk d)
    {
        var root = storage.IsTest ? Environment.GetEnvironmentVariable("IANITOR_TEST_COPIESROOT") ?? "" : Stick.Letters().FirstOrDefault() is { } l ? l + @":\ianitorpe\copies" : "";
        return TdCopy.Find(d, Disks.Where(x => Why(x).Length == 0), root);
    }

    public void SearchCopy(TdCopy copy)
    {
        if (Busy) return;
        if (copy.To is { } d) Choose(d.Number); else OpenImage(copy.Image);
        if (!NoteBad) Say($"Searching the copy now ({copy.Where}); the original is not read again.");
    }

    // ---------------------------------------------------------------- saving the table first

    private string StickBackups => !storage.IsTest && Stick.Letters().FirstOrDefault() is { } l ? l + @":\ianitorpe\partbackups" : "";

    private string BackupFolder()
    {
        if (storage.IsTest) return Path.Combine(work, "partbackups");
        if (StickBackups is { Length: > 0 } s) return s;
        if (askedFolder.Length > 0 && !OnCur(askedFolder)) return askedFolder;
        var f = ask.BackupFolder();
        if (f.Length > 0 && OnCur(f))
        {
            Say("Nothing was written: that folder is on the disk being changed, or its disk could not be told. Pick a folder on another disk.", true);
            return "";
        }
        return askedFolder = f;
    }

    private bool OnCur(string f) => Cur is { } d && !TdDisks.IsImage(d) && TdDisks.DiskOf(f) is { } on && (on < 0 || on == d.Number);

    public string BackupLine => "The table on the disk now is saved first, to " + (storage.IsTest ? Path.Combine(work, "partbackups") + "." : StickBackups is { Length: > 0 } s ? s + "." : "a folder you pick (no IanitorPE stick found).");

    /// <summary>The table is saved, or the user goes on without.</summary>
    private bool SaveTable(string reason, out Saved? saved)
    {
        saved = null;
        var why = "no folder was chosen for it";
        if (BackupFolder() is { Length: > 0 } dir)
        {
            var r = PartBackup.Save(Target, dir, reason);
            if (r.Ok)
            {
                saved = new(r.Folder, PartBackup.Verify(r.Folder) is { Ok: true, Info.Restore.Count: > 0 });
                return true;
            }
            why = Regex.Replace(r.Message, @"^Partition table NOT saved:\s*", "").TrimEnd('.');
        }
        return ask.WithoutBackup($"The partition table could not be saved first ({why}). Without a saved copy there is no way back: you cannot put the old table back if something goes wrong.\r\n\r\n{TdDisks.Line(Cur!)}\r\n\r\nContinue without a backup?");
    }

    /// <summary>Why nothing is written now; nothing when the way is free.</summary>
    private bool Refused()
    {
        var no = TakenBy(Cur!);
        if (no.Length == 0) no = door.MayWrite(Cur!);
        if (no.Length > 0) Say("Nothing was written. " + no, true);
        return no.Length > 0;
    }

    private bool Offline()
    {
        try { wentOffline = door.Enter(Cur!); return true; }
        catch (Exception e) { Say("Nothing was written: " + e.Message, true); return false; }
    }

    // ---------------------------------------------------------------- writing

    /// <summary>What is typed before a disk is written to. A file the user opened has no disk number.</summary>
    private string Want => TdDisks.IsFile(Cur!) ? "" : Cur!.Number.ToString(CultureInfo.InvariantCulture);

    private bool Sure(string question) => Want is { Length: > 0 } n ? ask.Typed($"{question}\r\n\r\n{TdDisks.Line(Cur!)}\r\n\r\nType the disk number to confirm.", n) : ask.Go(question);

    public void WriteTable()
    {
        if (Busy || Cur is null || Result is null || ToWrite.Count == 0) return;
        if (Partial) { Say("Nothing was written: the search was stopped early, so the table could become another one than the one shown. Search again and let it finish.", true); return; }
        if (TdTable.Overlap(Planned) is { Length: > 0 } both) { Say($"Nothing was written: {both} overlap, so both cannot be in the table. Untick one of them.", true); return; }
        var left = Ticks.Where(t => !t.InTable && !t.On).ToList();
        if (left.Exists(t => t.DropNo <= 0)) { Say("Nothing was written: this TestDisk cannot leave a find out of the table. Tick every find, or use the full TestDisk.", true); return; }
        if (Refused() || !ask.Write(Want)) return;
        if (!SaveTable("TestDisk-I: before writing the partition table", out var saved)) { Say("Nothing was written."); return; }
        // The question and the backup took time.
        if (Refused()) return;
        Backup = saved;
        planned = Planned;
        if (Offline()) Start(Kind == "deeper" ? "writedeep" : "write", 1, left.Select(t => t.DropNo));
    }

    public void MendBoot(TdPart p)
    {
        if (Busy || Cur is not { } d || Refused()) return;
        var dir = BackupFolder();
        if (dir.Length == 0) { if (!NoteBad) Say("Nothing was written: no folder was chosen for the saved sectors.", true); return; }
        folder = Path.Combine(dir, "bootsectors");
        if (!Sure($"Mend the boot sector of the NTFS partition {p.Called(Sector)}? NTFS keeps a backup copy of it in the partition's last sector; that copy is put over the broken one. Both are saved first, to {folder}.")) return;
        var no = NumberOf(p);
        if (Table == "gpt" || no == 0)
        {
            // TestDisk's scripts do not reach a GPT disk's broken boot sector.
            var x = Noted(d, "mending a boot sector on this disk", () => TdSectors.MendBoot(door, d, p.Start, p.Size, folder));
            ForgetLooks();
            Done = new(x.Ok, x.Message);
            if (x.Ok) Start("quick");
            return;
        }
        try { TdSectors.SaveBoot(Target, p.Start, p.Size, folder); }
        catch (Exception e) { Say("Nothing was written: " + e.Message, true); return; }
        part = p;
        if (Offline()) Start("mendmbr", no);
    }

    /// <summary>TestDisk works out a new boot sector and lists the files with it. Nothing is written.</summary>
    public void Rebuild(TdPart p)
    {
        if (Busy) return;
        var no = NumberOf(p);
        if (no <= 0 || exe.Length == 0) { Say("Nothing was written: TestDisk can only rebuild the boot sector of a partition that is in the partition table.", true); return; }
        // It came to TestDisk's scripts for GPT disks together with the copying.
        if (Table == "gpt" && !TdRun.CanCopy(exe)) { Say(OldBuild, true); return; }
        Say("");
        LeaveRebuilt(p);
        part = p;
        Start("bsdry", no);
    }

    public void WriteRebuilt(TdPart p)
    {
        if (Busy || Cur is null || Rebuilt(p) is not { CanWrite: true } plan) return;
        var no = NumberOf(p);
        if (no <= 0 || exe.Length == 0) { Say("Nothing was written: the partition is not in the partition table.", true); return; }
        if (Refused()) return;
        var dir = BackupFolder();
        if (dir.Length == 0) { if (!NoteBad) Say("Nothing was written: no folder was chosen for the saved sectors.", true); return; }
        folder = Path.Combine(dir, "bootsectors");
        if (!Sure($"{plan.Text}\r\n\r\nWrite this boot sector, and its backup copy, on the partition {p.Called(Sector)}? The partition table is saved first, and the old boot sectors to {folder}. The disk is taken offline while it is written, and checked after.")) return;
        if (!SaveTable("TestDisk-I: before rebuilding a boot sector", out var saved)) { Say("Nothing was written."); return; }
        if (Refused()) return;
        Backup = saved;
        try { TdSectors.SaveBoot(Target, p.Start, p.Size, folder, "before-rebuild", "backup-before-rebuild"); }
        catch (Exception e) { Say("Nothing was written: " + e.Message, true); return; }
        if (!Offline()) return;
        Say("");
        (part, rebuild) = (p, plan);
        Start("bsfix", no);
    }

    /// <summary>TestDisk looks which of the MFT's two copies is sound. The question comes when it has answered.</summary>
    public void MendMft(TdPart p)
    {
        if (Busy || Cur is null || Refused()) return;
        var no = NumberOf(p);
        if (no <= 0 || exe.Length == 0) { Say("Nothing was written: TestDisk can only mend the MFT of a partition that is in the partition table.", true); return; }
        var dir = BackupFolder();
        if (dir.Length == 0) { if (!NoteBad) Say("Nothing was written: no folder was chosen for the saved copies.", true); return; }
        folder = Path.Combine(dir, "mft");
        part = p;
        Start("mftdry", no);
    }

    private void MftAnswered(TdMft plan)
    {
        var p = part!;
        if (!plan.CanFix) { Say(plan.Text, true); ForgetLooks(); return; }
        if (!Sure($"{plan.Text}\r\n\r\nMend the MFT of the NTFS partition {p.Called(Sector)}? The partition table and both MFT areas are saved first (the areas to {folder}). The disk is taken offline while it is written, and checked after.")) return;
        if (!SaveTable("TestDisk-I: before mending the MFT", out var saved)) { Say("Nothing was written."); return; }
        if (Refused()) return;
        Backup = saved;
        try
        {
            TdSectors.SaveMft(Target, p.Start, plan, folder);
            wentOffline = door.Enter(Cur!);
        }
        catch (Exception e) { Say($"The MFT could not be mended: {e.Message.TrimEnd('.')}. Nothing was written.", true); return; }
        repair = plan;
        Start("mftfix", NumberOf(p));
    }

    public void PutBack()
    {
        if (Busy || Cur is not { } d || Backup is not { CanRestore: true } b || Refused()) return;
        var typed = false;
        if (!TdDisks.IsImage(d) && d.Serial.Trim().Length == 0)
        {
            var gb = Math.Round(d.Size / (double)(1 << 30)).ToString(CultureInfo.InvariantCulture);
            if (!ask.Typed($"This disk reports no serial number, so TestDisk-I cannot be sure it is the same disk. Type its size in GB ({gb}) to put the old table back.\r\n\r\n{TdDisks.Line(d)}\r\n\r\nWindows no longer shows partitions that are not in the old table. The files are not touched, and the table as it is now is saved first.", gb)) return;
            typed = true;
        }
        else if (!Sure("Put the old partition table back on this disk? Windows no longer shows partitions that are not in the old table. The files are not touched, and the table as it is now is saved first.")) return;
        if (Refused()) return;
        var r = Noted(d, Words.Doing("restore"), () => PartBackup.Restore(b.Folder, Target, storage, typed));
        Done = new(r.Ok, r.Message);
        Backup = null;
        if (r.Ok) Start("quick");
    }

    private static T Noted<T>(Disk d, string doing, Func<T> work) => TdDisks.IsFile(d) ? work() : InUse.During("testdisk", d, doing, work);

    // ---------------------------------------------------------------- a run has ended

    /// <summary>Called now and then. True when a run has ended, and everything must be shown anew.</summary>
    public bool Tick()
    {
        if (Run is not { } run || run.State == "running") return false;
        Ended(run, run.State);
        return true;
    }

    private void Ended(TdRun run, string state)
    {
        var step = Step;
        (Step, Run) = ("idle", null);
        ClearNote(run);
        if (writes.Contains(step)) LeaveOffline();
        var log = TdLog.Read(run.Log);
        var seconds = (int)(DateTime.Now - run.Started).TotalSeconds;
        var why = state switch
        {
            "timeout" => "TestDisk took too long and was stopped.",
            "stopped" => "Stopped.",
            _ => log.SyntaxError.Length > 0 || !log.Exited ? $"TestDisk did not finish as expected ({string.Join(' ', log.Errors)} Its log: {run.Log})." : "",
        };
        var stopped = state == "stopped";
        switch (step)
        {
            case "quick" or "deeper":
                if (why.Length > 0) { Say(why, !stopped); break; }
                (Result, Kind, Seconds) = (log, step, seconds);
                if (run.StopAsked is null) break;
                Partial = true;
                Say("You stopped the search early. This is what TestDisk had found so far; a partition further on the disk may be missing. To write the table, let a search finish first.");
                break;
            case "list" or "listdeep" or "partlist":
                if (why.Length > 0) { Say(why, !stopped); FilesFor = ""; break; }
                Files = log.Files;
                if (Files.Count > 0) break;
                var problem = TdLog.Problem(run.Log);
                Say("TestDisk listed no files" + (problem.Length > 0 ? ": " + problem : ". The partition may be empty, or TestDisk could not read it.") + " Its log: " + run.Log, problem.Length > 0);
                break;
            case "deleted" or "deletedls":
                if (why.Length > 0) { Say(why, !stopped); DeletedFor = ""; break; }
                // All that NTFS's own list holds was deleted; another listing marks them.
                Deleted = step == "deleted" ? log.Files.Concat(log.Deleted).Where(f => !f.Folder).ToList() : log.Deleted;
                break;
            case "copyfirst" or "copydeep" or "copypart" or "copydel":
                Copied(TdCopied.Read(run.Log), state, why, run.Log);
                break;
            case "write" or "writedeep":
                Wrote(log, why);
                break;
            case "verify":
                Verified(log, why, seconds);
                break;
            case "mendmbr":
                ForgetLooks();
                var now = Boot(part!);
                Done = now.First == "ok" ? new(true, $"Boot sector mended from its backup copy (TestDisk) and checked. The old one is saved in {folder}.")
                    : new(false, $"The boot sector is still not sound ({now.Why}). {why} The old one is saved in {folder}. Use the full TestDisk.");
                Start("quick");
                break;
            case "bsdry":
                if (state is "stopped" or "timeout") { Say(why + " Nothing was written."); break; }
                var plan = rebuilds[part!.Key] = TdBoot.Read(run.Log, Sector);
                if (!plan.CanWrite) Say($"{plan.Text} Its log: {run.Log}", true);
                break;
            case "bsfix":
                ForgetLooks();
                var boot = Boot(part!);
                Done = boot is { First: "ok", Backup: "ok" } && TdBoot.Read(run.Log, Sector).Written ? new(true, $"Boot sector rebuilt and read back: it and its backup copy are sound now ({rebuild!.Text.TrimEnd('.')}). The old ones are saved in {folder}.")
                    : new(false, $"The boot sector was not rebuilt: {(boot.First != "ok" ? $"it is still not sound ({boot.Why})." : boot.Backup != "ok" ? "its backup copy is still not sound." : "TestDisk did not say it wrote one.")} {(why.Length > 0 ? why + " " : "")}The old ones are saved in {folder}. Use the full TestDisk.");
                Start("quick");
                break;
            case "mftdry":
                MftAnswered(state == "done" ? TdMft.Read(run.Log) : new("failed", Said: "TestDisk took too long and was stopped."));
                break;
            case "mftfix":
                ForgetLooks();
                var ran = TdMft.Read(run.Log);
                if (why.Length > 0 && ran.Kind is not ("fixed-mft" or "fixed-mirror")) ran = new("unsure", Said: why);
                var (ok, text) = MftMended(repair!, ran, TdSectors.MftDiffers(Target, part!.Start, part.Size), folder);
                if (ok) { Done = new(true, text); Say(""); }
                else Say(text, true);
                break;
        }
    }

    private void Copied(TdCopied c, string state, string why, string log)
    {
        if (state is "stopped" or "timeout") { Say($"{why} Some files may have been copied to {copying.Dest}."); return; }
        if (c.NoList || !c.Done) { Say($"Nothing was copied: TestDisk did not do the copy. {why} Its log: {log}", true); return; }
        var bad = c.Failed + c.NotFound;
        Say($"Copied {c.Ok} file{(c.Ok == 1 ? "" : "s")} to {copying.Dest}." + (bad > 0 ? $" {bad} could not be copied{(c.Bad.Count > 0 ? $" ({string.Join(", ", c.Bad.Take(5))})" : "")}. Its log: {log}" : "")
            + (copying.Deleted ? " A deleted file whose space was used again comes back damaged: open the copies to check them." : ""), bad > 0);
    }

    private void Wrote(TdLog log, string why)
    {
        (guidNote, unsure) = ("", why);
        if (!log.Wrote && why.Length == 0) { Done = new(false, "The table was not written."); return; }
        if (log.Wrote && Table == "gpt")
        {
            var g = Noted(Cur!, Words.Doing("writetable"), () => TdSectors.FreshGuid(door, Cur!, Backup?.Folder ?? ""));
            if (g.Changed || !g.Ok) guidNote = " " + g.Message;
        }
        // TestDisk may have been cut off before, during or after the writing: only the disk can tell.
        Done = why.Length == 0 ? new(true, "TestDisk wrote the table. Reading the disk again to check it.") : new(false, "It is not sure whether the table was written. Reading the disk again to see. " + why);
        if (Start("quick")) Step = "verify";
    }

    private void Verified(TdLog log, string why, int seconds)
    {
        if (why.Length > 0) { Done = new(false, (unsure.Length > 0 ? $"It is not sure whether the table was written ({unsure.TrimEnd('.')}), and" : "TestDisk wrote the table, but") + " the disk could not be read again to check it. " + why); return; }
        (Result, Kind, Seconds) = (log, "quick", seconds);
        var lost = TdTable.NotIn(planned, log.Current).Count;
        Done = unsure.Length > 0 ? new(lost == 0, (lost > 0 ? $"The table was not written, or only in part: read again, it does not hold every partition it was to write ({lost} missing). If the disk's table is not as it was before, you can put the old one back. "
                : "Read again, the partition table holds every partition TestDisk was to write, though TestDisk did not end as it should. Check that Windows sees them; if not, you can put the old table back. ") + unsure + guidNote)
            : lost > 0 ? new(false, $"TestDisk wrote a table, but read again it does not hold every partition it was to write ({lost} missing). You can put the old table back.{guidNote}")
            : new(true, "Written and read back: the partition table now holds every partition TestDisk found. Restart the PC from its own disk to check that Windows sees them." + guidNote);
    }

    /// <summary>The repair that ran must be the one that was shown, and the two copies must now be the same.</summary>
    internal static (bool Ok, string Text) MftMended(TdMft shown, TdMft ran, bool? differs, string saved)
    {
        if (ran.Kind == "unsure") return (false, $"It is not sure whether the MFT was mended: {ran.Said.TrimEnd('.')}. Read again, the MFT and its mirror copy {(differs == false ? "are the same" : "differ")}. The old ones are saved in {saved}.");
        if (ran.Kind is not ("fixed-mft" or "fixed-mirror")) return (false, $"The MFT was not mended: {(ran.Said.Length > 0 ? ran.Said.TrimEnd('.') : "TestDisk did not say it fixed anything")}. The old MFT and mirror are saved in {saved}.");
        if (ran.Kind != (shown.Kind == "fix-mirror" ? "fixed-mirror" : "fixed-mft")) return (false, $"TestDisk made a different repair than the one shown; the old MFT and mirror are saved in {saved}.");
        return differs == false ? (true, $"MFT mended and read back OK: the MFT and its mirror copy are the same now. The old ones are saved in {saved}.")
            : (false, $"TestDisk said it mended the MFT, but the two copies still differ when read again. The old ones are saved in {saved}.");
    }

    // ---------------------------------------------------------------- what it says meanwhile

    public string BusyText(TdProgress? p)
    {
        var s = Run is { } run ? (int)(DateTime.Now - run.Started).TotalSeconds : 0;
        string At() => string.Create(CultureInfo.InvariantCulture, $"{p!.What}: sector {p.At:N0} of {p.Of:N0} · ");
        var left = p is { Eta: >= 0 } ? $", about {TdRun.Span(p.Eta)} left" : "";
        if (p is { Phase: "rebuild-bs" }) return At() + TdRun.Span(s) + left;
        if (p is { Found: >= 0 } && Searching) return $"{At()}{p.Found} partition{(p.Found == 1 ? "" : "s")} found so far · {TdRun.Span(s)}" + (Run?.StopAsked is not null ? ", stopping" : left);
        var what = Step switch
        {
            "quick" => "Quick search",
            "deeper" => "Deeper search (it reads the whole disk; this can take hours on a big disk)",
            "list" => "Reading the files of the first find",
            "listdeep" => "Searching deeper again, then reading the files of the first find",
            "partlist" => "Reading the files",
            "write" => "Writing the partition table",
            "writedeep" => "Searching deeper again (as before), then writing the table",
            "verify" => "Reading the disk again to check the table",
            "mendmbr" => "Mending the boot sector (TestDisk)",
            "bsdry" => "Working out a new boot sector (TestDisk); nothing is written",
            "bsfix" => "Writing the rebuilt boot sector (TestDisk)",
            "mftdry" => "Checking the MFT and its mirror copy (TestDisk); nothing is written",
            "mftfix" => "Mending the MFT (TestDisk)",
            "deleted" => "Listing the deleted files (this reads the whole file index; nothing is written)",
            "deletedls" => "Listing the files, deleted ones included",
            "copydeep" => "Searching deeper again, then copying the ticked files",
            "copydel" => "Copying the ticked deleted files (nothing is written to this disk)",
            _ => "Copying the ticked files (nothing is written to this disk)",
        };
        return $"{what}, {s} s" + (p is null ? "" : $"  -  {p.Percent} %");
    }
}
