using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>Where the fill test keeps its test files.</summary>
public interface ILitmusStore : IDisposable
{
    long Free { get; }

    /// <param name="next">The piece from this place on; null: stop here.</param>
    void Write(int file, long size, int chunk, Func<long, byte[]?> next);

    void Read(int file, long at, Span<byte> into);

    /// <summary>Takes every test file away, and gives how many there were. An error when one stays.</summary>
    int Remove();
}

/// <summary>Real files in one folder of a volume, past Windows' cache.</summary>
public sealed class LitmusFolderStore : ILitmusStore
{
    private const FileOptions options = (FileOptions)0x20000000 | FileOptions.WriteThrough;
    private readonly LitmusBuffer buffer = new(1 << 20);
    private SafeFileHandle? open;
    private int openFile = -1;

    public LitmusFolderStore(string root)
    {
        Folder = Path.Combine(root, "IanitorFakeCheck");
        // A link there would put the test files, and their removal, on another drive.
        if (Directory.Exists(Folder) && File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint)) throw new LitmusRefusal($"{Folder} is a link to another place.");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public long Free => new DriveInfo(Folder[..1]).AvailableFreeSpace;

    private string PathOf(int file) => Path.Combine(Folder, $"{file:D4}.fc");

    public void Write(int file, long size, int chunk, Func<long, byte[]?> next)
    {
        using var h = File.OpenHandle(PathOf(file), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, options);
        for (long o = 0; o < size; o += chunk)
        {
            if (next(o) is not { } data) return;
            data.CopyTo(buffer.Span);
            RandomAccess.Write(h, buffer.Span[..data.Length], o);
        }
        RandomAccess.FlushToDisk(h);
    }

