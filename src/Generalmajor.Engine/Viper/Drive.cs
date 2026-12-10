using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>What a SATA drive says about itself (IDENTIFY DEVICE, and its hidden areas).</summary>
public sealed record AtaInfo
{
    public bool SanitizeSupported { get; init; }
    public bool SanitizeCrypto { get; init; }
    public bool SanitizeBlock { get; init; }
    public bool SecuritySupported { get; init; }
    public bool SecurityEnabled { get; init; }
    public bool SecurityLocked { get; init; }
    public bool SecurityFrozen { get; init; }
    public bool SecurityCountExpired { get; init; }
    public bool EnhancedEraseSupported { get; init; }
    public int EraseMinutes { get; init; }
    public int EnhancedEraseMinutes { get; init; }
    public bool HpaSupported { get; init; }
    public bool DcoSupported { get; init; }
    public ulong UserSectors { get; init; }
    public ulong NativeSectors { get; init; }
    public ulong DcoSectors { get; init; }
}

/// <summary>What an NVMe drive says about itself. <paramref name="Flbas"/>: its present sector format, -1 when it was not read.</summary>
public sealed record NvmeInfo(bool SanitizeCrypto, bool SanitizeBlock, bool FormatSupported, bool FormatCrypto, int Flbas);

/// <summary>A drive that takes commands: a real one, or a test's.</summary>
internal interface IDrive
{
    /// <summary>One DeviceIoControl; <paramref name="buffer"/> goes in and comes back.</summary>
    (bool Ok, int Error) Io(uint code, byte[] buffer, int inLength, int outLength);
}

internal sealed partial class RawDrive(SafeFileHandle handle) : IDrive
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte* inBuffer, uint inSize, byte* outBuffer, uint outSize, out uint returned, nint overlapped);

    public unsafe (bool Ok, int Error) Io(uint code, byte[] buffer, int inLength, int outLength)
    {
        fixed (byte* b = buffer)
            return DeviceIoControl(handle, code, inLength == 0 ? null : b, (uint)inLength, b, (uint)outLength, out _, 0) ? (true, 0) : (false, Marshal.GetLastPInvokeError());
    }
}

internal static class DriveIo
{
    public const uint AtaPassThrough = 0x0004D02C, StorageQuery = 0x002D1400, ProtocolCommand = 0x002DD3C0, ReinitializeMedia = 0x002D9640, DiskLength = 0x0007405C, DiskUpdateProperties = 0x00070140;

    public static string ErrorText(int error) => new Win32Exception(error).Message;

    public static long Length(IDrive d)
    {
        var b = new byte[8];
        return d.Io(DiskLength, b, 0, 8).Ok ? BinaryPrimitives.ReadInt64LittleEndian(b) : 0;
    }

    /// <summary>The bus Windows names for the drive behind the handle itself (15: a VHD or VHDX file). Null: it does not say.</summary>
    public static int? Bus(IDrive d)
    {
        var b = new byte[1024];
        return d.Io(StorageQuery, b, 12, b.Length).Ok ? BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(28)) : null;
    }

    internal static void U16(byte[] b, int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), (ushort)v);
    internal static void U32(byte[] b, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
}

/// <summary>SATA commands through IOCTL_ATA_PASS_THROUGH (ATA_PASS_THROUGH_EX on x64: 48 bytes, the high task file at 32, the low one at 40, the data after it).</summary>
internal static class AtaDrive
{
    internal readonly record struct Answer(bool Ok, bool IoOk, int Err, byte Status, byte Error, ulong Lba, int Count, byte[] Data);

