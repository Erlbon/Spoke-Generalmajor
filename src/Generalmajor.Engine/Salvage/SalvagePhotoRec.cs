using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>The status line of Ianitor's own build of PhotoRec, about once a second.</summary>
public sealed partial record PhotoRecStatus(string State, string Phase, int Pass, long Sector, long Total, int Files)
{
    [GeneratedRegex(@"^PHOTOREC-STATUS 1 state=(\S+) phase=(\S+) pass=(\d+) sector=(\d+) total=(\d+) files=(\d+) elapsed=(\d+) dest=(.*?)\r?\n")]
    private static partial Regex Line();

    /// <summary>Null for anything but a whole line.</summary>
    public static PhotoRecStatus? Parse(string text)
    {
        if (Line().Match(text) is not { Success: true } m) return null;
        string G(int i) => m.Groups[i].Value;
        return int.TryParse(G(3), out var pass) && long.TryParse(G(4), out var sector) && long.TryParse(G(5), out var total) && int.TryParse(G(6), out var files) ? new(G(1), G(2), pass, sector, total, files) : null;
    }

    internal static PhotoRecStatus? Read(string file)
    {
        try
        {
            using var f = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return Parse(f.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <param name="Full">The place the files go filled up.</param>
public sealed record PhotoRecResult(string Out, int Total, double Bytes, IReadOnlyDictionary<FileKind, int> Kinds, bool Stopped = false, bool Full = false, string Error = "");

/// <summary>One run of PhotoRec, in its scripted mode: it only reads the disk. The files go to rec.1, rec.2 ... in the folder it was given.</summary>
public sealed class SalvagePhotoRec
{
    /// <summary>PhotoRec's own names. doc is the old Office, zip the new one, mov also mp4, riff avi, asf wmv, tif most camera raw files. It stops at a name it does not know.</summary>
    private static readonly string[] types = ["jpg", "png", "gif", "bmp", "tif", "psd", "pdf", "doc", "zip", "txt", "mov", "mkv", "riff", "asf", "mpg"];

    private readonly Process? process;
    private readonly string statusFile, log;
    private readonly DateTime started;
    private DateTime? stopAsked;
    private (string Key, DateTime At, long Sector) phase;
    private string seen = "";
    private int same;
    private PhotoRecStatus? last;

    public string Out { get; }
    public int Part { get; }
    public int Found { get; private set; }

    /// <summary>It is Ianitor's own build: it says how far it is, and stops when asked.</summary>
    public bool Patched { get; private set; }

    public bool Stopped { get; private set; }
    public bool Done { get; private set; }

    /// <summary>It has stopped, or been asked to: its last files are being written.</summary>
    public bool Waiting { get; private set; }

    public static string Command(int part) => $"{(part <= 0 ? 255 : part)},options,keep_corrupted_file_no,fileopt,everything,disable,{string.Concat(types.Select(t => t + ",enable,"))}wholespace,search";

    /// <param name="work">Where its status goes: not with the files, which may fill their disk.</param>
    public SalvagePhotoRec(string exe, SalvagePatient patient, int part, string @out, string work)
    {
        (Out, Part, started) = (@out, part, DateTime.Now);
        Directory.CreateDirectory(@out);
        var dir = Path.Combine(work, $"status-{started:HHmmss}-{Guid.NewGuid().ToString("N")[..4]}");
        Directory.CreateDirectory(dir);
        (statusFile, log) = (Path.Combine(dir, "photorec-status.txt"), Path.Combine(@out, "photorec.log"));
        // In its output folder, so that photorec.log lands beside the files.
        var si = new ProcessStartInfo(exe, ["/log", "/d", Path.Combine(@out, "rec"), "/cmd", patient.Source, Command(part)]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = @out };
        // It asks for administrator rights it needs only for real disks.
        (si.Environment["__COMPAT_LAYER"], si.Environment["PHOTOREC_STATUS_FILE"]) = ("RunAsInvoker", statusFile);
        process = Process.Start(si);
    }

    /// <summary>Tests and pictures: a run that is not one.</summary>
    internal SalvagePhotoRec(string @out, string work, int part = 0, DateTime? at = null) => (Out, Part, started, statusFile, log) = (@out, part, at ?? DateTime.Now, Path.Combine(work, "photorec-status.txt"), Path.Combine(@out, "photorec.log"));

    public static SalvagePhotoRec Sample(int part, int found) => new("", "", part) { Found = found };

    /// <summary>Every photorec_win since the run began: it can hand over to a second process.</summary>
    private List<Process> Running()
    {
        if (process is null) return [];
        var all = Process.GetProcessesByName("photorec_win").Where(p => { try { return p.StartTime >= started.AddSeconds(-2); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return true; } }).ToList();
        if (!process.HasExited && all.All(p => p.Id != process.Id)) all.Add(process);
        return all;
    }

    private void Kill()
    {
        foreach (var p in Running()) try { p.Kill(); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
    }

    /// <summary>The files it wrote: not its own log, session and report.</summary>
    public static IReadOnlyList<FileInfo> FilesIn(string folder)
    {
        var d = new DirectoryInfo(folder);
        if (!d.Exists) return [];
        try
        {
            return d.GetDirectories().Where(r => Regex.IsMatch(r.Name, @"^rec\.\d+$", RegexOptions.IgnoreCase)).SelectMany(r => r.GetFiles("*", SearchOption.AllDirectories))
                .Where(f => f.Name.ToLowerInvariant() is not ("photorec.log" or "photorec.ses" or "report.xml")).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>To be called about once a second. True when it has ended and its files are all there.</summary>
    public bool Update()
    {
        if (Done) return true;
        var s = PhotoRecStatus.Read(statusFile);
        if (s is not null) (last, Patched, Found) = (s, true, s.Files);
        var running = Running().Count > 0;
        if (running && stopAsked is { } t && (DateTime.Now - t).TotalSeconds > 45)
        {
            Kill();
            running = false;
        }
        Waiting = !running || stopAsked is not null;
        if (running) return false;
        if (s is { State: not "running" }) return Done = true;
        // No last word (another build, or it was killed): the folder must stay as it is for three looks.
        var files = FilesIn(Out);
        if (!Patched) Found = files.Count;
        var now = $"{files.Count}/{files.Sum(f => f.Length)}";
        same = now == seen ? same + 1 : 0;
        seen = now;
        return Done = same >= 3;
    }

    /// <summary>How far it is; null when it does not say.</summary>
    public (double Pct, double? Left, bool Main)? Progress()
    {
        if (last is not { } s) return null;
        var key = $"{s.Phase}/{s.Pass}";
        if (key != phase.Key) phase = (key, DateTime.Now, s.Sector);
        var (seconds, done) = ((DateTime.Now - phase.At).TotalSeconds, s.Sector - phase.Sector);
        return (s.Total > 0 ? Math.Min(100, 100.0 * s.Sector / s.Total) : 0, s.Phase == "main" && seconds >= 5 && done > 0 ? (s.Total - s.Sector) * seconds / done : null, s.Phase == "main");
    }

    /// <summary>Ianitor's own build finishes the file it is at; another is ended at once.</summary>
    public void Stop(bool now = false)
    {
        if (Done) return;
        Stopped = true;
        if (stopAsked is null)
        {
            stopAsked = DateTime.Now;
            try { File.WriteAllText(statusFile + ".stop", "stop"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (now || !Patched && (DateTime.Now - started).TotalSeconds > 10) Kill();
    }

    public static FileKind KindOf(string extension) => extension.TrimStart('.').ToLowerInvariant() switch
    {
        "jpg" or "jpeg" or "png" or "gif" or "bmp" or "tif" or "tiff" or "psd" or "cr2" or "cr3" or "nef" or "arw" or "dng" or "orf" or "rw2" or "raf" or "crw" or "mrw" or "x3f" or "pef" or "srw" or "heic" or "webp" => FileKind.Pictures,
        "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "odt" or "ods" or "odp" or "odg" or "pdf" or "txt" or "rtf" or "csv" or "html" or "htm" or "xml" or "wpd" or "pub" or "vsd" or "msg" or "eml" => FileKind.Documents,
        "mov" or "mp4" or "m4v" or "3gp" or "3g2" or "avi" or "mkv" or "wmv" or "asf" or "mpg" or "mpeg" or "m2ts" or "ts" or "webm" or "flv" => FileKind.Video,
        _ => FileKind.Other,
    };

    public PhotoRecResult Result()
    {
        var files = FilesIn(Out);
        var r = new PhotoRecResult(Out, files.Count, files.Sum(f => f.Length), Enum.GetValues<FileKind>().ToDictionary(k => k, k => files.Count(f => KindOf(f.Extension) == k)), Stopped || last?.State == "stopped", last?.State == "nospace",
            last?.State == "noaccess" ? $"PhotoRec could not write in {Out}." : "");
        var said = "";
        try { if (File.Exists(log)) said = File.ReadAllText(log); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (said.Contains("Syntax error in command line", StringComparison.OrdinalIgnoreCase)) return r with { Error = $"PhotoRec did not accept its settings (see {log}). Nothing was searched." };
        if (Regex.IsMatch(said, "Unable to open|No harddisk found", RegexOptions.IgnoreCase)) return r with { Error = $"PhotoRec could not open the disk (see {log})." };
        if (last is null && Regex.IsMatch(said, "Cannot create file|No space left", RegexOptions.IgnoreCase)) return r with { Full = true };
        // Each build has its own last word.
        var ended = last is { State: not "running" } || last is null && said.Contains("PhotoRec exited normally", StringComparison.Ordinal);
        return ended || Stopped ? r : r with { Error = $"PhotoRec ended before it was finished, so part of the disk was not searched (see {log})." };
    }
}
