using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>
/// Direct dynamic VHDX via Windows VirtDisk.dll: writes sectors straight into a native dynamic .vhdx
/// without a raw working copy, and supports both 512-byte and 4096-byte (4Kn) logical sectors.
/// Requires administrator rights to attach; callers fall back to qemu-img when not elevated.
/// </summary>
internal static unsafe partial class EffigiVhdx
{
    private const string Dll = "virtdisk.dll";
    private static readonly Guid MicrosoftVendor = new("EC984AEC-A0F9-47e9-901F-71415A66345B");

    [LibraryImport(Dll, EntryPoint = "CreateVirtualDisk", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateVirtualDisk(byte* type, string path, uint access, nint security, uint flags, uint providerFlags, byte* parameters, nint overlapped, out SafeFileHandle handle);

    [LibraryImport(Dll, EntryPoint = "OpenVirtualDisk", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int OpenVirtualDisk(byte* type, string path, uint access, uint flags, nint parameters, out SafeFileHandle handle);

    [LibraryImport(Dll, EntryPoint = "AttachVirtualDisk")]
    private static partial int AttachVirtualDisk(SafeFileHandle handle, nint security, uint flags, uint providerFlags, uint* parameters, nint overlapped);

    [LibraryImport(Dll, EntryPoint = "DetachVirtualDisk")]
    private static partial int DetachVirtualDisk(SafeFileHandle handle, uint flags, uint providerFlags);

    [LibraryImport(Dll, EntryPoint = "GetVirtualDiskPhysicalPath")]
    private static partial int GetVirtualDiskPhysicalPath(SafeFileHandle handle, uint* bytes, char* path);

    [LibraryImport(Dll, EntryPoint = "GetVirtualDiskInformation")]
    private static partial int GetVirtualDiskInformation(SafeFileHandle handle, uint* bytes, byte* info, uint* used);

    /// <summary>True when running elevated on Windows so VirtDisk.dll can attach a VHDX directly.</summary>
    internal static bool CanUseDirect => OperatingSystem.IsWindows() && IsElevated();

    private static bool IsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>Builds a CREATE_VIRTUAL_DISK_PARAMETERS (Version 2) struct for a dynamic VHDX with the requested sector size.</summary>
    internal static byte[] BuildCreateParamsV2(long size, int sector)
    {
        var p = new byte[256];
        var ss = sector is 512 or 4096 ? (uint)sector : 512u;
        BitConverter.GetBytes(2u).CopyTo(p, 0);        // Version = 2
        BitConverter.GetBytes((ulong)size).CopyTo(p, 24); // MaximumSize
        BitConverter.GetBytes(0u).CopyTo(p, 32);       // BlockSizeInBytes = default (32 MiB)
        BitConverter.GetBytes(ss).CopyTo(p, 36);       // SectorSizeInBytes
        BitConverter.GetBytes(ss).CopyTo(p, 40);       // PhysicalSectorSizeInBytes
        return p;
    }

    /// <summary>Creates a new dynamic .vhdx (or validates an existing one when resuming) without attaching it yet.</summary>
    internal static string Create(string path, long size, int sector)
    {
        if (File.Exists(path)) return DiskSize(path) == size ? "" : $"A different file is already there: {path}. Nothing was written.";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var type = stackalloc byte[20];
        *(uint*)type = 3u; // VIRTUAL_STORAGE_TYPE_DEVICE_VHDX
        *(Guid*)(type + 4) = MicrosoftVendor;
        var paramBytes = BuildCreateParamsV2(size, sector);
        fixed (byte* p = paramBytes)
        {
            // VIRTUAL_DISK_ACCESS_NONE (0) is required with Version 2 parameters; flags 0 = dynamic VHDX.
            var code = CreateVirtualDisk(type, path, 0, 0, 0, 0, p, 0, out var handle);
            if (code != 0) return $"The .vhdx file could not be created: {Marshal.GetPInvokeErrorMessage(code)} ({code}).";
            handle.Dispose();
        }
        return "";
    }

    /// <summary>The size of the disk inside; 0 when Windows cannot open the file. qemu-img reads no .vhdx with 4096-byte sectors.</summary>
    internal static long DiskSize(string path)
    {
        var type = stackalloc byte[20];
        *(uint*)type = 3u; // VIRTUAL_STORAGE_TYPE_DEVICE_VHDX
        *(Guid*)(type + 4) = MicrosoftVendor;
        if (OpenVirtualDisk(type, path, 0x003F0000u, 0, 0, out var vhd) != 0) return 0;
        using (vhd)
        {
            var info = stackalloc byte[32];
            *(uint*)info = 1; // GET_VIRTUAL_DISK_INFO_SIZE: the size inside stands at byte 8
            var bytes = 32u;
            return GetVirtualDiskInformation(vhd, &bytes, info, null) == 0 ? *(long*)(info + 8) : 0;
        }
    }

    /// <summary>Attaches an existing .vhdx and opens its physical device handle for direct sector I/O.</summary>
    internal static IEffigiMedium Open(string path, long size, bool write)
    {
        var type = stackalloc byte[20];
        *(uint*)type = 3u; // VIRTUAL_STORAGE_TYPE_DEVICE_VHDX
        *(Guid*)(type + 4) = MicrosoftVendor;
        // 0x003F0000 = VIRTUAL_DISK_ACCESS_ALL, 0x000D0000 = ATTACH_RO | GET_INFO | DETACH
        var code = OpenVirtualDisk(type, path, write ? 0x003F0000u : 0x000D0000u, 0, 0, out var vhd);
        if (code != 0) throw new IOException($"The .vhdx file could not be opened: {Marshal.GetPInvokeErrorMessage(code)} ({code})");
        try
        {
            var attach = stackalloc uint[2] { 1, 0 }; // ATTACH_VIRTUAL_DISK_VERSION_1
            // 0x40 = NON_PNP: Windows would mount the volumes of a half-done copy, and change them. 2 = NO_DRIVE_LETTER, 1 = READ_ONLY
            code = AttachVirtualDisk(vhd, 0, write ? 0x40u : 3u, 0, attach, 0);
            if (code != 0) throw new IOException($"The .vhdx file could not be attached: {Marshal.GetPInvokeErrorMessage(code)} ({code})");
            var buf = stackalloc char[260];
            var bytes = 520u;
            code = GetVirtualDiskPhysicalPath(vhd, &bytes, buf);
            if (code != 0) throw new IOException($"The attached .vhdx path could not be read: {Marshal.GetPInvokeErrorMessage(code)} ({code})");
            var dev = new string(buf);
            var io = write ? RawDisk.OpenWrite(dev) : RawDisk.OpenRead(dev);
            return new VhdxMedium(vhd, io, size, write);
        }
        catch
        {
            _ = DetachVirtualDisk(vhd, 0, 0);
            vhd.Dispose();
            throw;
        }
    }

    private sealed class VhdxMedium(SafeFileHandle vhd, SafeFileHandle io, long size, bool writes) : IEffigiMedium
    {
        public long Size => size;

        public void Read(long at, byte[] into, int count)
        {
            if (at < 0 || count < 0 || at > size - count) throw new EffigiException($"Outside the disk: {at}+{count} of {size}.");
            for (var got = 0; got < count;)
            {
                var n = RandomAccess.Read(io, into.AsSpan(got, count - got), at + got);
                if (n <= 0) throw new IOException($"short read at {at}: {got} of {count} bytes");
                got += n;
            }
        }

        public void Write(long at, byte[] from, int count)
        {
            if (!writes) throw new EffigiException("This .vhdx was opened for reading only.");
            if (at < 0 || count < 0 || at > size - count) throw new EffigiException($"Outside the disk: {at}+{count} of {size}.");
            RandomAccess.Write(io, from.AsSpan(0, count), at);
        }

        public void Flush()
        {
            if (writes) RandomAccess.FlushToDisk(io);
        }

        public void Dispose()
        {
            try { Flush(); } catch (IOException) { }
            io.Dispose();
            if (!vhd.IsClosed) _ = DetachVirtualDisk(vhd, 0, 0);
            vhd.Dispose();
        }
    }
}
