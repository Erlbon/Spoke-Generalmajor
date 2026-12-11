using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Generalmajor.Engine;

/// <summary>Feedback goes to the project's public issues. Generalmajor only opens the page: the user reads it and sends it.</summary>
public static class Feedback
{
    public const string Project = "https://github.com/Erlbon/Spoke-Generalmajor";
    public const string Erlbon = "https://erlbon.github.io/";
    public const string Roda = "https://github.com/Erlbon/Roda";
    public const string Ianitor = "https://github.com/Erlbon/Ianitor";

    public static string Version => typeof(Feedback).Assembly.GetName().Version is { } v ? v.ToString(v.Revision > 0 ? 4 : 3) : "";

    /// <summary>The day this program was built, such as "11 Dec 2026".</summary>
    public static string BuildDate => DateTime.TryParseExact(
        typeof(Feedback).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value,
        "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : "";

    /// <summary>What helps to find a fault. Never the PC's name, serial numbers, file names or any address: the page is public.</summary>
    public static IReadOnlyList<(string Name, string Value)> About(bool admin, string tools)
    {
        string[] there = Directory.Exists(tools) ? [.. Directory.GetDirectories(tools).Select(Path.GetFileName).Where(n => n is not (null or "licenses")).Order(StringComparer.OrdinalIgnoreCase)!] : [];
        return
        [
            ("Generalmajor", Version + (BuildDate.Length > 0 ? ", built " + BuildDate : "") + (admin ? ", as administrator" : ", not as administrator")),
            ("Windows", RuntimeInformation.OSDescription),
            ("Programs beside it", there.Length > 0 ? string.Join(", ", there) : "None found"),
        ];
    }

    public static string Link(IEnumerable<(string Name, string Value)> about)
    {
        var body = "**What happened, or what would you like?**\n\n\n\n---\nAbout this PC (take out anything you do not want to share; this page is public):\n\n"
            + string.Concat(about.Select(a => $"- {a.Name}: {a.Value}\n"));
        // GitHub refuses addresses much longer than this.
        return $"{Project}/issues/new?body={Uri.EscapeDataString(body.Length > 2500 ? body[..2500] : body)}";
    }
}
