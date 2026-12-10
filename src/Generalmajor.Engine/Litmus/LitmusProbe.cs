using System.Buffers.Binary;
using System.Diagnostics;

namespace Generalmajor.Engine;

/// <summary>Every block the probe writes over, saved first, in memory and (in use) in a file until it is back. The file is Ianitor's own format.</summary>
public sealed class LitmusJournal : IDisposable
{
    private readonly FileStream? file;
    private readonly string path;

    public sealed record Item(long At, byte[] Data);

    public sealed record Saved(long Claimed, IReadOnlyList<Item> Items, bool Torn);

    public List<Item> Items { get; } = [];

    public LitmusJournal(string path, long claimed)
    {
        this.path = path;
        if (path.Length == 0) return;
        // Never over another one: it may be all that is left of what was on a drive.
        file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        Span<byte> head = stackalloc byte[16];
        "IANFCJ01"u8.CopyTo(head);
        BinaryPrimitives.WriteInt64LittleEndian(head[8..], claimed);
        file.Write(head);
        file.Flush(true);
    }

    public void Add(long at, byte[] data)
    {
        Items.Add(new(at, data));
        if (file is null) return;
        Span<byte> head = stackalloc byte[12];
        BinaryPrimitives.WriteInt64LittleEndian(head, at);
        BinaryPrimitives.WriteInt32LittleEndian(head[8..], data.Length);
        file.Write(head);
        file.Write(data);
        file.Flush(true);
    }

