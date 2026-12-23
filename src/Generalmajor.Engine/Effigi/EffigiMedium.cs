using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

public sealed class EffigiException(string message) : Exception(message);

/// <summary>The one place where a copy reads and writes: a disk, an image file, or a test's own.</summary>
public interface IEffigiMedium : IDisposable
{
    long Size { get; }

    /// <summary>All the bytes, or an <see cref="IOException"/>.</summary>
    void Read(long at, byte[] into, int count);

    void Write(long at, byte[] from, int count);
    void Flush();

    /// <summary>Cancels any in-flight synchronous read/write on this medium so a hung drive unwinds cleanly.</summary>
    void CancelPendingIo() { }
}

public sealed unsafe partial class EffigiMedium : IEffigiMedium
{
    private const int AlignedChunk = 1 << 20, Align = 4096;
    private readonly SafeFileHandle handle;
    private readonly bool writes, unbuffered;
    private readonly int sector;
    private byte* aligned;
    private int activeReads;

    private EffigiMedium(SafeFileHandle handle, long size, bool writes, bool unbuffered = false, int sector = 512) =>
        (this.handle, Size, this.writes, this.unbuffered, this.sector) = (handle, size, writes, unbuffered, sector is 512 or 4096 ? sector : 512);

    public long Size { get; }

