using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>What an E01 is made with.</summary>
public sealed record EffigiEvidence
{
    /// <summary>none, fast or best.</summary>
    public string Compression { get; init; } = "fast";

    /// <summary>How big one file of it may be, by its name in <see cref="Sizes"/>.</summary>
    public string Part { get; init; } = "2 GiB";

    public string Case { get; init; } = "";
    public string Evidence { get; init; } = "";
    public string Examiner { get; init; } = "";
    public string Description { get; init; } = "";

    /// <summary>The sizes to choose from. "One file" is a size that no disk reaches.</summary>
    public static readonly IReadOnlyList<(string Name, long Bytes)> Sizes = [("650 MiB", 681574400), ("2 GiB", 2147483648), ("4 GiB", 4294967296), ("One file", EffigiEwf.OneFile)];

    public long PartBytes => Sizes.FirstOrDefault(s => s.Name == Part) is { Bytes: > 0 and var n } ? n : 2147483648;
}

/// <summary>
/// E01 and Ex01, the evidence files of EnCase, by way of libewf's four programs. They are MSYS programs: they know a file as "/cygdrive/c/...".
/// Such a file stores an MD5 of the disk inside; its SHA-256 is worked out, and goes into the report.
/// </summary>
public static partial class EffigiEwf
{
    /// <summary>What was read out of one.</summary>
    public sealed record Inside(long Size, int Sector, string Md5, string Case, string Evidence, string Examiner, string Description, string Notes);

    internal const long OneFile = 1L << 50;

    public static bool Is(string format) => format is "e01" or "ex01";

    private static string Program(string name) => Path.Combine(EffigiTools.Folder, "ewf", name);

    /// <summary>The first of what they need that is not there.</summary>
    internal static string Missing => new[] { "ewfacquire.exe", "ewfexport.exe", "ewfverify.exe", "ewfinfo.exe", "msys-2.0.dll" }.FirstOrDefault(n => !File.Exists(Program(n))) ?? "";

    /// <summary>A file as these programs are told of it, or an <see cref="EffigiException"/>.</summary>
    internal static string Name(string path)
    {
        var full = EffigiTools.Plain(path);
        return full[1] == ':' ? $"/cygdrive/{char.ToLowerInvariant(full[0])}/{full[3..].Replace('\\', '/')}" : throw new EffigiException("An E01 must be on a drive with a letter (not a network share).");
    }

    /// <summary>Always in quotes: such a program takes marks in a bare word as orders of its own.</summary>
    private static string Quote(string s) => $"\"{s}\"";

    /// <summary>The words of a text box as one plain line.</summary>
    internal static string Line(string s, int most = 200)
    {
        var x = Breaks().Replace(EffigiJob.Ascii(s), " / ").Replace('"', '\'').Replace('\\', '/').Trim(' ', '/');
        return x.Length > most ? x[..most] : x;
    }

    [GeneratedRegex(@"[\r\n\t]+")]
    private static partial Regex Breaks();

    // ---- the files of one