    internal static Answer Send(IDrive drive, byte command, int features = 0, int count = 0, ulong lba = 0, int dataIn = 0, byte[]? dataOut = null, bool ext = false, int timeoutSec = 10)
    {
        var length = dataOut?.Length ?? dataIn;
        var b = new byte[48 + length];
        var flags = 1;                          // DRDY_REQUIRED
        if (dataIn > 0) flags |= 2;             // DATA_IN
        if (dataOut is not null) { flags |= 4; dataOut.CopyTo(b, 48); }
        if (ext) flags |= 8;                    // 48-bit command
        DriveIo.U16(b, 0, 48);
        DriveIo.U16(b, 2, flags);
        DriveIo.U32(b, 8, (uint)length);
        DriveIo.U32(b, 12, (uint)timeoutSec);
        b[24] = 48;
        (b[40], b[41], b[42], b[43], b[44], b[46]) = ((byte)features, (byte)count, (byte)lba, (byte)(lba >> 8), (byte)(lba >> 16), command);
        if (ext)
        {
            b[45] = 0x40;                       // LBA mode
            (b[32], b[33], b[34], b[35], b[36]) = ((byte)(features >> 8), (byte)(count >> 8), (byte)(lba >> 24), (byte)(lba >> 32), (byte)(lba >> 40));
        }
        var (ok, err) = drive.Io(DriveIo.AtaPassThrough, b, dataOut is null ? 48 : b.Length, b.Length);
        var outLba = b[42] | (ulong)b[43] << 8 | (ulong)b[44] << 16;
        if (ext) outLba |= (ulong)b[34] << 24 | (ulong)b[35] << 32 | (ulong)b[36] << 40;
        return new(ok && (b[46] & 1) == 0, ok, err, b[46], b[40], outLba, b[41] | b[33] << 8, dataIn > 0 ? b[48..] : []);
    }

    /// <summary>Read only. Null: the drive did not answer.</summary>
    public static AtaInfo? Identify(IDrive drive)
    {
        var r = Send(drive, 0xEC, dataIn: 512);
        if (!r.Ok) return null;
        int W(int n) => BinaryPrimitives.ReadUInt16LittleEndian(r.Data.AsSpan(n * 2));
        var (w59, w82, w83, w128) = (W(59), W(82), W(83), W(128));
        ulong user = BinaryPrimitives.ReadUInt64LittleEndian(r.Data.AsSpan(200));
        if (user == 0) user = BinaryPrimitives.ReadUInt32LittleEndian(r.Data.AsSpan(120));
        var (hpa, dco, lba48) = ((w82 & 0x400) != 0, (w83 & 0x800) != 0, (w83 & 0x400) != 0);
        ulong native = 0, dcoMax = 0;
        if (hpa && lba48 && Send(drive, 0x27, ext: true) is { Ok: true } n) native = n.Lba + 1;                                                      // READ NATIVE MAX ADDRESS EXT
        if (dco && Send(drive, 0xB1, 0xC2, dataIn: 512) is { Ok: true } c) dcoMax = BinaryPrimitives.ReadUInt64LittleEndian(c.Data.AsSpan(6)) + 1;  // DEVICE CONFIGURATION IDENTIFY
        return new()
        {
            SanitizeSupported = (w59 & 0x1000) != 0, SanitizeCrypto = (w59 & 0x2000) != 0, SanitizeBlock = (w59 & 0x8000) != 0,
            SecuritySupported = (w82 & 0x2) != 0 && (w128 & 0x1) != 0, SecurityEnabled = (w128 & 0x2) != 0, SecurityLocked = (w128 & 0x4) != 0, SecurityFrozen = (w128 & 0x8) != 0, SecurityCountExpired = (w128 & 0x10) != 0,
            EnhancedEraseSupported = (w128 & 0x20) != 0, EraseMinutes = W(89) * 2, EnhancedEraseMinutes = W(90) * 2, HpaSupported = hpa, DcoSupported = dco, UserSectors = user, NativeSectors = native, DcoSectors = dcoMax,
        };
    }