    public static IEffigiMedium Open(EffigiDisk d, bool write)
    {
        if (d.Target.Length == 0) throw new EffigiException("Test disks: nothing was changed.");
        if (!d.IsFile)
        {
            if (write) return OpenDisk(d);
            var (h, direct) = RawDisk.OpenReadDirect(d.Target);
            return new EffigiMedium(h, d.Size, false, direct, d.Sector);
        }
        if (d.Target.StartsWith(@"\\.\", StringComparison.Ordinal)) throw new EffigiException("This is a disk, not an image file.");
        if (write && !d.IsImageTarget && d.ImageFile.Length > 0) throw new EffigiException("This image file is the From disk: it is only read.");
        if (d.ImageFormat == "001") return write ? throw new EffigiException("A split raw image is read-only.") : SplitMedium.Open(d.Target, d.Size);
        if (d.DirectTarget && d.ImageFormat == "vhdx") return EffigiVhdx.Open(d.Target, d.Size, write);
        return new EffigiMedium(File.OpenHandle(d.Target, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite), d.Size, write);
    }

    /// <summary>The only line that opens a real disk for writing. What the window and the job refused is refused here too.</summary>
    private static EffigiMedium OpenDisk(EffigiDisk d)
    {
        if (EffigiDisk.NeverWrite(d, Pc.IsPe) is { Length: > 0 } why) throw new EffigiException(why);
        return new(RawDisk.OpenWrite(d.Target), d.Size, true);
    }

    private void Inside(long at, int count)
    {
        if (at < 0 || count < 0 || at > Size - count) throw new EffigiException($"Outside the disk: {at}+{count} of {Size}.");
    }

    public void Read(long at, byte[] into, int count)
    {
        Inside(at, count);
        if (unbuffered) { ReadUnbuffered(at, into, count); return; }
        for (var got = 0; got < count;)
        {
            var n = RandomAccess.Read(handle, into.AsSpan(got, count - got), at + got);
            if (n <= 0) throw new IOException($"short read at {at}: {got} of {count} bytes");
            got += n;
        }
    }

    private void ReadUnbuffered(long at, byte[] into, int count)
    {
        if (aligned is null) aligned = (byte*)NativeMemory.AlignedAlloc(AlignedChunk, Align);
        Interlocked.Increment(ref activeReads);
        try
        {
            var start = at / sector * sector;
            var end = Math.Min((at + count + sector - 1) / sector * sector, Size);
            var done = 0;
            for (var pos = start; pos < end;)
            {
                var take = (int)Math.Min(AlignedChunk, end - pos);
                var span = new Span<byte>(aligned, take);
                var got = 0;
                while (got < take)
                {
                    var n = RandomAccess.Read(handle, span[got..], pos + got);
                    if (n <= 0) throw new IOException($"short read at {pos + got}: {got} of {take} bytes");
                    got += n;
                }
                var skip = (int)Math.Max(0, at - pos);
                var copy = Math.Min(take - skip, count - done);
                span.Slice(skip, copy).CopyTo(into.AsSpan(done, copy));
                done += copy;
                pos += take;
            }
        }
        finally { Interlocked.Decrement(ref activeReads); }
    }

    public void Write(long at, byte[] from, int count)
    {
        if (!writes) throw new EffigiException("This disk was opened for reading only.");
        Inside(at, count);
        RandomAccess.Write(handle, from.AsSpan(0, count), at);
    }

    public void Flush()
    {
        if (writes) RandomAccess.FlushToDisk(handle);
    }

    public void CancelPendingIo()
    {
        if (!handle.IsClosed && !handle.IsInvalid) CancelIoEx(handle, 0);
    }

    public void Dispose()
    {
        handle.Dispose();
        if (aligned is not null && Volatile.Read(ref activeReads) == 0) { NativeMemory.AlignedFree(aligned); aligned = null; }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(SafeFileHandle handle, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle handle, uint code, void* inBuffer, uint inSize, void* outBuffer, uint outSize, out uint returned, nint overlapped);

    /// <summary>The number and the size of the disk that Windows opened under that name; null when it does not say.</summary>
    private static unsafe (int Number, long Size)? Asked(SafeFileHandle h)
    {
        var number = stackalloc int[3];
        long size;
        if (!DeviceIoControl(h, 0x002D1080, null, 0, number, 12, out _, 0) || !DeviceIoControl(h, 0x0007405C, null, 0, &size, 8, out _, 0)) return null;
        return (number[1], size);
    }

    /// <summary>The handle the copy would use is that disk, and two ways of opening it see the same first and last MiB. It only reads.</summary>
    public static (bool Ok, string Message) Check(EffigiDisk d, Func<EffigiDisk, bool, IEffigiMedium>? open = null)
    {
        var bad = new List<string>();
        try
        {
            if (!d.IsFile)
            {
                using var h = RawDisk.OpenRead(d.Target);
                if (Asked(h) is not { } a) bad.Add("Windows does not say which disk it is");
                else if (a.Number != d.Number || a.Size != d.Size) bad.Add($"{d.Target} is disk {a.Number} of {a.Size} bytes");
            }
            if (bad.Count == 0)
            {
                var n = (int)Math.Min(1 << 20, d.Size);
                using var first = (open ?? Open)(d, false);
                foreach (var (at, name) in new[] { (0L, "first"), (d.Size - n, "last") })
                {
                    var (x, y) = (new byte[n], new byte[n]);
                    try
                    {
                        first.Read(at, x, n);
                        using var second = Open(d, false);
                        second.Read(at, y, n);
                        if (!x.AsSpan().SequenceEqual(y)) bad.Add(name + " MiB differs");
                    }
                    catch (IOException) { bad.Add(name + " MiB differs"); }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { bad.Add("it cannot be opened for reading: " + e.Message.TrimEnd('.')); }
        return bad.Count == 0 ? (true, $"disk {d.Number} (first and last MiB identical)")
            : (false, $"The copy tool and Windows do not see the same data on disk {d.Number}, so nothing was copied. Unplug extra disks, press Look again and try once more. (Details: {string.Join(", ", bad)}; {d.Target}.)");
    }

    /// <summary>Windows lets go of what it holds of a closed file in memory, so that the next read comes from the disk.</summary>
    internal static void Forget(string file) => File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, (FileOptions)0x20000000).Dispose();

    /// <summary>Parts of the file that are never written take no room. Where the file system has no sparse files it changes nothing.</summary>
    internal static unsafe void MakeSparse(string file, bool sparse = true)
    {
        using var h = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var set = sparse ? (byte)1 : (byte)0;
        if (!DeviceIoControl(h, 0x000900C4, &set, 1, null, 0, out _, 0) && !sparse && File.GetAttributes(file).HasFlag(FileAttributes.SparseFile)) throw new IOException(Marshal.GetLastPInvokeErrorMessage());
    }

    /// <summary>A split raw image (.001, .002, ...) read directly across its parts without unpacking.</summary>
    private sealed class SplitMedium(IReadOnlyList<(long Start, long End, SafeFileHandle Handle)> parts, long size) : IEffigiMedium
    {
        public long Size => size;

        public static SplitMedium Open(string first, long size)
        {
            var (files, why) = EffigiImages.SplitParts(first);
            if (files is null) throw new IOException(why);
            var opened = new List<(long Start, long End, SafeFileHandle Handle)>(files.Count);
            long pos = 0;
            try
            {
                foreach (var f in files)
                {
                    var len = new FileInfo(f).Length;
                    opened.Add((pos, pos + len, File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)));
                    pos += len;
                }
                return new(opened, size > 0 ? size : pos);
            }
            catch
            {
                foreach (var p in opened) p.Handle.Dispose();
                throw;
            }
        }

        public void Read(long at, byte[] into, int count)
        {
            if (at < 0 || count < 0 || at > size - count) throw new EffigiException($"Outside the disk: {at}+{count} of {size}.");
            var done = 0;
            while (done < count)
            {
                var pos = at + done;
                var part = parts.FirstOrDefault(p => pos >= p.Start && pos < p.End);
                if (part.Handle is null) throw new IOException($"short read at {pos}: past end of split image");
                var take = (int)Math.Min(count - done, part.End - pos);
                var n = RandomAccess.Read(part.Handle, into.AsSpan(done, take), pos - part.Start);
                if (n <= 0) throw new IOException($"short read at {pos}: {done} of {count} bytes");
                done += n;
            }
        }

        public void Write(long at, byte[] from, int count) => throw new EffigiException("This split raw image was opened for reading only.");
        public void Flush() { }

        public void Dispose()
        {
            foreach (var p in parts) p.Handle.Dispose();
        }
    }
}

public static class EffigiMediumBytes
{
    /// <summary>Any bytes, read as whole sectors.</summary>
    public static byte[] Bytes(this IEffigiMedium m, long at, int count, int sector = 512)
    {
        var start = at / sector * sector;
        var end = Math.Min((at + count + sector - 1) / sector * sector, m.Size);
        var b = new byte[end - start];
        m.Read(start, b, b.Length);
        return b.AsSpan((int)(at - start), count).ToArray();
    }
}
