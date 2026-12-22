using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Generalmajor.Engine;

/// <summary>Where the programs are that Salvage drives. They are not part of this one: each runs as its own process.</summary>
/// <param name="given">Tests only: these instead.</param>
public sealed class SalvageTools(string givenPython = "", string givenWorker = "", string givenPhotoRec = "", string? root = null, string? stick = null, string? path = null)
{
    public const string NoEngine = @"The scan engine is not here: put RecuperaBit in tools\recuperabit and Python in tools\python, beside Generalmajor.exe.";
    public const string NoPhotoRec = @"PhotoRec is not here: put it in tools\photorec, beside Generalmajor.exe.";

    private readonly string tools = Path.Combine(root ?? AppContext.BaseDirectory, "tools");
    private readonly string pe = (stick ?? (Stick.Letters().FirstOrDefault() is { } l ? l + @":\" : "")) is { Length: > 0 } s ? Path.Combine(s, "ianitorpe") : "";

    private static string First(string given, IEnumerable<string> places) => given.Length > 0 ? given : places.FirstOrDefault(File.Exists) ?? "";

    private IEnumerable<string> On(string file) => pe.Length > 0 ? [Path.Combine(pe, file)] : [];

    /// <summary>The PATH last, without the Microsoft Store's stand-ins: those open a window.</summary>
    public string Python => First(givenPython, [Path.Combine(tools, @"python\python.exe"), Path.Combine(tools, "python.exe"), .. On(@"peroxide\engine\python.exe"),
        .. (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => d.Trim('"')).Where(d => Path.IsPathRooted(d) && !d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d, "python.exe"))]);

    public string Worker => First(givenWorker, [Path.Combine(tools, @"recuperabit\ianitor_unformat.py"), Path.Combine(tools, "ianitor_unformat.py"), .. On(@"recuperabit\ianitor_unformat.py")]);

    public string PhotoRec => First(givenPhotoRec, [Path.Combine(tools, @"photorec\photorec_win.exe"), Path.Combine(tools, @"testdisk\photorec_win.exe"), Path.Combine(tools, "photorec_win.exe"), @"X:\Program Files\TestDisk\photorec_win.exe"]);

    public bool Engine => Python.Length > 0 && Worker.Length > 0;
}

public sealed record ProbePart(int Number, long Offset, long Size, string? Type, string? Fs)
{
    /// <summary>"Partition 2: NTFS, 465.5 GB (Windows data)".</summary>
    public string Line => $"Partition {Number}: {(string.IsNullOrEmpty(Fs) ? "no file system this tool knows" : Fs)}, {Words.Size(Size)}" + (Type is { Length: > 0 } t && !t.StartsWith("0x", StringComparison.Ordinal) && !t.EndsWith("data", StringComparison.OrdinalIgnoreCase) && t != "whole disk" ? $" ({t})" : "");
}

/// <summary>What is on the disk now, as the worker read it from its first sectors.</summary>
public sealed record SalvageProbe(string Error, IReadOnlyList<ProbePart> Parts)
{
    /// <summary>The bytes in one of the disk's sectors.</summary>
    public int Sector { get; init; } = 512;

    public bool HasNtfs => Parts.Any(p => p.Fs == "NTFS");

    /// <summary>Where PhotoRec should dig: the biggest NTFS partition, else the biggest with anything on it.</summary>
    public ProbePart? Main => Parts.Where(p => p.Fs == "NTFS").MaxBy(p => p.Size)
        ?? Parts.Where(p => p.Fs != "empty" && p.Type?.Contains("reserved", StringComparison.OrdinalIgnoreCase) != true && p.Type?.Contains("EFI system", StringComparison.OrdinalIgnoreCase) != true).MaxBy(p => p.Size);

    private sealed record Said(List<ProbePart>? Partitions, int Sector = 512);