    public static Saved Read(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 16 || !b.AsSpan().StartsWith("IANFCJ01"u8)) throw new InvalidDataException(path + " is not a Litmus journal.");
        var items = new List<Item>();
        var torn = false;
        for (var o = 16; o + 12 <= b.Length;)
        {
            var n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o + 8));
            if (n <= 0 || n > b.Length - o - 12) { torn = true; break; }
            items.Add(new(BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o)), b.AsSpan(o + 12, n).ToArray()));
            o += 12 + n;
        }
        return new(BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(8)), items, torn);
    }

    /// <summary>Puts every block back, the last saved first: where two places are really one, the copy read first is written last and wins.</summary>
    /// <param name="module">Known from the probe: two places that are one are checked once.</param>
    /// <param name="real">Places past it are not checked: the drive does not keep them.</param>
    public static (int Written, int Mismatch) Restore(ILitmusDevice drive, IReadOnlyList<Item> items, long module = 0, long real = 0)
    {
        foreach (var i in items.Reverse()) drive.Write(i.At, i.Data);
        drive.Flush();
        var seen = new HashSet<long>();
        var bad = 0;
        foreach (var i in items)
        {
            var cell = module > 0 ? i.At % module : i.At;
            if (real > 0 && cell >= real || !seen.Add(cell)) continue;
            if (!drive.Read(i.At, i.Data.Length).AsSpan().SequenceEqual(i.Data)) bad++;
        }
        return (items.Count, bad);
    }

    public void Delete()
    {
        Dispose();
        try { if (path.Length > 0) File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => file?.Dispose();
}

public sealed class LitmusProbeResult
{
    public long Claimed { get; init; }
    public long Real { get; set; }

    /// <summary>real, fake, damaged, broken or error.</summary>
    public string Verdict { get; set; } = "";

    /// <summary>Past its real size it goes round to the start ("wrap") or loses what is written ("drop").</summary>
    public string Kind { get; set; } = "";

    public long Module { get; set; }
    public int Tests { get; set; }
    public double Seconds { get; set; }
    public bool Restored { get; set; }
    public string RestoreNote { get; set; } = "";
    public long BadAt { get; set; } = -1;
    public List<string> Log { get; init; } = [];
}

/// <summary>The quick probe: the drive's real size in seconds, and its files stay. The method is f3probe's (Fight Flash Fraud, by Digirati); the code is our own.</summary>
public static class LitmusProbe
{
    private const int Block = LitmusPattern.Block;

    /// <summary>In the gap before the first partition.</summary>
    private const long Base = 65536;

    /// <summary>Written again after every test, so that a fake cannot answer from a small cache.</summary>
    private const long Zone = Base + Block;

    private const int ZoneBytes = 1 << 20;

    /// <param name="onTest">After every test: tests done, and about how many in all.</param>
    public static LitmusProbeResult Run(ILitmusDevice drive, string journalPath = "", Action<string>? say = null, Action<int, int>? onTest = null)
    {
        var clock = Stopwatch.StartNew();
        using var pattern = new LitmusPattern();
        using var journal = new LitmusJournal(journalPath, drive.Length);
        var r = new LitmusProbeResult { Claimed = drive.Length };
        var baseMark = pattern.Bytes(Base, Block);
        var fills = 0;
        var expect = 16 + 1 + (int)Math.Ceiling(Math.Log2(Math.Max(2.0, (drive.Length - Base) / (double)(2 << 20))));

        void Say(string t)
        {
            r.Log.Add(t);
            say?.Invoke(t);
        }
        void Put(long at, byte[] data)
        {
            journal.Add(at, drive.Read(at, data.Length));
            drive.Write(at, data);
        }
        void Flush()
        {
            drive.Write(Zone, pattern.Bytes((64L << 40) + ++fills * (long)ZoneBytes, ZoneBytes));
            drive.Flush();
        }
        // "good", "bad" (the place does not keep it) or "wrap" (it landed on the base)
        string Test(long at)
        {
            r.Tests++;
            onTest?.Invoke(r.Tests, Math.Max(expect, r.Tests));
            var mark = pattern.Bytes(at, Block);
            Put(at, mark);
            Flush();
            var b = drive.Read(Base, Block);
            if (!b.AsSpan().SequenceEqual(baseMark))
            {
                drive.Write(Base, baseMark);
                drive.Flush();
                return b.AsSpan().SequenceEqual(mark) ? "wrap" : "bad";
            }
            return drive.Read(at, Block).AsSpan().SequenceEqual(mark) ? "good" : "bad";
        }

        try
        {
            if (drive.Length < 4 << 20) throw new InvalidOperationException("This drive is smaller than 4 MB; there is nothing to probe.");
            Say($"Says it holds {Litmus.Size(drive.Length)}.");
            Put(Base, baseMark);
            journal.Add(Zone, drive.Read(Zone, ZoneBytes));
            Flush();
            if (!drive.Read(Base, Block).AsSpan().SequenceEqual(baseMark))
            {
                r.Verdict = "broken";
                Say("It does not even keep what is written near its start.");
            }
            else
            {
                // Doubling, to the first place that is not its own.
                var last = (drive.Length - Block) / Block * Block;
                var (low, high) = (Zone + ZoneBytes, -1L);
                for (var k = 21; ; k++)
                {
                    var at = Math.Min(Base + (1L << k), last);
                    var t = Test(at);
                    if (t != "good")
                    {
                        high = at;
                        if (t == "wrap")
                        {
                            (r.Kind, r.Module) = ("wrap", at - Base);
                            Say($"Writing at {Litmus.Size(at)} landed back at the start: it wraps round at {Litmus.Size(r.Module)}.");
                        }
                        else
                        {
                            r.Kind = "drop";
                            Say($"Nothing written at {Litmus.Size(at)} could be read back.");
                        }
                        break;
                    }
                    low = at;
                    if (at >= last) break;
                }
                if (high >= 0)
                {
                    // It holds no more than where it wraps: past that, a place reads back as itself.
                    if (r.Kind == "wrap" && r.Module > low && r.Module < high) high = r.Module;
                    expect = r.Tests + 16 + (int)Math.Ceiling(Math.Log2(Math.Max(2.0, (high - low) / (double)Block)));
                    while (high - low > Block)
                    {
                        var mid = low + (high - low) / 2 / Block * Block;
                        if (mid <= low) break;
                        if (Test(mid) == "good") low = mid;
                        else high = mid;
                    }
                    r.Real = low + Block;
                }
                else r.Real = drive.Length;
                // Sixteen places over the good part, for a drive that is bad in the middle.
                var (top, from) = (r.Real - Block, Zone + ZoneBytes);
                expect = r.Tests + 16;
                for (var i = 1; i <= 16 && top > from; i++)
                {
                    var at = from + (long)Math.Floor((double)(top - from) * i / 17 / Block) * Block;
                    if (Test(at) == "good") continue;
                    r.BadAt = at;
                    break;
                }
                if (r.BadAt >= 0)
                {
                    r.Verdict = "damaged";
                    Say($"A place inside the good part, at {Litmus.Size(r.BadAt)}, did not keep what was written.");
                }
                else if (r.Real >= drive.Length)
                {
                    r.Verdict = "real";
                    Say("Every place tested kept what was written: the size is real.");
                }
                else
                {
                    r.Verdict = "fake";
                    Say($"Really holds about {Litmus.Size(r.Real)}.");
                }
            }
        }
        catch (Exception e)
        {
            r.Verdict = "error";
            Say("Stopped: " + e.Message);
        }
        finally
        {
            try
            {
                var (_, bad) = LitmusJournal.Restore(drive, journal.Items, r.Module, r.Verdict is "fake" or "damaged" ? r.Real : 0);
                r.Restored = bad == 0;
                r.RestoreNote = $"Put back {journal.Items.Count} saved blocks; " + (bad > 0 ? $"{bad} did not read back the same." : "all read back the same.");
            }
            catch (Exception e) { r.RestoreNote = "Putting the saved blocks back failed: " + e.Message; }
            Say(r.RestoreNote);
            if (r.Restored) journal.Delete();
            r.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
        }
        return r;
    }
}