    /// <summary>SANITIZE STATUS EXT: how far it is in LBA 15:0 (of 65536); count bit 14 in progress, bit 15 done.</summary>
    public static SanitizeState SanitizeStatus(IDrive drive)
    {
        var r = Send(drive, 0xB4, ext: true);
        return new(r.IoOk, (int)((r.Lba & 0xFFFF) * 100 / 65536), (r.Count & 0x4000) != 0, (r.Count & 0x8000) != 0, (r.Status & 1) != 0);
    }

    public static Answer StartSanitize(IDrive drive, bool crypto) => crypto ? Send(drive, 0xB4, 0x0011, lba: 0x43727970, ext: true, timeoutSec: 60) : Send(drive, 0xB4, 0x0012, lba: 0x426B4572, ext: true, timeoutSec: 60);

    /// <summary>The block of SECURITY SET PASSWORD, ERASE UNIT and DISABLE PASSWORD: word 0 the control, words 1-16 the password.</summary>
    private static byte[] PasswordBlock(string password, int control)
    {
        var b = new byte[512];
        DriveIo.U16(b, 0, control);
        var p = Encoding.ASCII.GetBytes(password);
        p.AsSpan(0, Math.Min(32, p.Length)).CopyTo(b.AsSpan(2));
        return b;
    }

    /// <summary>SET PASSWORD, ERASE PREPARE, ERASE UNIT. The password is temporary, and written in the certificate: a drive left locked by a failed erase can be unlocked with it.</summary>
    public static (bool Ok, string Step, byte Status, bool PasswordSet) SecureErase(IDrive drive, bool enhanced, string password, int timeoutSec)
    {
        if (Send(drive, 0xF1, dataOut: PasswordBlock(password, 0)) is { Ok: false } set) return (false, "set password", set.Status, false);
        if (Send(drive, 0xF3) is { Ok: false } prepare) return (false, "erase prepare", prepare.Status, true);
        if (Send(drive, 0xF4, dataOut: PasswordBlock(password, enhanced ? 2 : 0), timeoutSec: timeoutSec) is { Ok: false } erase) return (false, "erase unit", erase.Status, true);
        return (true, "", 0, true);
    }

    /// <summary>UNLOCK, then DISABLE PASSWORD.</summary>
    public static bool Unlock(IDrive drive, string password)
    {
        Send(drive, 0xF2, dataOut: PasswordBlock(password, 0));
        return Send(drive, 0xF6, dataOut: PasswordBlock(password, 0)).Ok;
    }

    /// <summary>SET MAX ADDRESS EXT to the drive's real end, until the power goes (count bit 0 is 0: nothing on the drive changes for good). Then Windows reads the size again.</summary>
    public static bool Unhide(IDrive drive, ulong nativeSectors)
    {
        if (!Send(drive, 0x37, lba: nativeSectors - 1, ext: true).Ok) return false;
        drive.Io(DriveIo.DiskUpdateProperties, new byte[4], 0, 0);
        return true;
    }
}

internal readonly record struct SanitizeState(bool Ok, int Pct = 0, bool InProgress = false, bool Done = false, bool Failed = false);

