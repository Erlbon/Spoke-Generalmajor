using System.Globalization;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>The words of the fake drive check, and its report.</summary>
public static class LitmusReport
{
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    public static string Duration(double seconds)
    {
        if (seconds < 60) return (int)Math.Round(seconds) + " s";
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:D2} min" : $"{t.Minutes} min {t.Seconds:D2} s";
    }

    public static string Speed(double mbs) => mbs.ToString(inv) + " MB/s";

    /// <summary>One line for the window and the report.</summary>
    public static string Verdict(LitmusProbeResult? probe, LitmusFillResult? fill) => Found(probe, fill) + (probe is { Restored: false, RestoreNote.Length: > 0 } ? " WARNING: what the quick probe wrote over was not all put back as it was, so files on the drive may be damaged." : "");

    private static string Found(LitmusProbeResult? probe, LitmusFillResult? fill) => (probe?.Verdict, fill?.Verdict) switch
    {
        ("fake", _) => $"FAKE: it says {Litmus.Size(probe!.Claimed)} but only holds about {Litmus.Size(probe.Real)}. Do not store anything important on it. You can make it usable at its real size.",
        ("damaged", _) => "DAMAGED: part of it does not keep what is written. Do not store files you need on it.",
        ("broken", _) => "FAILED: it does not keep what is written near its start. Do not use it.",
        ("error", _) => "The quick check could not finish. Nothing is known about this drive yet. Try again.",
        (_, "good") => "GOOD: the size is real and all the free space read back correctly.",
        (_, "bad") => "DAMAGED: the free space does not keep what is written. Do not store files you need on it.",
        (_, "stopped") => "The size is real; the full test was stopped before the end.",
        (_, "error") => $"NOT FINISHED: the full test stopped on an error ({fill!.Error.TrimEnd('.')}). The drive may be failing, or it was taken out. Do not trust it before a full test has finished.",
        (_, "nospace") => "The size is real; there was no free space for a full test.",
        ("real", _) => "REAL SIZE: every place tested kept what was written. The full test checks every byte.",
        _ => "",
    };

    public static string Text(Disk d, LitmusProbeResult? probe, LitmusFillResult? fill, string fix = "", string runOn = "")
    {
        var l = new List<string> { "LITMUS - FAKE DRIVE CHECK (made by Ianitor)", "Time:       " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv) };
        if (runOn.Length > 0) l.Add("Run on:     " + runOn);
        l.Add($"Drive:      {d.Model}  (disk {d.Number}, {d.BusType})");
        if (d.Serial.Length > 0) l.Add("Serial:     " + d.Serial);
        l.Add($"Size on the label: {Litmus.Size(d.Size)}  ({d.Size.ToString(inv)} bytes)");
        l.Add("");
        l.Add("VERDICT:    " + Verdict(probe, fill));
        if (probe is not null)
        {
            l.Add("");
            l.Add("Quick probe");
            l.Add($"  Real size:  about {Litmus.Size(probe.Real)}  ({probe.Real.ToString(inv)} bytes)");
            if (probe.Kind == "wrap") l.Add($"  Wraps at:   {Litmus.Size(probe.Module)} (data written past this point overwrites the start of the drive)");
            if (probe.Kind == "drop") l.Add("  Beyond that point: data is lost");
            l.Add($"  Places tested: {probe.Tests} ({Duration(probe.Seconds)})");
            var note = Regex.Replace(probe.RestoreNote, @"^Put back (\d+) saved blocks; all read back the same\.$", "$1 saved blocks were put back; all of them read back the same.");
            l.Add("  Your files on the drive: " + Regex.Replace(note, @"^Put back (\d+) saved blocks; (\d+) did not read back the same\.$", "$1 saved blocks were put back; $2 did not read back the same."));
            l.AddRange(probe.Log.Select(t => "  - " + t));
        }
        if (fill is not null)
        {
            l.Add("");
            l.Add("Fill test");
            l.Add($"  Written:    {Litmus.Size(fill.Written)} of {Litmus.Size(fill.Total)} free, at {Speed(fill.WriteMBs)}");
            if (fill.FullRead)
            {
                l.Add($"  Read back:  {Litmus.Size(fill.Good + fill.Over + fill.Changed)} at {Speed(fill.ReadMBs)}");
                l.Add("  Good:       " + Litmus.Size(fill.Good));
                l.Add("  Overwritten: " + Litmus.Size(fill.Over));
                l.Add("  Changed:    " + Litmus.Size(fill.Changed));
            }
            if (fill.FirstBad >= 0) l.Add($"  Bad from:   about {Litmus.Size(fill.FirstBad)} into the test data");
            l.Add($"  Time:       {Duration(fill.Seconds)}; {(fill.NotRemoved.Length > 0 ? "NOT all test files were deleted" : $"test files deleted: {fill.Removed}")}");
            l.AddRange(fill.Log.Select(t => "  - " + t));
        }
        if (fix.Length > 0)
        {
            l.Add("");
            l.Add("Made usable at its real size");
            l.Add("  " + fix);
        }
        l.Add("");
        l.Add("Method after f3 (Fight Flash Fraud) by Digirati. Ianitor's own code.");
        if (probe?.Verdict == "fake") l.Add("Thought internalised: The stick lied about its size. You will never trust a 2 TB stick for 9 euros again.");
        return string.Join("\r\n", l);
    }
}