    private static string Bare(string path) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));

    /// <summary>The files of one E01, in order: .E01 to .E99, .EAA to .EZZ, .FAA and so on, up to the first that is not there.</summary>
    public static IReadOnlyList<string> Parts(string first)
    {
        var (before, from, to) = Path.GetExtension(first).Length == 5 ? ("E", 'x', 'z') : ("", 'E', 'Z');
        IEnumerable<string> Ends()
        {
            for (var i = 1; i < 100; i++) yield return $"{before}{from}{i:00}";
            for (var a = from; a <= to; a++)
                for (var b = 'A'; b <= 'Z'; b++)
                    for (var c = 'A'; c <= 'Z'; c++) yield return $"{before}{a}{b}{c}";
        }
        return Ends().Select(e => $"{Bare(first)}.{e}").TakeWhile(File.Exists).ToList();
    }

    /// <summary>The files to read: those, or the one file when it has another name.</summary>
    internal static IReadOnlyList<string> Files(string path) => Parts(path) is { Count: > 0 } p ? p : [path];

    /// <summary>Whether there is any file that making one of that name could write over.</summary>
    internal static bool Taken(string first)
    {
        var (dir, name, end) = (Path.GetDirectoryName(Bare(first))!, Path.GetFileName(Bare(first)), Path.GetExtension(first).Length == 5 ? EndEx() : End());
        return Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any(f => end.IsMatch(Path.GetExtension(f)) && Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^\.E[0-9A-Z]{2}$", RegexOptions.IgnoreCase)]
    private static partial Regex End();

    [GeneratedRegex(@"^\.Ex[0-9A-Z]{2}$", RegexOptions.IgnoreCase)]
    private static partial Regex EndEx();

    // ---- the programs

    [GeneratedRegex(@"Status: at (\d+(?:\.\d+)?)%")]
    private static partial Regex Percent();

    private static string Run(string name, string line, Action<double> progress, CancellationToken stop)
    {
        var (code, text) = EffigiTools.Talk(Program(name), line, s => { if (Percent().Matches(s) is { Count: > 0 } m) progress(double.Parse(m[^1].Groups[1].ValueSpan, CultureInfo.InvariantCulture)); }, stop);
        // One that could not read some of it goes on without that, and may still end well.
        return code == 0 && !Bad().IsMatch(text) ? text : throw new IOException(Why(text));
    }

    [GeneratedRegex("Sector validation errors:|Read errors during export:|Errors reading device:")]
    private static partial Regex Bad();

    private static string Why(string text)
    {
        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("missing segment file") || Has("unable to retrieve chunk data") ? "a part of this E01 is missing or cut short (its files .E01, .E02 and so on must all sit in the same folder)"
            : Has("Sector validation errors:") || Has("Read errors during export:") ? "the E01 is damaged: some of its blocks fail their own checksum"
            : Has("Errors reading device:") ? "some of what was to go into it could not be read"
            : Has("unsupported extension") ? "its name must end in .E01 or .Ex01"
            : Has("invalid filename") || Has("no such file") ? "the file could not be opened"
            : text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("unable to", StringComparison.OrdinalIgnoreCase)) is { } first ? "its program said: " + first.TrimEnd('.') : "its program ended without saying why";
    }

    [GeneratedRegex(@"(MD5|SHA256) hash calculated over data:\s+([0-9a-fA-F]{32,64})")]
    private static partial Regex Hash();

    private static (string Md5, string Sha) Hashes(string text)
    {
        string Of(string kind) => Hash().Matches(text).Where(m => m.Groups[1].Value == kind).Select(m => m.Groups[2].Value.ToUpperInvariant()).FirstOrDefault() ?? "";
        return (Of("MD5"), Of("SHA256"));
    }

    [GeneratedRegex(@"^\s+([A-Za-z0-9 ]+?):[ \t]*(.*)$")]
    private static partial Regex Field();

    [GeneratedRegex(@"\((\d+) bytes\)")]
    private static partial Regex InBytes();

    private static readonly ConcurrentDictionary<string, Inside> known = new();

    /// <summary>What one says it holds, or why it cannot be read. That is no proof that all its parts are there.</summary>
    public static (Inside? Inside, string Why) Read(string path)
    {
        try
        {
            var f = new FileInfo(path);
            var key = $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}|{EffigiTools.Folder}";
            if (known.TryGetValue(key, out var was)) return (was, "");
            var says = new Dictionary<string, string>();
            foreach (var line in Run("ewfinfo.exe", Quote(Name(path)), _ => { }, default).Split('\n'))
                if (Field().Match(line.TrimEnd()) is { Success: true } m) says.TryAdd(m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim());
            string Of(string name) => says.GetValueOrDefault(name, "");
            if (InBytes().Match(Of("Media size")) is not { Success: true } size || !long.TryParse(size.Groups[1].ValueSpan, out var bytes) || bytes <= 0) return (null, "This E01 holds no disk Effigi can read.");
            var sector = int.TryParse(Of("Bytes per sector"), out var n) && n == 4096 ? n : 512;
            return (known[key] = new(bytes, sector, Of("MD5").ToUpperInvariant(), Of("Case number"), Of("Evidence number"), Of("Examiner name"), Of("Description"), Of("Notes")), "");
        }
        catch (EffigiException e) { return (null, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, $"This E01 cannot be read: {e.Message.TrimEnd('.')}."); }
    }

    /// <summary>The first bytes of the disk inside.</summary>
    internal static byte[] Start(string path, int count)
    {
        var bare = Path.Combine(Path.GetTempPath(), $"effigi-ewf-{Guid.NewGuid():N}");
        try
        {
            Run("ewfexport.exe", $"-u -q -f raw -o 0 -B {count} -t {Quote(Name(bare))} {Quote(Name(path))}", _ => { }, default);
            return File.ReadAllBytes(bare + ".raw");
        }
        finally
        {
            foreach (var end in new[] { ".raw", ".raw.info" })
                try { File.Delete(bare + end); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The whole disk inside, into one file whose name ends in ".raw". Its MD5; an <see cref="IOException"/> when that is not the one stored inside.</summary>
    internal static string Unpack(string path, string raw, Action<double> progress, CancellationToken stop)
    {
        var (md5, _) = Hashes(Run("ewfexport.exe", $"-u -f raw -S {OneFile} -t {Quote(Name(raw[..^4]))} {Quote(Name(path))}", progress, stop));
        File.Delete(raw + ".info");
        var (inside, why) = Read(path);
        if (inside is null) throw new IOException(why.TrimEnd('.'));
        return inside.Md5.Length == 0 || inside.Md5 == md5 ? md5 : throw new IOException($"the E01 is damaged: what it holds gives MD5 {md5}, but the MD5 stored inside it is {inside.Md5}");
    }

    /// <summary>The first "size" bytes of a raw file, packed. The hashes of what it read.</summary>
    internal static (string Md5, string Sha) Pack(string raw, long size, int sector, string to, EffigiEvidence e, string notes, Action<double> progress, CancellationToken stop)
    {
        // An empty one must be passed too, or a word of the program's own is stored.
        var words = string.Join(' ', new[] { ("-C", Line(e.Case)), ("-E", Line(e.Evidence)), ("-e", Line(e.Examiner)), ("-D", Line(e.Description)), ("-N", Line(notes, 1000)) }.Select(x => $"{x.Item1} {Quote(x.Item2)}"));
        var kind = Path.GetExtension(to).Equals(".Ex01", StringComparison.OrdinalIgnoreCase) ? "encase7-v2" : "encase6";
        var how = e.Compression is "none" or "best" ? e.Compression : "fast";
        return Hashes(Run("ewfacquire.exe", $"-u -f {kind} -c deflate:{how} -d sha256 -m fixed -M physical -P {sector} -B {size} -S {e.PartBytes} {words} -t {Quote(Name(Bare(to)))} {Quote(Name(raw))}", progress, stop));
    }

    /// <summary>Read back whole, every block against its own checksum. The hashes of what it holds.</summary>
    internal static (string Md5, string Sha) Verify(string path, Action<double> progress, CancellationToken stop) => Hashes(Run("ewfverify.exe", $"-d sha256 {Quote(Name(path))}", progress, stop));

    /// <summary>One of the programs, its version and its fingerprint.</summary>
    internal static string About(string name) =>
        (EffigiTools.Talk(Program(name), "-V", _ => { }, default).Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? name) + ", sha256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Program(name))));
}