/// <summary>NVMe: questions through IOCTL_STORAGE_QUERY_PROPERTY, commands through IOCTL_STORAGE_PROTOCOL_COMMAND.</summary>
internal static class NvmeDrive
{
    private static (bool Ok, byte[] Data) Query(IDrive drive, uint property, uint dataType, uint value, uint sub = 0, int length = 4096)
    {
        var b = new byte[48 + length];
        DriveIo.U32(b, 0, property);
        DriveIo.U32(b, 8, 3);                   // ProtocolTypeNvme
        DriveIo.U32(b, 12, dataType);
        DriveIo.U32(b, 16, value);
        DriveIo.U32(b, 20, sub);
        DriveIo.U32(b, 24, 40);
        DriveIo.U32(b, 28, (uint)length);
        if (!drive.Io(DriveIo.StorageQuery, b, b.Length, b.Length).Ok) return (false, []);
        var (at, n) = (8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(24)), BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(28)));
        if (n <= 0 || n > length) n = length;
        return at + n > b.Length ? (false, []) : (true, b.AsSpan((int)at, n).ToArray());
    }

    /// <summary>Read only: Identify Controller and Identify Namespace 1. Null: the drive did not answer.</summary>
    public static NvmeInfo? Identify(IDrive drive)
    {
        var (ok, id) = Query(drive, 49, 1, 1);
        if (!ok || id.Length < 525) return null;
        var (sanicap, oacs, fna) = (BinaryPrimitives.ReadUInt32LittleEndian(id.AsSpan(328)), BinaryPrimitives.ReadUInt16LittleEndian(id.AsSpan(256)), id[524]);
        var (nsOk, ns) = Query(drive, 50, 1, 0, 1);
        return new((sanicap & 1) != 0, (sanicap & 2) != 0, (oacs & 2) != 0, (fna & 4) != 0, nsOk && ns.Length > 26 ? ns[26] & 0x0F : -1);
    }

    /// <summary>Log page 81h: how far it is (of 65536), and 1 done, 2 in progress, 3 failed, 4 done without deallocating.</summary>
    public static SanitizeState SanitizeStatus(IDrive drive)
    {
        var (ok, d) = Query(drive, 49, 2, 0x81, length: 512);
        if (!ok || d.Length < 4) return new(false);
        var state = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(2)) & 7;
        return new(true, BinaryPrimitives.ReadUInt16LittleEndian(d) * 100 / 65536, state == 2, state is 1 or 4, state == 3);
    }

    private static (bool Ok, int Err, uint ReturnStatus) Admin(IDrive drive, byte opcode, uint nsid, uint cdw10, int timeoutSec = 60)
    {
        var b = new byte[80 + 64 + 64];
        DriveIo.U32(b, 0, 1);
        DriveIo.U32(b, 4, 84);
        DriveIo.U32(b, 8, 3);                   // ProtocolTypeNvme
        DriveIo.U32(b, 12, 0x80000000);         // to the adapter
        DriveIo.U32(b, 24, 64);
        DriveIo.U32(b, 28, 64);
        DriveIo.U32(b, 40, (uint)timeoutSec);
        DriveIo.U32(b, 44, 144);
        DriveIo.U32(b, 56, 1);                  // an admin command
        b[80] = opcode;
        DriveIo.U32(b, 84, nsid);
        DriveIo.U32(b, 120, cdw10);
        var (ok, err) = drive.Io(DriveIo.ProtocolCommand, b, b.Length, b.Length);
        var status = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(16));
        return (ok && status == 1, err, status);
    }

    /// <summary>SANACT 4 crypto, 2 block erase; AUSE is set, so that a failed sanitize can be left again.</summary>
    public static (bool Ok, int Err, uint ReturnStatus) StartSanitize(IDrive drive, bool crypto) => Admin(drive, 0x84, 0, (crypto ? 4u : 2u) | 8);

    /// <summary>Format NVM on every namespace, keeping the present sector format; SES 2 crypto, 1 user data.</summary>
    public static (bool Ok, int Err, uint ReturnStatus) Format(IDrive drive, bool crypto, int flbas) => Admin(drive, 0x80, uint.MaxValue, (uint)(flbas & 0x0F) | (crypto ? 2u : 1u) << 9, 3600);

    /// <summary>Windows' own way to the drive's crypto erase; older Windows wants no input at all, so that is tried second.</summary>
    public static (bool Ok, int Error) Reinitialize(IDrive drive)
    {
        var b = new byte[16];
        DriveIo.U32(b, 0, 16);
        DriveIo.U32(b, 4, 16);
        DriveIo.U32(b, 8, 600);
        DriveIo.U32(b, 12, 2 | 0x10);
        var r = drive.Io(DriveIo.ReinitializeMedia, b, 16, 0);
        return r is { Ok: false, Error: 87 } ? drive.Io(DriveIo.ReinitializeMedia, b, 0, 0) : r;
    }
}
