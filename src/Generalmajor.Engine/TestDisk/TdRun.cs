using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>How far a run is. Found and Eta are -1 when not known.</summary>
public sealed record TdProgress(int Percent, long At, long Of, string What, string Phase = "", bool Running = true, int Found = -1, int Elapsed = 0, int Eta = -1);

/// <summary>One scripted run of TestDisk ("/log /cmd device commands") in a fresh folder, so that the log there is this run's alone.</summary>
public sealed class TdRun
{
    // Only these command strings run: each was tried on test images. Others can wait for a key for ever. {0}: the kind of table, {1}: the partition's
    // number, {2}: the finds left out. Seconds: 0 is no limit, for what reads a whole disk or partition and can be stopped.
    private static readonly Dictionary<string, (string Text, int Seconds)> commands = new()
    {
        ["quick"] = ("{0}analyze", 1800), ["deeper"] = ("{0}analyze,search", 0),
        ["list"] = ("{0}analyze,list", 900), ["listdeep"] = ("{0}analyze,search,list", 0), ["partlist"] = ("{0}advanced,{1},list", 900),
        ["write"] = ("{0}analyze,{2}noconfirm,write", 1800), ["writedeep"] = ("{0}analyze,search,{2}noconfirm,write", 0),
        ["mendmbr"] = ("{0}advanced,{1},boot,noconfirm,backupntfs", 300),
        ["mftdry"] = ("{0}advanced,{1},boot,repairmft", 300), ["mftfix"] = ("{0}advanced,{1},boot,noconfirm,repairmft", 300),
        ["bsdry"] = ("{0}advanced,{1},boot,rebuildbs,list", 0), ["bsfix"] = ("{0}advanced,{1},boot,rebuildbs,noconfirm,write", 0),
        ["copyfirst"] = ("{0}analyze,list,fullpathname,copychosen", 0), ["copydeep"] = ("{0}analyze,search,list,fullpathname,copychosen", 0), ["copypart"] = ("{0}advanced,{1},list,fullpathname,copychosen", 0),
        ["deleted"] = ("{0}advanced,{1},undelete", 3600), ["deletedls"] = ("{0}advanced,{1},list", 900), ["copydel"] = ("{0}advanced,{1},undelete,undeletechosen", 0),
    };

    private readonly Process process;
    private readonly int limit;
    private readonly string screen, status;
    private string killed = "";

    public string Log { get; }
    public DateTime Started { get; } = DateTime.Now;
    public DateTime? StopAsked { get; private set; }
    public int Pid => process.Id;

    private TdRun(Process process, string folder, int limit) =>
        (this.process, this.limit, Log, screen, status) = (process, limit, Path.Combine(folder, "testdisk.log"), Path.Combine(folder, "screen.txt"), Path.Combine(folder, "status.txt"));

    public static string Command(string job, string table = "", int part = 1, IEnumerable<int>? drop = null)
    {
        if (!commands.TryGetValue(job, out var c)) throw new ArgumentException($"No tested TestDisk command for \"{job}\".");
        var kind = table switch { "gpt" => "partition_gpt,", "mbr" => "partition_i386,", _ => "" };
        return string.Format(CultureInfo.InvariantCulture, c.Text, kind, part, string.Concat((drop ?? []).Where(n => n > 0).Select(n => $"status,{n},D,")));
    }

