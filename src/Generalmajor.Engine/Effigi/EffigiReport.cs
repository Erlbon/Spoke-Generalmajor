using System.Text;

namespace Generalmajor.Engine;

// The report of an every-byte copy, in plain text.
public sealed partial class EffigiJob
{
    /// <summary>The words about hidden space: this program does not ask the drive, and says so.</summary>
    public static string HiddenText(EffigiDisk d) => d.ImageFile.Length > 0 ? "An image file has no hidden space to look for."
        : "Hidden space was NOT checked: " + (d.IsFile || d.Disk.BusType is "File Backed Virtual" or "Virtual" ? "an image file or a virtual disk has no drive to ask." : "this version of Effigi does not ask the drive about it.");

    private string Hidden => HiddenText(old);

    private string ReportText(string state, string message)
    {
        var b = new StringBuilder();
        void L(string s = "") => b.Append(s).Append("\r\n");
        void Side(EffigiDisk d)
        {
            L(d.ImageFile.Length > 0 ? "  Image file:   " + d.ImageFile : $"  Disk number:  {d.Number} (Windows)");
            L("  Model:        " + d.Model);
            L("  Serial:       " + (d.Serial.Length > 0 ? d.Serial : "(none)"));
            L($"  Size:         {d.Size} bytes ({Words.Size(d.Size)}), {d.Sector}-byte sectors");
            L($"  Partitions:   {d.Style}, {d.Parts.Count} partition(s)");
        }
        L("EFFIGI COPY REPORT");
        L("==================");
        L("Made by Effigi in Spoke Generalmajor. This is a plain text file; the numbers are exact.");
        L();
        L("RESULT");
        L($"  State:        {state}{(message.Length > 0 ? " - " + message : "")}");
        L($"  Started:      {Started:yyyy-MM-dd HH:mm:ss}");
        L($"  Ended:        {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        L("  Mode:         " + (ask.EveryByte ? "every byte of the From disk, also its empty space (nothing changed on the copy afterwards)" : "used space only"));
        L();
        L("NOTES FROM THE PERSON WHO MADE THE COPY");
        if (ask.Notes.Trim().Length == 0) L("  (none written)");
        else foreach (var line in ask.Notes.ReplaceLineEndings("\n").Split('\n')) L("  " + line);
        L();
        L("FROM (the source)");
        Side(old);
        L();
        L("TO (the copy)");
        Side(to);
        if (to.Size > old.Size) L($"  Left-over:    the To disk is bigger by {to.Size - old.Size} bytes. Those bytes were not written and were left as they were (NIST DI-RO-13).");
        L();
        L("THE FROM DISK WAS NOT CHANGED");
        L("  Read-only in Windows: " + (readOnly.Length > 0 ? readOnly : "not recorded"));
        if (restored.Length > 0) L("  At the end:           " + restored);
        L();
        L("HIDDEN SPACE ON THE FROM DISK (HPA / DCO)");
        L("  " + Hidden);
        L("  What was and was not reached: the copy holds the From disk as Windows showed it at the start of the job.");
        L();
        L("UNREADABLE PARTS OF THE FROM DISK");
        var bad = Map is null || Plan is null ? [] : EffigiRun.Common(Map.Runs("-/*"), Plan.Domain);
        if (bad.Count == 0) L("  none: every byte that was to be copied was read.");
        else
        {
            L($"  {EffigiRun.Sum(bad)} bytes ({Words.Size(EffigiRun.Sum(bad))}) in {bad.Count} area(s). Byte positions on the From disk, start to end:");
            foreach (var r in bad.Take(200)) L($"  {r.Start} to {r.End} ({r.Length} bytes)");
            if (bad.Count > 200) L($"  ... and {bad.Count - 200} more (the full list is in unreadable-areas.txt in the copy folder)");
        }
        L("  Fill on the copy: " + fill);
        L();
        L("HASHES OF THE COPY");
        if (sha.Length > 0)
        {
            L($"  Read once from the To side after the copy: the first {old.Size} bytes (the whole copy).");
            L("  SHA-256: " + sha);
            L("  MD5:     " + md5);
        }
        else L("  not made: " + (notHashed.Length > 0 ? notHashed : "the job did not reach that step"));
        L();
        L("SECOND READ (compare the copy with the From disk)");
        L("  " + verified);
        L();
        L("TOOLS");
        L($"  Effigi's own copying code, Spoke Generalmajor {typeof(EffigiJob).Assembly.GetName().Version}");
        L();
        L("STATED DIFFERENCES FROM THE NIST SPECIFICATION (Digital Data Acquisition Tool, 2004 draft)");
        L("  DI-RO-14: a To disk smaller than the From disk is refused; Effigi does not make a cut-off copy.");
        L("  DI-RO-04, 07, 10, 12, 16 (split images, a second destination, a part of a disk, cylinder-aligned clones, hashes per block): not offered.");
        L();
        L("The full step-by-step log of this job: effigi.log in the copy folder.");
        return Ascii(b.ToString());
    }

    /// <summary>In the copy folder, beside an image file, and with the logs.</summary>
    private string WriteReport(string state, string message)
    {
        var text = ReportText(state, message);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var file = Path.Combine(Folder, $"effigi-report-{stamp}.txt");
        File.WriteAllText(file, text);
        if (to.IsImageTarget) File.WriteAllText(to.ImageFile + ".effigi-report.txt", text);
        var logs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(ask.Root)!, "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, $"effigi-report-{stamp}-{Path.GetFileName(Folder)}.txt"), text);
        return file;
    }
}
