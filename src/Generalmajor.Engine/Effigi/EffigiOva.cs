using System.Buffers.Binary;
using System.Formats.Tar;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Generalmajor.Engine;

/// <summary>OVA (Open Virtualization Archive): a TAR archive holding an OVF descriptor and a .vmdk disk image. Read-only.</summary>
internal static partial class EffigiOva
{
    internal sealed record Info(string VmdkName, long DiskSize, long VmdkBytes);

    [GeneratedRegex(@"^[ \t]*(?:RW|RDONLY)\s+(\d+)\s+\w+", RegexOptions.Multiline)]
    private static partial Regex ExtentSectors();

    /// <summary>Inspects the TAR headers of an .ova without extracting the disk, returning its embedded .vmdk and virtual disk size.</summary>
    internal static (Info? Info, string Why) Inspect(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var tar = new TarReader(s, leaveOpen: false);
            var vmdks = new List<(string Name, long Length, byte[] Head)>();
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                var name = Path.GetFileName(entry.Name);
                if (name.StartsWith("._", StringComparison.Ordinal) || !name.EndsWith(".vmdk", StringComparison.OrdinalIgnoreCase)) continue;
                var head = new byte[(int)Math.Min(65536, Math.Max(0, entry.Length))];
                if (entry.DataStream is { } ds && head.Length > 0)
                {
                    var got = 0;
                    while (got < head.Length && ds.Read(head, got, head.Length - got) is > 0 and var n) got += n;
                    if (got < head.Length) head = head[..got];
                }
                vmdks.Add((entry.Name, entry.Length, head));
            }
            if (vmdks.Count == 0) return (null, "This OVA archive holds no virtual disk (.vmdk).");
            if (vmdks.Count > 1) return (null, $"This OVA archive holds more than one disk ({string.Join(", ", vmdks.Select(v => Path.GetFileName(v.Name)))}). Extract the .vmdk you want and pick that.");
            var v = vmdks[0];
            var size = VirtualSize(v.Head, v.Length);
            if (size < 512 || size % 512 != 0) return (null, "The .vmdk inside this OVA archive could not be read or has an invalid disk size.");
            return (new Info(v.Name, size, v.Length), "");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return (null, $"This OVA archive cannot be read: {e.Message.TrimEnd('.')}.");
        }
    }

    private static long VirtualSize(byte[] head, long entryLength)
    {
        if (head.Length >= 20 && head.AsSpan(0, 4).SequenceEqual("KDMV"u8))
            return BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(12)) * 512L;
        if (head.AsSpan().StartsWith("# Disk DescriptorFile"u8))
        {
            long sectors = 0;
            foreach (Match m in ExtentSectors().Matches(Encoding.Latin1.GetString(head)))
                sectors += long.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
            if (sectors > 0) return sectors * 512L;
        }
        return entryLength >= 512 && entryLength % 512 == 0 ? entryLength : 0;
    }

    /// <summary>Extracts the named .vmdk member from an .ova archive to a temporary file.</summary>
    internal static void ExtractVmdk(string ovaPath, string vmdkName, string destPath, Action<long> progress, CancellationToken stop)
    {
        using var s = new FileStream(ovaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var tar = new TarReader(s, leaveOpen: false);
        while (tar.GetNextEntry() is { } entry)
        {
            stop.ThrowIfCancellationRequested();
            if (!entry.Name.Equals(vmdkName, StringComparison.Ordinal)) continue;
            if (entry.DataStream is null) throw new IOException("the .vmdk entry in the OVA archive is empty");
            using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            var buf = new byte[1 << 20];
            long total = 0;
            while (entry.DataStream.Read(buf, 0, buf.Length) is > 0 and var n)
            {
                stop.ThrowIfCancellationRequested();
                dst.Write(buf, 0, n);
                progress(total += n);
            }
            dst.Flush(true);
            return;
        }
        throw new IOException($"the .vmdk entry ({vmdkName}) was not found in the OVA archive");
    }
}
