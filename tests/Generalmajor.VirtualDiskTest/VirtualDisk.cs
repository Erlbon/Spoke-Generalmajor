using System.Runtime.InteropServices;
using Generalmajor.Engine;
using Microsoft.Win32.SafeHandles;

/// <summary>A virtual disk in a file of this test's own. Windows lets go of it when it is disposed, or when this program ends in any way.</summary>
internal sealed unsafe partial class VirtualDisk : IDisposable
{
    private const string Dll = "virtdisk.dll";

    [LibraryImport(Dll, EntryPoint = "CreateVirtualDisk", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Create(byte* type, string path, uint access, nint security, uint flags, uint providerFlags, byte* parameters, nint overlapped, out SafeFileHandle handle);

    [LibraryImport(Dll, EntryPoint = "OpenVirtualDisk", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Open(byte* type, string path, uint access, uint flags, nint parameters, out SafeFileHandle handle);

    [LibraryImport(Dll, EntryPoint = "AttachVirtualDisk")]
    private static partial int Attach(SafeFileHandle handle, nint security, uint flags, uint providerFlags, uint* parameters, nint overlapped);

    [LibraryImport(Dll, EntryPoint = "DetachVirtualDisk")]
    private static partial int Detach(SafeFileHandle handle, uint flags, uint providerFlags);

    [LibraryImport(Dll, EntryPoint = "GetVirtualDiskPhysicalPath")]
    private static partial int PhysicalPath(SafeFileHandle handle, uint* bytes, char* path);

    private readonly SafeFileHandle handle;

    public long Size { get; }

    /// <summary>A new, empty one (.vhdx), or, without a size, a .vhd file that is there, to look at only.</summary>
    public VirtualDisk(string file, long size = 0)
    {
        var type = stackalloc byte[20];
        *(uint*)type = file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase) ? 3u : 2u;
        *(Guid*)(type + 4) = new("EC984AEC-A0F9-47e9-901F-71415A66345B");
        if (size > 0)
        {
            var p = stackalloc byte[256];
            new Span<byte>(p, 256).Clear();
            *(uint*)p = 1;
            *(long*)(p + 24) = size;
            *(uint*)(p + 36) = 512;
            Check(Create(type, file, 0x003F0000, 0, 0, 0, p, 0, out handle), "made");
        }
        else Check(Open(type, file, 0x000D0000, 0, 0, out handle), "opened");
        Size = size > 0 ? size : new FileInfo(file).Length - 512;
        // 1: read-only; 2: no drive letter by itself. Never the flag that makes it stay.
        var a = stackalloc uint[2] { 1, 0 };
        Check(Attach(handle, 0, size > 0 ? 2u : 3u, 0, a, 0), "attached");
    }

    /// <summary>Its disk number as Windows gives it for this very handle; -1 when it has none (any more).</summary>
    public int Number
    {
        get
        {
            var path = stackalloc char[260];
            var bytes = 520u;
            if (handle.IsClosed || PhysicalPath(handle, &bytes, path) != 0) return -1;
            var s = new string(path);
            return s.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase) && int.TryParse(s[17..], out var n) ? n : -1;
        }
    }

    private static void Check(int code, string what)
    {
        if (code != 0) throw new InvalidOperationException($"The virtual disk could not be {what}: {Marshal.GetPInvokeErrorMessage(code)} ({code})");
    }

    public void Dispose()
    {
        if (handle.IsClosed) return;
        _ = Detach(handle, 0, 0);
        handle.Dispose();
    }
}

/// <summary>Windows' disks, where every change is refused on any disk but this test's own virtual ones.</summary>
internal sealed class Guarded : IStorage
{
    private readonly WindowsStorage real = new();
    private readonly HashSet<int> before;

    public Guarded() => before = real.Read().Select(d => d.Number).ToHashSet();

    public List<VirtualDisk> Own { get; } = [];

    /// <summary>Throws unless Windows itself says, this moment, that this number is one of the test's own files.</summary>
    public void Mine(int disk)
    {
        static InvalidOperationException No(int disk, string why) => new($"GUARD: disk {disk} is not this test's: {why}. Nothing was done.");
        if (disk < 0 || before.Contains(disk)) throw No(disk, "it was there before the test began");
        if (Own.Where(v => v.Number == disk).ToList() is not [var mine]) throw No(disk, "no virtual disk of the test has that number");
        if (real.Again(disk) is not { } d) throw No(disk, "Windows does not list it");
        if (d.BusType != "File Backed Virtual") throw No(disk, "it is on " + d.BusType);
        if (d.IsBoot || d.IsSystem) throw No(disk, "Windows runs from it");
        if (d.Size != mine.Size) throw No(disk, $"its size is {d.Size}");
    }

    public bool IsTest => false;
    public IReadOnlyList<Disk> Read() => real.Read();
    public string Signature() => real.Signature();
    public Disk? Again(int number) => real.Again(number);
    public IReadOnlyList<DiskHealth> Health() => real.Health();
    public (long Min, long Max)? SupportedSize(int disk, int partition) => real.SupportedSize(disk, partition);
    public void Rescan() => real.Rescan();
    public void SetOffline(int disk, bool offline) { Mine(disk); real.SetOffline(disk, offline); }
    public void SetReadOnly(int disk, bool readOnly) { Mine(disk); real.SetReadOnly(disk, readOnly); }
    public void Initialise(int disk, bool gpt) { Mine(disk); real.Initialise(disk, gpt); }
    public void NewPartition(int disk, string label = "") { Mine(disk); real.NewPartition(disk, label); }
    public void SetLetter(int disk, int partition, string oldLetter, string? letter) { Mine(disk); real.SetLetter(disk, partition, oldLetter, letter); }
    public void Format(int disk, int partition, string fileSystem, string label) { Mine(disk); real.Format(disk, partition, fileSystem, label); }
    public void Resize(int disk, int partition, long size) { Mine(disk); real.Resize(disk, partition, size); }
    public void SetActive(int disk, int partition) { Mine(disk); real.SetActive(disk, partition); }
    public void Delete(int disk, int partition) { Mine(disk); real.Delete(disk, partition); }
}
