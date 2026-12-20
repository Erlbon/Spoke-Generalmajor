using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>Opens disks by their device name. The reading handle cannot write.</summary>
public static partial class RawDisk
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareReadWrite = 3, OpenExisting = 3, WriteThrough = 0x80000000, NoBuffering = 0x20000000;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle handle, uint code, void* inBuffer, uint inSize, void* outBuffer, uint outSize, out uint returned, nint overlapped);

    public static string Name(int number) => @"\\.\PhysicalDrive" + number;

    private static SafeFileHandle Open(string path, uint access, uint flags)
    {
        var h = CreateFile(path, access, ShareReadWrite, 0, OpenExisting, flags, 0);
        if (!h.IsInvalid) return h;
        var error = Marshal.GetLastPInvokeError();
        h.Dispose();
        throw new Win32Exception(error, $"Could not open {path}: {new Win32Exception(error).Message} ({error})");
    }

    public static SafeFileHandle OpenRead(string path) => Open(path, GenericRead, 0);

    /// <summary>Opens a physical disk for direct unbuffered reads (like ddrescue -d); falls back to buffered if the driver refuses.</summary>
    internal static (SafeFileHandle Handle, bool Unbuffered) OpenReadDirect(string path)
    {
        var h = CreateFile(path, GenericRead, ShareReadWrite, 0, OpenExisting, NoBuffering, 0);
        if (!h.IsInvalid) return (h, true);
        h.Dispose();
        return (OpenRead(path), false);
    }

    internal static SafeFileHandle OpenWrite(string path) => Open(path, GenericRead | GenericWrite, WriteThrough);

    /// <summary>Asks Windows to read the disk's table again.</summary>
    internal static unsafe bool Refresh(int number)
    {
        using var h = OpenRead(Name(number));
        return DeviceIoControl(h, 0x00070140, null, 0, null, 0, out _, 0);
    }
}