    public void Read(int file, long at, Span<byte> into)
    {
        if (openFile != file)
        {
            open?.Dispose();
            open = File.OpenHandle(PathOf(file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, options);
            openFile = file;
        }
        var n = RandomAccess.Read(open!, buffer.Span[..into.Length], at);
        buffer.Span[..n].CopyTo(into);
        into[n..].Clear();
    }

    public int Remove()
    {
        Close();
        var n = 0;
        Exception? failed = null;
        foreach (var f in Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.fc") : [])
        {
            try { File.Delete(f); n++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = e; }
        }
        if (failed is not null) throw new IOException($"test files are still in {Folder}: {failed.Message}");
        // Only when nothing is left in it.
        try { Directory.Delete(Folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return n;
    }

    private void Close()
    {
        open?.Dispose();
        (open, openFile) = (null, -1);
    }

    public void Dispose()
    {
        Close();
        buffer.Dispose();
    }
}

/// <summary>Test files laid end to end on a pretend drive, after 1 MiB for a "file system".</summary>
public sealed class LitmusPretendStore(ILitmusDevice drive) : ILitmusStore
{
    private readonly Dictionary<int, long> places = [];
    private long next = 1 << 20;

    public long Free => drive.Length - next;

    public void Write(int file, long size, int chunk, Func<long, byte[]?> next)
    {
        var at = places[file] = this.next;
        this.next += size;
        for (long o = 0; o < size; o += chunk)
        {
            if (next(o) is not { } data) return;
            drive.Write(at + o, data);
        }
        drive.Flush();
    }

    public void Read(int file, long at, Span<byte> into) => drive.Read(places[file] + at, into);

    public int Remove()
    {
        places.Clear();
        next = 1 << 20;
        return 0;
    }

    public void Dispose() => drive.Dispose();
}

public sealed class LitmusFillResult
{
    public long Total { get; set; }
    public long Written { get; set; }
    public long Good { get; set; }
    public long Over { get; set; }
    public long Changed { get; set; }
    public long FirstBad { get; set; } = -1;
    public long OverFrom { get; set; } = -1;

    /// <summary>good, bad, stopped, nospace or error.</summary>
    public string Verdict { get; set; } = "";

    public double WriteMBs { get; set; }
    public double ReadMBs { get; set; }
    public int Files { get; set; }
    public int Removed { get; set; }

    /// <summary>What stopped it.</summary>
    public string Error { get; set; } = "";

    /// <summary>Why test files are still on the drive.</summary>
    public string NotRemoved { get; set; } = "";

    public double Seconds { get; set; }

    /// <summary>Every byte was read back.</summary>
    public bool FullRead { get; set; }

    public List<string> Log { get; init; } = [];
}

public sealed record LitmusFillProgress(bool Writing, long Done, long Of, double WriteMBs, double ReadMBs);

/// <summary>The fill test: the free space filled with test files, checked as it goes, and read back. The method is f3write's and f3read's; the code is our own.</summary>
public static class LitmusFill
{
    private const double MB = 1 << 20;

    /// <param name="limit">At most this much is written (tests).</param>
    public static LitmusFillResult Run(ILitmusStore store, long fileBytes = 1 << 30, int chunk = 1 << 20, long margin = 16 << 20, long limit = 0, Action<LitmusFillProgress>? progress = null, CancellationToken stop = default)
    {
        using var pattern = new LitmusPattern();
        var clock = Stopwatch.StartNew();
        var (writeClock, readClock) = (new Stopwatch(), new Stopwatch());
        var free = Math.Max(0, store.Free - margin);
        if (limit > 0) free = Math.Min(free, limit);
        var total = free / chunk * chunk;
        var r = new LitmusFillResult { Total = total };
        var files = new List<(int Number, long Place, long Size)>();
        var (data, got, want) = (new byte[chunk], new byte[chunk], new byte[chunk]);

        static double Speed(long bytes, Stopwatch w) => w.Elapsed.TotalSeconds > 0 ? bytes / MB / w.Elapsed.TotalSeconds : 0;
        void Report(bool writing, long done) => progress?.Invoke(new(writing, done, total, Speed(r.Written, writeClock), Speed(r.Good + r.Over + r.Changed, readClock)));
        // One piece of a file: true when it is right.
        bool Check((int Number, long Place, long Size) f, long at, bool count)
        {
            readClock.Start();
            store.Read(f.Number, at, got);
            readClock.Stop();
            pattern.Fill(f.Place + at, want);
            var m = pattern.Measure(got, want, f.Place + at);
            if (count) (r.Good, r.Over, r.Changed) = (r.Good + m.Good, r.Over + m.Over, r.Changed + m.Changed);
            if (m.FirstBad >= 0 && (r.FirstBad < 0 || m.FirstBad < r.FirstBad)) r.FirstBad = m.FirstBad;
            if (m.OverFrom >= 0 && r.OverFrom < 0) r.OverFrom = m.OverFrom;
            return m.FirstBad < 0;
        }
        // The first and the last piece of a file, and up to 14 between: the read-back at the end checks every byte.
        bool Samples((int Number, long Place, long Size) f)
        {
            var pieces = f.Size / chunk;
            return Enumerable.Range(1, 14).Select(k => k * pieces / 15).Append(0).Append(pieces - 1).Distinct().Order().All(p => Check(f, p * chunk, false));
        }

        try
        {
            if (total < chunk)
            {
                r.Verdict = "nospace";
                r.Log.Add("There is not enough free space to test.");
                return r;
            }
            var (fault, cut) = (false, false);
            for (long place = 0; place < total && !fault;)
            {
                if (stop.IsCancellationRequested) break;
                var f = (Number: files.Count + 1, Place: place, Size: Math.Min(fileBytes, total - place));
                writeClock.Start();
                store.Write(f.Number, f.Size, chunk, o =>
                {
                    r.Written = f.Place + o;
                    if (stop.IsCancellationRequested)
                    {
                        cut = true;
                        return null;
                    }
                    if (o > 0 && o / chunk % 64 == 0)
                    {
                        writeClock.Stop();
                        Report(true, r.Written);
                        writeClock.Start();
                    }
                    pattern.Fill(f.Place + o, data);
                    return data;
                });
                writeClock.Stop();
                if (cut) break;
                files.Add(f);
                r.Files = files.Count;
                r.Written = place + f.Size;
                Report(true, r.Written);
                // This file, then one piece of every earlier one, in a different place each time.
                fault = !Samples(f) || !files.Take(files.Count - 1).All(e => Check(e, (f.Number * 7919L + e.Number * 104729L) % (e.Size / chunk) * chunk, false));
                place += f.Size;
            }
            if (fault)
            {
                r.Verdict = "bad";
                r.Log.Add($"Fault found: the test data goes bad from about {Litmus.Size(r.FirstBad)} in.");
                if (r.OverFrom >= 0) r.Log.Add($"That place holds data written at {Litmus.Size(r.OverFrom)}: the drive wraps round.");
            }
            else if (stop.IsCancellationRequested)
            {
                r.Verdict = "stopped";
                r.Log.Add($"Stopped by the user after {Litmus.Size(r.Written)}.");
            }
            else
            {
                r.FullRead = true;
                long done = 0;
                foreach (var f in files)
                {
                    for (long o = 0; o < f.Size && !stop.IsCancellationRequested; o += chunk)
                    {
                        Check(f, o, true);
                        done += chunk;
                        if (done / chunk % 64 == 0) Report(false, done);
                    }
                    Report(false, done);
                }
                if (stop.IsCancellationRequested)
                {
                    r.Verdict = "stopped";
                    r.Log.Add("Stopped by the user while reading back.");
                }
                else if (r.Over == 0 && r.Changed == 0)
                {
                    r.Verdict = "good";
                    r.Log.Add($"All {Litmus.Size(r.Good)} of test data read back right.");
                }
                else
                {
                    r.Verdict = "bad";
                    r.Log.Add($"Read back: {Litmus.Size(r.Good)} good, {Litmus.Size(r.Over)} overwritten, {Litmus.Size(r.Changed)} changed.");
                }
            }
        }
        catch (Exception e)
        {
            (r.Verdict, r.Error) = ("error", e.Message);
            r.Log.Add("Stopped: " + e.Message);
        }
        finally
        {
            writeClock.Stop();
            readClock.Stop();
            try { r.Removed = store.Remove(); } catch (Exception e) { r.NotRemoved = e.Message; r.Log.Add("Removing the test files failed: " + e.Message); }
            r.WriteMBs = Math.Round(Speed(r.Written, writeClock), 1);
            if (r.FullRead) r.ReadMBs = Math.Round(Speed(r.Good + r.Over + r.Changed, readClock), 1);
            r.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
        }
        return r;
    }
}
