using System.Diagnostics;

namespace Generalmajor.Engine;

/// <summary>The From disk stopped answering.</summary>
public sealed class EffigiQuietException : Exception;

/// <summary>Copies areas as ddrescue does: the good parts first, quickly; what fails is left for later, when it is tried sector by sector.</summary>
public sealed class EffigiCopier(IEffigiMedium from, IEffigiMedium to, EffigiMap map, IReadOnlyList<EffigiRun> domain, int sector)
{
    private const int Big = 1 << 20, Small = 64 << 10;
    private readonly long farthest = Math.Max(1L << 30, from.Size / 100);
    private readonly Stopwatch answered = new(), saved = Stopwatch.StartNew();
    private byte[] buffer = new byte[Big];

    /// <summary>How long nothing may be read before the disk is said to have stopped answering. Zero: for ever.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>Told about every 5 seconds, when all that the map calls copied is really written.</summary>
    public Action? Save { get; init; }

    /// <summary>Told what was read, and where it was written: the place on the From disk, on the To disk, and the bytes.</summary>
    public Action<long, long, ReadOnlySpan<byte>>? Copied { get; init; }

    public int Retries { get; init; } = 3;

    private static List<EffigiRun> Of(EffigiArea a) => [new(a.InPos, a.InPos + a.Size)];

    private List<EffigiRun> Left(EffigiArea a, string states) => EffigiRun.Common(EffigiRun.Common(map.Runs(states), domain), Of(a));

    public EffigiProgress Progress(EffigiArea a) => EffigiProgress.Of(map, EffigiRun.Common(domain, Of(a)));

    public void Fast(EffigiArea a, CancellationToken stop) => Run(() =>
    {
        Sweep(a, false, true, stop);
        Sweep(a, true, true, stop);
        Sweep(a, false, false, stop);
        foreach (var r in Left(a, "*")) Trim(a, r, stop);
    });

    public void Retry(EffigiArea a, CancellationToken stop) => Run(() =>
    {
        Split(a, Left(a, "?*/"), stop);
        for (var i = 0; i < Retries; i++)
        {
            var bad = Left(a, "-");
            if (i % 2 == 1) bad.Reverse();
            foreach (var r in bad) Sectors(a, r, i % 2 == 1, stop);
        }
    });

    private void Run(Action work)
    {
        answered.Restart();
        try { work(); }
        finally { Keep(); }
    }

    private void Keep()
    {
        to.Flush();
        Save?.Invoke();
        saved.Restart();
    }

    /// <summary>One pass over what was not tried yet. After a failure it jumps ahead, farther each time, so that a bad place does not hold up the rest.</summary>
    private void Sweep(EffigiArea a, bool back, bool skips, CancellationToken stop)
    {
        var runs = Left(a, "?");
        if (back) runs.Reverse();
        var (skip, careful, next) = (0L, 0L, back ? long.MaxValue : 0L);
        foreach (var r in runs)
        {
            var pos = back ? Math.Min(r.End, next) : Math.Max(r.Start, next);
            while (back ? pos > r.Start : pos < r.End)
            {
                var n = (int)Math.Min(careful > 0 ? Small : Big, back ? pos - r.Start : r.End - pos);
                var at = back ? pos - n : pos;
                if (Copy(a, at, n, stop)) (careful, skip) = (Math.Max(0, careful - n), 0);
                else if (n > Small) { careful = Big; continue; }
                else
                {
                    map.Set(at, at + n, '*');
                    careful = Big;
                    if (skips) skip = skip == 0 ? Small : Math.Min(skip * 2, farthest);
                }
                pos = back ? at - skip : at + n + skip;
                next = pos;
            }
        }
    }

    /// <summary>Sector by sector from both ends of a block that failed, to where it fails.</summary>
    private void Trim(EffigiArea a, EffigiRun r, CancellationToken stop)
    {
        var (start, end) = (r.Start, r.End);
        while (start < end)
        {
            var ok = Copy(a, start, sector, stop);
            if (!ok) map.Set(start, start + sector, '-');
            start += sector;
            if (!ok) break;
        }
        while (start < end)
        {
            var ok = Copy(a, end - sector, sector, stop);
            if (!ok) map.Set(end - sector, end, '-');
            end -= sector;
            if (!ok) break;
        }
        map.Set(start, end, '/');
    }

    /// <summary>Splits failed runs in half (breadth-first) so readable pockets are rescued in larger reads before falling back to single sectors.</summary>
    private void Split(EffigiArea a, IReadOnlyList<EffigiRun> runs, CancellationToken stop)
    {
        var queue = new Queue<EffigiRun>(runs);
        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            if (r.Length <= sector)
            {
                if (!Copy(a, r.Start, (int)r.Length, stop)) map.Set(r.Start, r.End, '-');
                continue;
            }
            var mid = r.Start + r.Length / sector / 2 * sector;
            foreach (var half in new[] { new EffigiRun(r.Start, mid), new EffigiRun(mid, r.End) })
            {
                if (half.Length <= 0) continue;
                if (half.Length <= Big && Copy(a, half.Start, (int)half.Length, stop)) continue;
                if (half.Length <= sector) map.Set(half.Start, half.End, '-');
                else queue.Enqueue(half);
            }
        }
    }

    private void Sectors(EffigiArea a, EffigiRun r, bool back, CancellationToken stop)
    {
        for (var pos = back ? r.End - sector : r.Start; back ? pos >= r.Start : pos < r.End; pos += back ? -sector : sector)
            if (!Copy(a, pos, sector, stop)) map.Set(pos, pos + sector, '-');
    }

    private bool Copy(EffigiArea a, long at, int count, CancellationToken stop)
    {
        if (!Read(at, count, stop)) return false;
        to.Write(at - a.InPos + a.OutPos, buffer, count);
        Copied?.Invoke(at, at - a.InPos + a.OutPos, buffer.AsSpan(0, count));
        map.Set(at, at + count, '+');
        if (saved.ElapsedMilliseconds >= 5000) Keep();
        return true;
    }

    /// <summary>Reads in another thread, so that a disk that hangs cannot hang the copy.</summary>
    private bool Read(long at, int count, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var b = buffer;
        var read = Task.Run(() => from.Read(at, b, count), CancellationToken.None);
        while (!read.IsCompleted)
        {
            if (Timeout > TimeSpan.Zero && answered.Elapsed >= Timeout) Leave(read, new EffigiQuietException());
            if (stop.IsCancellationRequested && Task.WaitAny([read], 2000) < 0) Leave(read, new OperationCanceledException());
            Task.WaitAny([read], 200);
        }
        if (read.Exception is { InnerException: var e })
        {
            if (e is not IOException) throw e!;
            // Not ready, unplugged or gone: no bad place, but a disk that is not there.
            if ((e.HResult & 0xFFFF) is 21 or 55 or 433 or 1167 || Timeout > TimeSpan.Zero && answered.Elapsed >= Timeout) throw new EffigiQuietException();
            if (saved.ElapsedMilliseconds >= 5000) Keep();
            return false;
        }
        answered.Restart();
        return true;
    }

    /// <summary>Cancels the hung I/O so the worker thread can unwind; if the driver ignores it, the hung read keeps its own buffer.</summary>
    private void Leave(Task read, Exception why)
    {
        from.CancelPendingIo();
        Task.WaitAny([read], 250);
        read.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        buffer = new byte[Big];
        throw why;
    }
}