    /// <summary>A program's own text tells which of Ianitor's patches are in it.</summary>
    internal static bool Patched(string exe, string word)
    {
        try { return File.ReadAllBytes(exe).AsSpan().IndexOf(Encoding.ASCII.GetBytes(word)) >= 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>It can copy files out: an older build would not know that command.</summary>
    public static bool CanCopy(string exe) => Patched(exe, "TESTDISK_COPY_LIST");

    /// <summary>testdisk_win.exe, Ianitor's own build, or nothing: the standard one tells nothing while it works and may wait for a key for ever. It is not part of this program (GPL): only started, as a program of its own.</summary>
    public static string Find()
    {
        const string exe = "testdisk_win.exe";
        var tools = Path.Combine(AppContext.BaseDirectory, "tools");
        List<string> places = [Path.Combine(tools, "testdisk", exe), Path.Combine(tools, exe)];
        // The stick's own build. On a PC that folder would hold another one, which may wait for a key for ever.
        if (Pc.IsPe) places.Add(Path.Combine(Environment.GetEnvironmentVariable("SystemDrive") + @"\", "Program Files", "TestDisk", exe));
        return places.FirstOrDefault(p => Patched(p, "TESTDISK_STATUS_FILE")) ?? "";
    }

    /// <param name="copyTo">For the copying jobs: the folder the files of <paramref name="copy"/> go to.</param>
    public static TdRun Start(string exe, string device, string job, string work, string table = "", int part = 1, IEnumerable<int>? drop = null, string copyTo = "", IEnumerable<string>? copy = null)
    {
        if (device.Length == 0) throw new InvalidOperationException("TestDisk cannot reach this disk.");
        var command = Command(job, table, part, drop);
        var folder = Path.Combine(work, $"run-{DateTime.Now:yyyyMMdd-HHmmss}-{job}-{Guid.NewGuid().ToString("N")[..4]}");
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(exe, $"/log /cmd {(device.Any(char.IsWhiteSpace) ? $"\"{device}\"" : device)} {command}")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        // Its manifest asks for administrator rights: an image file can be searched without.
        start.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
        // Our build writes a status line to this file every second, and stops tidily when "<file>.stop" is there.
        start.Environment["TESTDISK_STATUS_FILE"] = Path.Combine(folder, "status.txt");
        start.Environment.Remove("TESTDISK_COPY_DEST");
        start.Environment.Remove("TESTDISK_COPY_LIST");
        if (copyTo.Length > 0)
        {
            var list = Path.Combine(folder, "copylist.txt");
            File.WriteAllText(list, string.Join('\n', copy ?? []) + "\n", new UTF8Encoding(false));
            (start.Environment["TESTDISK_COPY_DEST"], start.Environment["TESTDISK_COPY_LIST"]) = (copyTo, list);
        }
        // Windows looks for this one in the starting program, so there too for a moment.
        var layer = Environment.GetEnvironmentVariable("__COMPAT_LAYER");
        Environment.SetEnvironmentVariable("__COMPAT_LAYER", "RunAsInvoker");
        TdRun run;
        try { run = new(Process.Start(start)!, folder, commands[job].Seconds); }
        finally { Environment.SetEnvironmentVariable("__COMPAT_LAYER", layer); }
        _ = run.KeepScreen();
        return run;
    }

    private async Task KeepScreen()
    {
        try
        {
            await using var f = new FileStream(screen, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1);
            await process.StandardOutput.BaseStream.CopyToAsync(f).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>running, done, timeout or stopped.</summary>
    public string State
    {
        get
        {
            if (killed.Length > 0) return killed;
            if (process.HasExited) return "done";
            // A search that was asked to stop gets a minute to do it by itself.
            if (StopAsked is { } asked && (DateTime.Now - asked).TotalSeconds > 60) Kill("stopped");
            else if (limit > 0 && (DateTime.Now - Started).TotalSeconds > limit) Kill("timeout");
            else return "running";
            return killed;
        }
    }

    private void Kill(string why)
    {
        try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        killed = why;
    }

    /// <summary>Asks a search to stop: it then shows what it found so far.</summary>
    public void AskToStop()
    {
        if (StopAsked is not null || process.HasExited) return;
        try { File.WriteAllText(status + ".stop", "stop"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stop(); return; }
        StopAsked = DateTime.Now;
    }

    public void Stop()
    {
        if (!process.HasExited) Kill("stopped");
        if (killed.Length == 0) killed = "stopped";
        process.WaitForExit(5000);
    }

    /// <summary>The end of a file that another program is writing.</summary>
    private static string Tail(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new byte[Math.Min(8192, f.Length)];
            f.Position = f.Length - b.Length;
            return Encoding.ASCII.GetString(b, 0, f.ReadAtLeast(b, b.Length, false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public TdProgress? Progress => Read(Tail(status), Tail(screen));

    /// <summary>From the status line where there is one, else from the last "12/65: 18%" on the screen. Never for results.</summary>
    internal static TdProgress? Read(string status, string screen)
    {
        if (Regex.Match(status, @"TESTDISK-STATUS 1 state=(\w+) phase=([\w-]+) sector=(\d{1,18}) total=(\d{1,18}) found=(\d{1,9}) elapsed=(\d{1,9})") is { Success: true } m)
        {
            long N(int group) => long.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
            var (running, phase, at, of, found, elapsed) = (m.Groups[1].Value == "running", m.Groups[2].Value, N(3), N(4), (int)N(5), (int)N(6));
            if (of > 0 && phase is "quick" or "deeper" or "rebuild-bs")
                return new((int)Math.Min(100, at * 100.0 / of), at, of, phase switch { "deeper" => "Searching deeper", "rebuild-bs" => "Looking for the MFT", _ => "Searching" }, phase, running, found, elapsed,
                    at > 0 && elapsed >= 5 && running ? (int)Math.Min(int.MaxValue, (of - at) * (double)elapsed / at) : -1);
        }
        if (Regex.Matches(screen, @"(\d{1,18})/(\d{1,18}): (\d{1,3})%") is not { Count: > 0 } all) return null;
        long S(int group) => long.Parse(all[^1].Groups[group].Value, CultureInfo.InvariantCulture);
        return new((int)S(3), S(1), S(2), screen.LastIndexOf("Search", StringComparison.Ordinal) > screen.LastIndexOf("Analyse", StringComparison.Ordinal) ? "Searching deeper" : "Searching");
    }

    /// <summary>"9 s", "1 min 12 s", "1 h 23 min".</summary>
    public static string Span(int seconds) => seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min {seconds % 60} s" : $"{seconds / 3600} h {seconds % 3600 / 60} min";
}

/// <summary>The full TestDisk in its own console window, in Ianitor's colours.</summary>
public static class TdConsole
{
    /// <summary>The sixteen colours, as 0x00BBGGRR. TestDisk draws with 0, 7 and 15, and with 1 to 6 for what it says about a partition.</summary>
    public static readonly IReadOnlyList<int> Colours = new[]
    {
        0x171C27, 0x313B4F, 0x7FB98A, 0x6AB0C4, 0xD9776B, 0x2A3344, 0xE8A33D, 0xE6E9EF, 0x8A93A3, 0x6AB0C4, 0x7FB98A, 0x6AB0C4, 0xD9776B, 0xF6C76A, 0xE8A33D, 0xFFF6E2,
    }.Select(c => (c & 0xFF) << 16 | c & 0xFF00 | c >> 16).ToArray();

    /// <summary>Windows keeps a console's look by its window's title.</summary>
    private static void Look(string title)
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Console\" + title);
        for (var i = 0; i < 16; i++) k.SetValue($"ColorTable{i:00}", Colours[i]);
        // Text on slate, slate on amber, Consolas 20 px high, 120 columns by 40 rows.
        foreach (var (name, value) in new[] { ("ScreenColors", 0x07), ("PopupColors", 0x60), ("FontFamily", 0x36), ("FontWeight", 400), ("FontSize", 0x00140000), ("WindowSize", 0x00280078), ("ScreenBufferSize", 0x00280078) }) k.SetValue(name, value);
        k.SetValue("FaceName", "Consolas");
    }

    public static void Start(string exe, string title, string logFolder)
    {
        try { Look(title); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        Directory.CreateDirectory(logFolder);
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c start \"{title}\" /d \"{logFolder}\" \"{exe}\" /log") { UseShellExecute = false, CreateNoWindow = true });
    }
}
