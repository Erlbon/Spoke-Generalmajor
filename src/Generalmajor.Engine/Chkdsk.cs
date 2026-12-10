using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>Windows' own disk check, run hidden with its words going to a log.</summary>
public sealed class Chkdsk
{
    private Chkdsk(Process process, string log, string letter, bool repair) => (Process, Log, Letter, Repair) = (process, log, letter, repair);

    public Process Process { get; }
    public string Log { get; }
    public string Letter { get; }
    public bool Repair { get; }
    public DateTime Start { get; } = DateTime.Now;
    public bool Stopped { get; private set; }

    /// <summary>The disk whose in-use note goes when the repair ends.</summary>
    public int NotedDisk { get; set; } = -1;

    /// <param name="exe">A test's pretend chkdsk.</param>
    public static Chkdsk Run(string letter, bool repair, string logDir, string exe = "chkdsk.exe")
    {
        letter = letter.TrimEnd(':');
        Directory.CreateDirectory(logDir);
        var log = Path.Combine(logDir, $"ianitor-chkdsk-{letter}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        // "< nul" answers any question with nothing, so that it can never wait for one.
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/s /c \"\"{exe}\" {letter}:{(repair ? " /f /x" : "")} < nul > \"{log}\" 2>&1\"") { UseShellExecute = false, CreateNoWindow = true })!;
        return new(p, log, letter, repair);
    }

    public static string Read(string path)
    {
        try
        {
            using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.Default, true);
            return r.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The newest percentage (or -1) and stage.</summary>
    public static (int Percent, string Stage) State(string text)
    {
        var percent = Regex.Matches(text, @"Total:\s*(\d+)\s*%").LastOrDefault() is { } m ? int.Parse(m.Groups[1].Value) : -1;
        if (Regex.Matches(text, @"(?im)^\s*Stage (\d+):|verifying Usn Journal").LastOrDefault() is not { } s) return (percent, "");
        if (!s.Groups[1].Success) return (percent, "Checking the change journal");
        var n = int.Parse(s.Groups[1].Value);
        var words = n switch { 1 => "Checking the files", 2 => "Checking the folders", 3 => "Checking the security settings", 4 => "Checking the data in the files for bad sectors", 5 => "Checking the free space for bad sectors", _ => "Stage " + n };
        return (percent, $"{words} (stage {n} of {(n > 3 ? 5 : 3)})");
    }

    public static (string Text, string Kind) Verdict(string letter, bool repair, bool stopped, string text, int code)
    {
        bool Says(string pattern) => Regex.IsMatch(text, "(?i)" + pattern);
        var L = letter + ":";
        if (stopped) return ($"chkdsk {L} stopped before the end. Nothing was changed.", "warn");
        if (Says("made corrections to the file system")) return ($"chkdsk {L} found problems and fixed them.", "good");
        if (Says("found no problems")) return ($"chkdsk {L} no problems found.", "good");
        if (Says("cannot lock|cannot open volume|cannot run because the volume is in use")) return ($"{L} is in use, so chkdsk cannot check it. Close the programs that use it, then try again.", "bad");
        if (Says("found problems|errors found|run chkdsk with the /f"))
            return repair ? ($"Some errors on {L} remain. Save your important files elsewhere now.", "bad") : ($"Errors found on {L}. Repair disk... can fix them. Back up first if the disk may be failing.", "bad");
        if (code == 0) return ($"chkdsk {L} finished without errors.", "good");
        return ($"chkdsk {L} finished (exit code {code}). Open the log to read what it said.", "info");
    }

    public (string Text, string Kind) Verdict(string text) => Verdict(Letter, Repair, Stopped, text, Process.ExitCode);

    /// <summary>Only a check can be stopped: half a repair can leave the file system worse off.</summary>
    public void Stop()
    {
        if (Repair) return;
        Stopped = true;
        try { Process.Kill(true); } catch (InvalidOperationException) { }
    }
}
