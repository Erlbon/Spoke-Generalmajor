using System.Buffers.Binary;

namespace Generalmajor.Engine;

/// <summary>Android sparse image (.simg, magic 0xED26FF3A). Read-only.</summary>
internal static class EffigiSimg
{
    internal const uint Magic = 0xED26FF3A;
    private const ushort ChunkRaw = 0xCAC1, ChunkFill = 0xCAC2, ChunkDontCare = 0xCAC3, ChunkCrc32 = 0xCAC4;

    internal sealed record Info(long DiskSize, int BlockSize, uint TotalBlocks, uint TotalChunks, int FileHeaderSize, int ChunkHeaderSize);

    internal static (Info? Info, string Why) Inspect(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (s.Length < 28) return (null, "This Android sparse image is too short.");
            var h = new byte[28];
            s.ReadExactly(h);
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != Magic) return (null, "This file does not start as an Android sparse image.");
            var major = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(4));
            var fileHdr = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(8));
            var chunkHdr = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(10));
            var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
            var totalBlocks = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(16));
            var totalChunks = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(20));
            if (major != 1) return (null, $"Unsupported Android sparse image version ({major}).");
            if (fileHdr < 28 || chunkHdr < 12 || blockSize < 512 || blockSize % 512 != 0 || blockSize > 64 << 20 || totalBlocks == 0)
                return (null, "This Android sparse image header holds values Effigi cannot use.");
            var size = (long)totalBlocks * blockSize;
            return (new Info(size, (int)blockSize, totalBlocks, totalChunks, fileHdr, chunkHdr), "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"This Android sparse image cannot be read: {e.Message.TrimEnd('.')}.");
        }
    }

    internal static byte[] Start(string path, int count)
    {
        var (info, why) = Inspect(path);
        if (info is null) throw new IOException(why);
        var outBuf = new byte[(int)Math.Min(count, info.DiskSize)];
        Decode(path, info, (pos, data) =>
        {
            if (pos >= outBuf.Length) return false;
            var take = (int)Math.Min(data.Length, outBuf.Length - pos);
            data[..take].CopyTo(outBuf.AsSpan((int)pos));
            return pos + take < outBuf.Length;
        }, _ => { }, default);
        return outBuf;
    }

    internal static void Unpack(string path, FileStream raw, Action<long> progress, CancellationToken stop)
    {
        var (info, why) = Inspect(path);
        if (info is null) throw new IOException(why);
        raw.SetLength(info.DiskSize);
        Decode(path, info, (pos, data) =>
        {
            if (data.IndexOfAnyExcept((byte)0) >= 0)
            {
                raw.Position = pos;
                raw.Write(data);
            }
            return true;
        }, progress, stop);
        raw.Flush(true);
    }

    private static void Decode(string path, Info info, Func<long, ReadOnlySpan<byte>, bool> emit, Action<long> progress, CancellationToken stop)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        s.Position = info.FileHeaderSize;
        var hdr = new byte[info.ChunkHeaderSize];
        var buf = new byte[1 << 20];
        long outPos = 0, doneBlocks = 0;

        for (uint c = 0; c < info.TotalChunks; c++)
        {
            stop.ThrowIfCancellationRequested();
            s.ReadExactly(hdr);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(hdr);
            var blocks = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4));
            var totalSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8));
            if (totalSize < info.ChunkHeaderSize) throw new IOException($"chunk {c} has an invalid size");
            var payload = (long)totalSize - info.ChunkHeaderSize;
            var byteLen = (long)blocks * info.BlockSize;

            switch (type)
            {
                case ChunkRaw:
                    if (payload != byteLen) throw new IOException($"RAW chunk {c} size does not match its block count");
                    for (long rem = payload; rem > 0;)
                    {
                        stop.ThrowIfCancellationRequested();
                        var n = (int)Math.Min(buf.Length, rem);
                        s.ReadExactly(buf, 0, n);
                        if (!emit(outPos, buf.AsSpan(0, n))) return;
                        outPos += n;
                        rem -= n;
                        progress(outPos);
                    }
                    break;

                case ChunkFill:
                    if (payload != 4) throw new IOException($"FILL chunk {c} must have a 4-byte pattern");
                    var pat = new byte[4];
                    s.ReadExactly(pat);
                    if (pat.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                    {
                        for (var i = 0; i < buf.Length; i += 4) pat.CopyTo(buf, i);
                        for (long rem = byteLen; rem > 0;)
                        {
                            stop.ThrowIfCancellationRequested();
                            var n = (int)Math.Min(buf.Length, rem);
                            if (!emit(outPos, buf.AsSpan(0, n))) return;
                            outPos += n;
                            rem -= n;
                            progress(outPos);
                        }
                    }
                    else
                    {
                        outPos += byteLen;
                        progress(outPos);
                    }
                    break;

                case ChunkDontCare:
                    if (payload != 0) s.Position += payload;
                    outPos += byteLen;
                    progress(outPos);
                    break;

                case ChunkCrc32:
                    if (payload != 4) throw new IOException($"CRC32 chunk {c} must be 4 bytes");
                    s.Position += 4;
                    break;

                default:
                    throw new IOException($"unknown Android sparse chunk type 0x{type:X4}");
            }
            doneBlocks += blocks;
        }
        if (doneBlocks != info.TotalBlocks) throw new IOException($"Android sparse image ended at {doneBlocks} blocks, expected {info.TotalBlocks}");
    }
}