    public static SalvageProbe Parse(string result) => JsonSerializer.Deserialize<Said>(result, WorkerStatus.Web) is { Partitions: { } p } said ? new("", p) { Sector = said.Sector } : new("The disk could not be read: unknown", []);
}

public sealed record ScanResult(int Files, int Partitions, double? Seconds);

public sealed record RestoreResult(int Restored, double Bytes, bool Stopped, string Out, string Report, IReadOnlyList<(string Path, string Why)> Failed, int Damaged)
{
    /// <summary>Files that hold nothing but zeros: an SSD forgets what was on it soon after a format, and then reads as zeros without an error.</summary>
    public static int Zeros(string folder)
    {
        var found = 0;
        var b = new byte[1 << 16];
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                try
                {
                    using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0);
                    int n, all = 0;
                    while ((n = s.Read(b)) > 0 && !b.AsSpan(0, n).ContainsAnyExcept((byte)0)) all = 1;
                    if (n == 0) found += all;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return found;
    }
}

/// <summary>The worker's status file: rewritten about twice a second while it works.</summary>
public sealed record WorkerStatus(string State, string? Phase = null, double Pct = 0, [property: System.Text.Json.Serialization.JsonPropertyName("eta_s")] double? Left = null, string? Message = null, [property: System.Text.Json.Serialization.JsonPropertyName("bad_blocks")] int BadBlocks = 0, JsonElement? Result = null)
{
    internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static WorkerStatus? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<WorkerStatus>(json, Web) is { State: not null } s ? s : null; } catch (JsonException) { return null; }
    }

    /// <summary>Null when there is none yet. Shared with everything: the worker puts a new one in its place meanwhile.</summary>
    public static WorkerStatus? Read(string file)
    {
        try
        {
            using var f = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return Parse(f.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private bool HasResult => Result is { ValueKind: JsonValueKind.Object };

    private sealed record ScanSaid(int Files, List<JsonElement>? Partitions, double? Seconds);

    private sealed record FileSaid(string? Path, string? Why);

    private sealed record RestoreSaid(int Restored, double Bytes, bool Stopped, string? Out, string? Report, List<FileSaid>? Failed, List<FileSaid>? Damaged);

    public ScanResult? Scan => HasResult && Result!.Value.Deserialize<ScanSaid>(Web) is { } r ? new(r.Files, r.Partitions?.Count ?? 0, r.Seconds) : null;

    public RestoreResult? Restore => HasResult && Result!.Value.Deserialize<RestoreSaid>(Web) is { } r ? new(r.Restored, r.Bytes, r.Stopped, r.Out ?? "", r.Report ?? "", r.Failed?.Select(f => (f.Path ?? "", f.Why ?? "")).ToList() ?? [], r.Damaged?.Count ?? 0) : null;
}

/// <summary>One run of the worker that drives RecuperaBit. It opens the formatted disk for reading only.</summary>
public sealed class SalvageJob
{
    private readonly string statusFile, stopFile;
    private readonly Process process;

    public string Mode { get; }
    public string Log { get; }
    public int Pid => process.Id;

    /// <summary>The last it said.</summary>
    public WorkerStatus? Last { get; private set; }

    /// <param name="rest">What this mode needs besides.</param>
    public SalvageJob(SalvageTools tools, string mode, SalvagePatient patient, IEnumerable<string> rest, string work)
    {
        Mode = mode;
        Directory.CreateDirectory(work);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];
        (statusFile, stopFile, Log) = (Path.Combine(work, $"status-{stamp}.json"), Path.Combine(work, $"stop-{stamp}.flag"), Path.Combine(work, $"worker-{stamp}.log"));
        process = Start(tools.Python, Arguments(tools.Worker, mode, patient, [.. rest, "--status", statusFile, "--stop", stopFile, "--log", Log]), work);
    }

    /// <summary>A disk's size and sectors are told; a file's the worker sees itself.</summary>
    internal static IReadOnlyList<string> Arguments(string worker, string mode, SalvagePatient patient, IEnumerable<string> rest) =>
        ["-I", worker, mode, patient.Source, .. patient.IsImage ? Array.Empty<string>() : ["--size", patient.Disk.Size.ToString(CultureInfo.InvariantCulture), "--sector", patient.Disk.SectorSize.ToString(CultureInfo.InvariantCulture)], .. rest];

    private static Process Start(string exe, IReadOnlyList<string> args, string dir) => Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir })!;

    /// <summary>Null while it works; then its answer.</summary>
    public WorkerStatus? Ended()
    {
        // In this order: it says its last word before it ends.
        var gone = process.HasExited;
        if (WorkerStatus.Read(statusFile) is { } s) Last = s;
        if (Last is { State: not "running" }) return Last;
        return gone ? new("failed", Message: "The worker stopped without an answer. Its log: " + Log) : null;
    }

    /// <summary>Asks it to stop. It saves what it has first.</summary>
    public void Stop()
    {
        try { File.WriteAllText(stopFile, "stop"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public bool Running => !process.HasExited;

    /// <summary>Reads the partition table and the file systems: a second or two.</summary>
    public static SalvageProbe Probe(SalvageTools tools, SalvagePatient patient, string work, int wait = 30000)
    {
        Directory.CreateDirectory(work);
        var file = Path.Combine(work, $"probe-{Guid.NewGuid().ToString("N")[..8]}.json");
        try
        {
            using var p = Start(tools.Python, Arguments(tools.Worker, "probe", patient, ["--status", file]), work);
            if (!p.WaitForExit(wait))
            {
                try { p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                return new("Reading the partition table took too long.", []);
            }
            var s = WorkerStatus.Read(file);
            return s is { State: "done", Result: { ValueKind: JsonValueKind.Object } r } ? SalvageProbe.Parse(r.GetRawText()) : new("The disk could not be read: " + (s?.Message ?? "unknown"), []);
        }
        catch (Exception e) when (e is Win32Exception or IOException or JsonException) { return new("The disk could not be read: " + e.Message, []); }
        finally { try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>"about 36 min left".</summary>
    public static string LeftText(double? seconds) => seconds switch
    {
        null => "working out the time left",
        < 60 => "less than a minute left",
        < 3600 and var s => $"about {Math.Ceiling(s / 60)} min left",
        { } s => $"about {Math.Floor(s / 3600)} h {Math.Round(s % 3600 / 60)} min left",
    };

    /// <summary>"1:04:09", or "0:42".</summary>
    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(Math.Max(0, seconds)));
        return t.TotalHours >= 1 ? $"{Math.Floor(t.TotalHours)}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
