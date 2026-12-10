using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>The one way Litmus reads and writes a drive. Every place and count is a whole number of 4 KiB blocks.</summary>
public interface ILitmusDevice : IDisposable
{
    /// <summary>The size the drive says it has.</summary>
    long Length { get; }

    void Read(long at, Span<byte> into);
    void Write(long at, ReadOnlySpan<byte> data);
    void Flush();

    byte[] Read(long at, int count)
    {
        var b = new byte[count];
        Read(at, b);
        return b;
    }
}

/// <summary>A pretend drive: a file that acts like a fake stick.</summary>
/// <param name="Real">The bytes it really keeps.</param>
/// <param name="Module">Where its addresses wrap round; 0: what is written past Real is lost.</param>
/// <param name="CacheBlocks">It answers the last blocks written from a small cache.</param>
public sealed record LitmusPretend(string File, long Real, long Module = 0, int CacheBlocks = 0);

public sealed class LitmusFileDevice : ILitmusDevice
{
    private readonly FileStream file;
    private readonly LitmusPretend pretend;
    private readonly Dictionary<long, byte[]> cache = [];
    private readonly Queue<long> order = [];

    public LitmusFileDevice(LitmusPretend pretend, long claimed)
    {
        (this.pretend, Length) = (pretend, claimed);
        file = new(pretend.File, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (file.Length != pretend.Real) file.SetLength(pretend.Real);
    }

    public long Length { get; }

    /// <summary>Where it really puts a block; -1: nowhere.</summary>
    private long Place(long at)
    {
        var p = pretend.Module > 0 ? at % pretend.Module : at;
        return p < pretend.Real ? p : -1;
    }

    public void Read(long at, Span<byte> into)
    {
        if (at < 0 || at + into.Length > Length) throw new IOException($"Read past the end of the drive ({at}).");
        for (var o = 0; o < into.Length; o += LitmusPattern.Block)
        {
            var block = into.Slice(o, LitmusPattern.Block);
            if (cache.TryGetValue(at + o, out var kept)) { kept.CopyTo(block); continue; }
            block.Clear();
            if (Place(at + o) is not (>= 0 and var p)) continue;
            file.Position = p;
            file.ReadAtLeast(block, block.Length, false);
        }
    }

    public void Write(long at, ReadOnlySpan<byte> data)
    {
        if (at < 0 || at + data.Length > Length) throw new IOException($"Write past the end of the drive ({at}).");
        for (var o = 0; o < data.Length; o += LitmusPattern.Block)
        {
            var block = data.Slice(o, LitmusPattern.Block);
            if (pretend.CacheBlocks > 0)
            {
                if (!cache.ContainsKey(at + o)) order.Enqueue(at + o);
                cache[at + o] = block.ToArray();
                while (order.Count > pretend.CacheBlocks) cache.Remove(order.Dequeue());
            }
            if (Place(at + o) is not (>= 0 and var p)) continue;
            file.Position = p;
            file.Write(block);
        }
    }

    public void Flush() => file.Flush();

    public void Dispose() => file.Dispose();
}

/// <summary>Page-aligned memory: reading and writing past Windows' cache needs it.</summary>
internal sealed unsafe class LitmusBuffer(int size) : IDisposable
{
    private byte* memory = (byte*)NativeMemory.AlignedAlloc((nuint)size, 4096);

    public Span<byte> Span => memory is null ? throw new ObjectDisposedException(nameof(LitmusBuffer)) : new(memory, size);

    public void Dispose()
    {
        NativeMemory.AlignedFree(memory);
        memory = null;
    }
}

/// <summary>A real disk, past Windows' cache: what is read back comes from the drive itself.</summary>
internal sealed unsafe partial class LitmusRawDevice : ILitmusDevice
{
    private const uint ReadWrite = 0xC0000000, ShareReadWrite = 3, OpenExisting = 3, NoBufferingWriteThrough = 0xA0000000;
    private const uint GetLength = 0x0007405C, LockVolume = 0x00090018, UnlockVolume = 0x0009001C, DismountVolume = 0x00090020;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle handle, uint code, void* inBuffer, uint inSize, void* outBuffer, uint outSize, out uint returned, nint overlapped);

    private static string LastError() => Marshal.GetLastPInvokeError() is var e ? $"{new Win32Exception(e).Message} ({e})" : "";

    private static SafeFileHandle OpenPath(string path)
    {
        var h = CreateFile(path, ReadWrite, ShareReadWrite, 0, OpenExisting, NoBufferingWriteThrough, 0);
        if (!h.IsInvalid) return h;
        var why = LastError();
        h.Dispose();
        throw new IOException($"Could not open {path}: {why}");
    }

    private readonly SafeFileHandle handle;
    private readonly LitmusBuffer buffer = new(1 << 20);

    public LitmusRawDevice(int disk)
    {
        var path = RawDisk.Name(disk);
        handle = OpenPath(path);
        long length = 0;
        if (!DeviceIoControl(handle, GetLength, null, 0, &length, sizeof(long), out _, 0) || length <= 0)
        {
            Dispose();
            throw new IOException($"Could not read the size of {path}.");
        }
        Length = length;
    }

    public long Length { get; }

    public void Read(long at, Span<byte> into)
    {
        if (at < 0 || at + into.Length > Length) throw new IOException($"Read past the end of the drive ({at}).");
        for (var done = 0; done < into.Length;)
        {
            var b = buffer.Span[..Math.Min(into.Length - done, buffer.Span.Length)];
            if (RandomAccess.Read(handle, b, at + done) != b.Length) throw new IOException($"Read at {at + done} failed: the drive gave too little.");
            b.CopyTo(into[done..]);
            done += b.Length;
        }
    }

    public void Write(long at, ReadOnlySpan<byte> data)
    {
        if (at < 0 || at + data.Length > Length) throw new IOException($"Write past the end of the drive ({at}).");
        for (var done = 0; done < data.Length;)
        {
            var b = buffer.Span[..Math.Min(data.Length - done, buffer.Span.Length)];
            data.Slice(done, b.Length).CopyTo(b);
            RandomAccess.Write(handle, b, at + done);
            done += b.Length;
        }
    }

    /// <summary>Every write went through already, and what counts is read back: a drive that does not know this is no fault.</summary>
    public void Flush() { try { RandomAccess.FlushToDisk(handle); } catch (IOException) { } }

    public void Dispose()
    {
        handle.Dispose();
        buffer.Dispose();
    }

    /// <summary>Holds a disk's volumes: Windows lets raw writes over a volume only while it is locked, and nothing else writes to it meanwhile.</summary>
    internal sealed class Volumes : IDisposable
    {
        private readonly List<SafeFileHandle> held = [];

        public Volumes(IEnumerable<string> paths)
        {
            try
            {
                foreach (var p in paths)
                {
                    var h = OpenPath(p);
                    if (!DeviceIoControl(h, LockVolume, null, 0, null, 0, out _, 0))
                    {
                        var why = LastError();
                        h.Dispose();
                        throw new IOException($"{p} could not be locked: {why}. Close every window and program that uses this drive.");
                    }
                    held.Add(h);
                    DeviceIoControl(h, DismountVolume, null, 0, null, 0, out _, 0);
                }
            }
            catch (IOException e)
            {
                Dispose();
                throw new LitmusRefusal(e.Message);
            }
        }

        public void Dispose()
        {
            foreach (var h in held)
            {
                DeviceIoControl(h, UnlockVolume, null, 0, null, 0, out _, 0);
                h.Dispose();
            }
            held.Clear();
        }
    }
}
