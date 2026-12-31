using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>This PC and this program's own folder.</summary>
public static class Pc
{
    public static bool IsAdmin
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>This is the rescue stick's Windows. It decides which disks may be written, so the environment is never asked; anything that cannot be read counts as no.</summary>
    public static bool IsPe { get; } = LooksLive();

    private static bool LooksLive()
    {
        try
        {
            using var control = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control");
            using var mini = control?.OpenSubKey("MiniNT");
            return WipeTarget.IsLive(mini is not null, control?.GetValue("SystemStartOptions") as string ?? "", Environment.SystemDirectory);
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What this program keeps on an installed PC: logs, reports, copies and scans. The program puts the one in Roda's folder here before it opens a window.</summary>
    public static string OwnFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spoke-Generalmajor");

    /// <summary>Where logs go: the rescue stick's own folder when one is plugged in, else this program's.</summary>
    public static string LogDir
    {
        get
        {
            if (Environment.GetEnvironmentVariable("GENERALMAJOR_LOGS") is { Length: > 0 } test) return test;
            if (IsPe && Stick.Letters().FirstOrDefault() is { } l) return l + @":\ianitorpe\logs";
            return Path.Combine(OwnFolder, "logs");
        }
    }

    /// <summary>Adds one line of detail, and gives the log's path.</summary>
    public static string Log(string file, string text)
    {
        var p = Path.Combine(LogDir, file);
        try
        {
            Directory.CreateDirectory(LogDir);
            File.AppendAllText(p, $"{DateTime.Now:s}  {text}\r\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return p;
    }

    /// <summary>A Windows found on a drive: its letter and, where it can be told, its computer name.</summary>
    public static string WindowsLine(Disk disk)
    {
        if (disk.WindowsLine.Length > 0) return disk.WindowsLine;
        var found = new List<string>();
        foreach (var l in disk.Letters.Where(l => l != "X"))
        {
            try { if (!File.Exists(l + @":\Windows\System32\ntoskrnl.exe")) continue; } catch (IOException) { continue; }
            found.Add($"Windows found on {l}:" + (disk.IsBoot || disk.IsSystem ? "" : OfflineHive.ComputerName(l) is { Length: > 0 } n ? ", computer name " + n : ""));
        }
        return string.Join("; ", found);
    }
}

/// <summary>The computer name of a Windows that is not running, read once from a copy of its registry file: Windows may write to a registry file it loads.</summary>
internal static class OfflineHive
{
    private static readonly Dictionary<string, string> names = [];

    public static string ComputerName(string letter)
    {
        if (!Pc.IsAdmin) return "";
        lock (names)
        {
            if (names.TryGetValue(letter, out var known)) return known;
            var key = @"HKLM\GeneralmajorDS" + letter;
            var name = "";
            var dir = Directory.CreateTempSubdirectory("generalmajor-hive").FullName;
            try
            {
                if (CopyTo(dir, letter + @":\Windows\System32\config") && Run($"load {key} \"{dir}\\SYSTEM\"", out _))
                {
                    if (Run($@"query {key}\ControlSet001\Control\ComputerName\ComputerName /v ComputerName", out var said)) name = Regex.Match(said, @"ComputerName\s+REG_SZ\s+(\S.*)").Groups[1].Value.Trim();
                    Run("unload " + key, out _);
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            return names[letter] = name;
        }
    }

    /// <summary>With its logs: a Windows that was not shut down cleanly has its last changes there.</summary>
    internal static bool CopyTo(string dir, string config)
    {
        try
        {
            foreach (var f in new[] { "SYSTEM", "SYSTEM.LOG1", "SYSTEM.LOG2" })
                if (f == "SYSTEM" || File.Exists(Path.Combine(config, f))) File.Copy(Path.Combine(config, f), Path.Combine(dir, f));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Run(string args, out string said)
    {
        said = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("reg.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            said = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>The one rule for which disk is the IanitorPE stick.</summary>
public sealed class Stick
{
    private readonly HashSet<string> letters;
    private readonly HashSet<int> fake;
    private readonly string source;

    private Stick(IEnumerable<string> letters, string source, IEnumerable<int> fake) => (this.letters, this.source, this.fake) = ([.. letters], source, [.. fake]);

    /// <summary>Every drive that holds a stick's mark, C: last, never X:.</summary>
    public static IEnumerable<string> Letters()
    {
        foreach (var c in "DEFGHIJKLMNOPQRSTUVWYZC")
            if (File.Exists(c + @":\ianitorpe\stick.id") || File.Exists(c + @":\w11ppi\stick.id")) yield return c.ToString();
    }

    public static Stick Find(IStorage storage, IReadOnlyList<Disk> disks)
    {
        if (storage.IsTest) return new([], "", disks.Where(d => d.Stick).Select(d => d.Number));
        var v = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", "PEBootRamdiskSourceDrive", null) as string;
        return new(Letters(), v is { Length: > 0 } ? v[..1].ToUpperInvariant() : "", []);
    }

    /// <summary>"stick", "source" (the PE was started from it), "running" (it holds X:), or nothing.</summary>
    public string Where(Disk d) => fake.Contains(d.Number) || d.Letters.Any(letters.Contains) ? "stick" : source.Length > 0 && d.Letters.Contains(source) ? "source" : d.Letters.Contains("X") ? "running" : "";

    public static string LetterOn(Disk d) => Letters().FirstOrDefault(l => d.Letters.Contains(l)) ?? "";

    /// <summary>A warning when a change hits the stick itself.</summary>
    public string Warning(Disk disk, Partition? part = null)
    {
        if (letters.Count == 0) return "";
        if (part is not null && letters.Contains(part.Letter)) return $"WARNING: this is the IanitorPE stick's own drive ({part.Letter}:). Changing it removes the rescue tools, the logs and the certificates on it.";
        return disk.Letters.FirstOrDefault(letters.Contains) is { } l ? $"WARNING: this disk is the IanitorPE stick (its drive {l}:). Changing it can stop the stick from starting." : "";
    }
}

/// <summary>The notes by which the disk tools tell each other that a disk is in use: one small file for each disk and tool.</summary>
public static class InUse
{
    public sealed record Note(string Tool, string ToolName, string Doing, bool Writes, int Number, string UniqueId, string Serial, int Pid, string Since)
    {
        internal DateTime? At => DateTime.TryParse(Since, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime() : null;
        internal bool Wipe => Tool == "footgun" || Doing.StartsWith("wiping", StringComparison.Ordinal);
        internal string Said => $"{(string.IsNullOrEmpty(ToolName) ? Words.Tool(Tool) : ToolName)} is {Doing}" + (At is { } t ? $" (since {t.ToString(t.Date == DateTime.Today ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture)})" : "");
    }

    private sealed record Changed(string Tool, int Number, string When);

    /// <summary>The same folder as Ianitor's own tools, so that the two respect each other.</summary>
    public static string Dir => Environment.GetEnvironmentVariable("IANITOR_INUSE_DIR") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "ianitor-inuse");

    private static string FileOf(string tool, int number) => Path.Combine(Dir, $"disk{number}-{tool}.json");

    private static void Put(string file, object value)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value));
        Again(() => File.Move(file + ".tmp", file, true));
    }

    /// <summary>Another window may be reading the note this very moment.</summary>
    private static void Again(Action work)
    {
        for (var i = 0; ; i++)
            try { work(); return; }
            catch (Exception e) when (i < 20 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(15); }
    }

    public static void Set(string tool, Disk disk, string doing, bool writes, int pid = 0) =>
        Put(FileOf(tool, disk.Number), new Note(tool, Words.Tool(tool), doing, writes, disk.Number, disk.UniqueId.Trim(), disk.Serial.Trim(), pid == 0 ? Environment.ProcessId : pid, DateTime.Now.ToString("o")));

    public static void Clear(string tool, int number, int pid = 0)
    {
        var f = FileOf(tool, number);
        try
        {
            if (File.Exists(f) && Parse(f)?.Pid == (pid == 0 ? Environment.ProcessId : pid)) Again(() => File.Delete(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Note? Parse(string file)
    {
        try
        {
            using var s = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return JsonSerializer.Deserialize<Note>(s.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static bool Alive(Note n)
    {
        try
        {
            using var p = Process.GetProcessById(n.Pid);
            // A number used again by a newer program is not the one that wrote the note.
            try { return n.At is not { } at || p.StartTime <= at.AddSeconds(2); } catch (System.ComponentModel.Win32Exception) { return true; }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    public static IReadOnlyList<Note> Notes(Disk? disk = null, bool own = false)
    {
        var all = new List<Note>();
        if (!Directory.Exists(Dir)) return all;
        foreach (var f in Directory.GetFiles(Dir, "disk*.json"))
        {
            if (Parse(f) is not { } n) continue;
            if (!Alive(n)) { try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } continue; }
            if (!own && n.Pid == Environment.ProcessId) continue;
            if (disk is not null)
            {
                if (n.Number != disk.Number) continue;
                var (u, s) = (disk.UniqueId.Trim(), disk.Serial.Trim());
                if (u.Length > 0 && !string.IsNullOrEmpty(n.UniqueId)) { if (u != n.UniqueId) continue; }
                else if (s.Length > 0 && !string.IsNullOrEmpty(n.Serial) && s != n.Serial) continue;
            }
            all.Add(n);
        }
        return all;
    }

    /// <summary>Nothing when the disk is free; else why a tool that writes must wait.</summary>
    public static string Writing(Disk disk) => Notes(disk) is { Count: > 0 } n ? $"In use: {string.Join("; ", n.Select(x => x.Said))}. Wait until it has finished." : "";

    /// <summary>For a tool that only reads: a warning, which is red when the disk is being wiped.</summary>
    public static (string Text, bool Wipe) Reading(Disk disk, string word = "")
    {
        var n = Notes(disk);
        if (n.Count == 0) return ("", false);
        var (wipe, other) = (n.Where(x => x.Wipe).ToList(), n.Where(x => !x.Wipe).ToList());
        if (wipe.Count > 0)
            return ($"{string.Join("; ", wipe.Select(x => x.Said))}: {(word.Length > 0 ? "what you " + word : "what is read")} will be partly or wholly erased." + (other.Count > 0 ? $" Also in use: {string.Join("; ", other.Select(x => x.Said))}." : ""), true);
        return ($"In use: {string.Join("; ", n.Select(x => x.Said))}. You can go on" + (n.Any(x => x.Writes) ? ", but what is read may change while it works." : "; both will be slower."), false);
    }

    /// <summary>The note is written first and always taken away again.</summary>
    public static T During<T>(string tool, Disk disk, string doing, Func<T> work)
    {
        var noted = false;
        try { Set(tool, disk, doing, true); noted = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { return work(); }
        finally { if (noted) Clear(tool, disk.Number); }
    }

    /// <summary>"A disk was changed", for a window that shows the disks meanwhile.</summary>
    public static void SayChanged(string tool, int number)
    {
        try { Put(Path.Combine(Dir, "changed-disks.json"), new Changed(tool, number, DateTime.Now.ToString("o"))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static (string Tool, int Number)? ChangedSince(DateTime since)
    {
        try
        {
            var f = Path.Combine(Dir, "changed-disks.json");
            return File.Exists(f) && JsonSerializer.Deserialize<Changed>(File.ReadAllText(f)) is { } c && DateTime.TryParse(c.When, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) && t.ToLocalTime() > since ? (c.Tool, c.Number) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>The one rule for a disk a tool was opened with.</summary>
public sealed record HandOff(int Asked, string State, Disk? Chosen = null, string Why = "", string Line = "", bool Bad = false, bool Fold = false)
{
    public static HandOff Resolve(IReadOnlyList<Disk> disks, int number, string key, string from, string doing, Func<Disk, string> why)
    {
        if (number < 0) return new(number, "none");
        var who = from.Length > 0 ? Words.Tool(from) : "";
        if (disks.FirstOrDefault(x => x.Number == number) is not { } d) return new(number, "missing", Line: $"Disk {number}{(who.Length > 0 ? $" (asked for by {who})" : "")} is not here any more.", Bad: true);
        if (key.Length > 0 && d.KeyArg != key)
        {
            var w = $"Disk {number} is not the disk {(who.Length > 0 ? who + " meant" : "you came with")} any more (a disk was plugged in or out).";
            if (disks.FirstOrDefault(x => x.KeyArg == key) is { } there) w += $" It is disk {there.Number} now.";
            return new(number, "changed", Why: w, Line: w, Bad: true, Fold: true);
        }
        if (why(d) is { Length: > 0 } no) return new(number, "refused", Why: no, Line: Words.Refusal(number, doing, no), Bad: true, Fold: true);
        return new(number, "chosen", d, Line: $"Disk {number} was chosen{(who.Length > 0 ? " in " + who : "")}. Compare its card with the real drive. \"Change disk...\" shows the other disks.", Fold: true);
    }
}

/// <summary>What changed between two looks at the disks.</summary>
public static class Difference
{
    /// <summary>The same disk under its new number, or -1 when it is gone.</summary>
    public static int Follow(IReadOnlyList<Disk> before, IReadOnlyList<Disk> after, int number) =>
        before.FirstOrDefault(d => d.Number == number) is { } old ? after.FirstOrDefault(d => d.Key == old.Key)?.Number ?? -1 : -1;

    /// <summary>One line for each disk, those with a new number first.</summary>
    public static IReadOnlyList<string> Lines(IReadOnlyList<Disk> before, IReadOnlyList<Disk> after)
    {
        static string Name(Disk d, bool size) => $"Disk {d.Number}" + (string.Join(", ", new[] { d.Model, size && d.Size > 0 ? Words.Size(d.Size) : "" }.Where(x => x.Length > 0)) is { Length: > 0 } s ? $" ({s})" : "");
        var rows = new List<(int Rank, int N, string Text)>();
        foreach (var d in after)
        {
            if (before.FirstOrDefault(o => o.Key == d.Key) is not { } o) { rows.Add((2, d.Number, Name(d, true) + ": was plugged in")); continue; }
            var f = new List<string>();
            if (o.Number != d.Number) f.Add("was disk " + o.Number);
            if (o.Partitions.Count != d.Partitions.Count) f.Add(d.Partitions.Count switch { 0 => "now no partitions", 1 => "now 1 partition", var n => $"now {n} partitions" });
            if (o.IsOffline != d.IsOffline) f.Add(d.IsOffline ? "went offline" : "is online again");
            if (o.NoMedia && !d.NoMedia) f.Add("now holds a card or disk of " + Words.Size(d.Size));
            else if (!o.NoMedia && d.NoMedia) f.Add("is empty now (the card or disk was taken out)");
            if (f.Count > 0) rows.Add((o.Number != d.Number ? 0 : 1, d.Number, $"{Name(d, false)}: {string.Join(", ", f)}"));
        }
        rows.AddRange(before.Where(o => after.All(d => d.Key != o.Key)).Select(o => (3, o.Number, Name(o, true) + ": was removed")));
        return rows.OrderBy(r => r.Rank).ThenBy(r => r.N).Select(r => r.Text).ToList();
    }

    public static string Summary(IReadOnlyList<string> lines, string why) => lines.Count == 0 ? why.Length > 0 ? why + " Disks read again: nothing changed." : ""
        : $"{why} Disks read again: {lines.Count}{(lines.Count == 1 ? " change" : " changes")}, listed at the top.".Trim();
}

/// <summary>The buttons that open the other disk tools, and why one cannot be used on a disk.</summary>
public static class Hub
{
    public sealed record Tool(string Name, string Text, string Icon, string Doing);

    public sealed record Entry(Tool Tool, string Why, string Line);

    /// <summary>Wipe is last, in red: the one that destroys.</summary>
    public static readonly IReadOnlyList<Tool> Tools =
    [
        new("diskspace", "Disk content...", "space", "use"), new("effigi", "Copy to a new disk...", "copy", "copy"), new("fakecheck", "Fake drive check...", "check", "test"),
        new("testdisk", "Find lost partitions...", "find", "search"), new("unformat", "Recover formatted disk...", "recover", "search"), new("footgun", "Wipe this disk...", "wipe", "wipe"),
    ];

    public const string NoLetter = "No partition on this disk has a drive letter. Click one and press Assign letter first.";
    public const string StickLogs = "This is the IanitorPE stick: Ianitor writes its logs and certificates there.";

    public static string Why(Disk d, string tool, Stick stick, bool isPe)
    {
        var where = stick.Where(d);
        return tool switch
        {
            "footgun" => where.Length > 0 ? Words.Why(where) : d.IsBoot || d.IsSystem ? Words.Why("system") : !isPe && d.BusType != "File Backed Virtual" ? Words.Why("outside", "wipe") : d.NoMedia ? Words.Why("nomedia") : InUse.Writing(d),
            "fakecheck" => where == "stick" ? Words.Why("stick") : d.NoMedia ? Words.Why("nomedia") : InUse.Writing(d),
            "effigi" when where.Length > 0 => Words.Why(where),
            _ when d.NoMedia => Words.Why("nomedia"),
            "diskspace" when !d.Letters.Any() => NoLetter,
            _ => "",
        };
    }

    public static IReadOnlyList<Entry> For(Disk? d, Stick stick, bool isPe) => Tools.Where(t => d is null || t.Name != "fakecheck" || d.Removable)
        .Select(t => d is null ? new Entry(t, "Choose a disk first", "") : Why(d, t.Name, stick, isPe) is var why ? new Entry(t, why, why.Length > 0 ? Words.Refusal(d.Number, t.Doing, why) : "") : null!).ToList();

    /// <summary>Why a whole-disk or partition action is greyed.</summary>
    public static string ActionWhy(Disk d, string action, Stick stick) => action is "offline" or "readonly" or "newpart" or "init" && stick.Where(d) == "stick" ? StickLogs : InUse.Writing(d);

    /// <summary>What "Disk content" shows: the clicked partition when it has a letter, else every one that has.</summary>
    public static IReadOnlyList<string> ContentRoots(Disk d, int? part)
    {
        var all = d.Partitions.Where(p => p.Letter.Length > 0).ToList();
        if (all.Where(p => p.Number == part).ToList() is { Count: > 0 } one) all = one;
        return all.Select(p => p.Letter + @":\").ToList();
    }

    public static string ContentText(int number, IReadOnlyList<string> roots)
    {
        var l = roots.Select(r => r.TrimEnd('\\')).ToList();
        return $"Disk space is open on {(l.Count <= 1 ? string.Concat(l) : string.Join(", ", l[..^1]) + " and " + l[^1])} (disk {number}). It only reads: nothing there deletes.";
    }
}

/// <summary>Makes every change to a disk: never on one in use, never on another disk than the one that was shown.</summary>
public sealed class Changes(IStorage storage, Func<Disk, string, (bool Go, string Note)> backUpTable)
{
    /// <summary>Why a change to this disk is refused now; nothing when it is free.</summary>
    public static string InUseRefusal(Disk d) => InUse.Writing(d) is { Length: > 0 } t ? Words.Refusal(d.Number, "change", t) : "";

    /// <summary>The disk and partition as they were when they were clicked, looked at again right before a change.</summary>
    public string Same(Disk disk, Partition? part)
    {
        var stop = $"Disk {disk.Number} changed since this window read it (was a disk plugged in or out, or a drive letter changed?). Nothing was done. Press Refresh.";
        if (storage.Again(disk.Number) is not { } d || d.UniqueId != disk.UniqueId || d.Size != disk.Size || d.Name != disk.Name || d.Serial.Trim() != disk.Serial.Trim()) return stop;
        if (part is not null && (d.Partitions.FirstOrDefault(p => p.Number == part.Number) is not { } now || now.Offset != part.Offset || now.Size != part.Size || now.Letter != part.Letter)) return stop;
        return "";
    }

    public (bool Ok, string Text) Run(Disk disk, Partition? part, string what, string ok, Action work)
    {
        if (InUseRefusal(disk) is { Length: > 0 } busy) return (false, busy);
        if (storage.IsTest) return (false, "Test disks: nothing was changed.");
        if (Same(disk, part) is { Length: > 0 } stop) return (false, stop);
        try { return InUse.During("disk-general", disk, Words.Doing(what), () => { work(); return (true, ok); }); }
        catch (Exception e) { return (false, "Failed: " + e.Message); }
    }

    /// <summary>A change to the partition table: the table is saved first.</summary>
    public (bool Ok, string Text) RunTable(Disk disk, Partition? part, string what, string reason, string ok, Action work)
    {
        if (InUseRefusal(disk) is { Length: > 0 } busy) return (false, busy);
        if (!storage.IsTest && Same(disk, part) is { Length: > 0 } stop) return (false, stop);
        var (go, note) = backUpTable(disk, "Disks: " + reason);
        if (!go) return (false, "Cancelled: nothing was changed.");
        var r = Run(disk, part, what, ok, work);
        return (r.Ok, (note + " " + r.Text).Trim());
    }
}

/// <summary>The reports as text.</summary>
public static class Report
{
    public static string Disks(IReadOnlyList<Disk> disks)
    {
        var b = new System.Text.StringBuilder();
        b.AppendLine("Ianitor - disks and partitions").AppendLine($"Saved: {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine("Disks: " + disks.Count).AppendLine();
        foreach (var d in disks)
        {
            var flags = new[] { (d.IsSystem, "system"), (d.IsBoot, "boot"), (d.IsOffline, "offline"), (d.IsReadOnly, "read-only") }.Where(f => f.Item1).Select(f => f.Item2).ToList();
            b.AppendLine($"Disk {d.Number}  {d.Name}  {Words.Size(d.Size)}  {d.Style}  health={d.Health}" + (flags.Count > 0 ? $"  [{string.Join(", ", flags)}]" : ""));
            if (d.Partitions.Count == 0) b.AppendLine("   (no partitions)" + (d.Id is null ? "" : " whole disk: " + d.Id.InfoLine));
            if (d is { Partitions.Count: 0, Id.Uuid.Length: > 0 }) b.AppendLine("      UUID " + d.Id.Uuid);
            foreach (var p in d.Partitions)
            {
                b.AppendLine($"   Part {p.Number}  {(p.Letter.Length > 0 ? p.Letter + ":" : "-")}  {Words.Size(p.Size)}  {p.FsText}" + (p.LabelText.Length > 0 ? $" \"{p.LabelText}\"" : "") + (p.IsActive ? " active" : "") + (p.FreeText.Length > 0 ? $"  ({p.FreeText})" : ""));
                if (p.Foreign) b.AppendLine("      " + p.Id!.InfoLine);
                if (p.Id is { Uuid.Length: > 0 }) b.AppendLine("      UUID " + p.Id.Uuid);
            }
            b.AppendLine();
        }
        return b.AppendLine("Read through the Windows Storage API (Get-Disk / Get-Partition / Get-Volume); file systems Windows does not name are read from their own first sectors (read-only). Read-only report.").ToString();
    }

    public static string Hours(int h) => h <= 0 ? "-" : h >= 8760 ? string.Format(CultureInfo.InvariantCulture, "{0:N1} years  ({1:N0} h)", h / 8760.0, h) : $"{h / 24} days  ({h} h)";

    public static string HealthSize(long b) => b >= 1L << 40 ? (b / (double)(1L << 40)).ToString("N1", CultureInfo.InvariantCulture) + " TB" : b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("N0", CultureInfo.InvariantCulture) + " GB" : b > 0 ? (b / (double)(1L << 20)).ToString("N0", CultureInfo.InvariantCulture) + " MB" : "-";

    public static string Health(IReadOnlyList<DiskHealth> disks)
    {
        var b = new System.Text.StringBuilder();
        b.AppendLine("Ianitor - disk health (SMART)").AppendLine($"Saved: {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine("Disks: " + disks.Count).AppendLine();
        foreach (var h in disks)
        {
            b.AppendLine($"Disk {h.Number}  {h.Name}  {HealthSize(h.Size)}  {h.Bus}  health={h.Health}");
            if (!h.CountersOk) b.AppendLine("   (temperature, hours of use and wear can be read only in IanitorPE, or in a window started as administrator)");
            if (h.Temp is { } t) b.AppendLine($"   Temperature: {t} C");
            if (h.PowerOnHours is { } p) b.AppendLine("   Power on:    " + Hours(p));
            if (h.Wear is { } w) b.AppendLine($"   Life used:   {w} %");
            if (h.ReadErrors is { } r) b.AppendLine($"   Uncorrected read/write errors: {r} / {h.WriteErrors}");
            b.AppendLine();
        }
        return b.AppendLine("Health data comes from Windows itself (the Storage API). Nothing is changed.").ToString();
    }
}
