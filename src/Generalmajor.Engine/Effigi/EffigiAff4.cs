using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using K4os.Compression.LZ4;

namespace Generalmajor.Engine;

/// <summary>
/// AFF4 Standard v1.0 (.aff4) forensic disk image container (ZIP64 + Turtle RDF metadata + bevy chunk streams).
/// Stores native SHA-256 and SHA-512 hashes, omits zero chunks (sparse), and supports 512-byte and 4Kn sectors.
/// </summary>
internal static partial class EffigiAff4
{
    private const int DefaultChunkSize = 32768, DefaultChunksPerSegment = 1024;
    private const string MethodDeflate = "http://www.ietf.org/rfc/rfc1951.txt";
    private const string MethodStored = "http://aff4.org/Schema#Stored";
    private const string MethodLz4 = "https://code.google.com/p/lz4/";

    internal sealed record Info(string StreamPrefix, long Size, int Sector, int ChunkSize, int ChunksPerSegment, string Compression, string Sha256, string Sha512);

    internal static bool LooksLike(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false);
            return zip.GetEntry("container.description") is not null && zip.GetEntry("information.turtle") is not null;
        }
        catch { return false; }
    }

    [GeneratedRegex(@"<(?<urn>aff4://[^>]+)>")]
    private static partial Regex UrnPattern();

    [GeneratedRegex(@"aff4:size\s+""?(?<v>\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"aff4:sectorSize\s+""?(?<v>\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex SectorPattern();

    [GeneratedRegex(@"aff4:chunkSize\s+""?(?<v>\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkSizePattern();

    [GeneratedRegex(@"aff4:chunksPerSegment\s+""?(?<v>\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex PerSegmentPattern();

    [GeneratedRegex(@"aff4:compressionMethod\s+<(?<v>[^>]+)>", RegexOptions.IgnoreCase)]
    private static partial Regex CompressionPattern();

    [GeneratedRegex(@"""(?<h>[0-9a-fA-F]{64})""\^\^aff4:SHA256")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex(@"""(?<h>[0-9a-fA-F]{128})""\^\^aff4:SHA512")]
    private static partial Regex Sha512Pattern();

    internal static (Info? Info, string Why) Inspect(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false);
            var turtleEntry = zip.GetEntry("information.turtle");
            if (turtleEntry is null) return (null, "This AFF4 file has no information.turtle metadata.");
            string turtle;
            using (var r = new StreamReader(turtleEntry.Open(), Encoding.UTF8)) turtle = r.ReadToEnd();

            var sizeM = SizePattern().Match(turtle);
            if (!sizeM.Success || !long.TryParse(sizeM.Groups["v"].ValueSpan, CultureInfo.InvariantCulture, out var size) || size < 512)
                return (null, "This AFF4 file does not state a valid disk size.");
            var sector = SectorPattern().Match(turtle) is { Success: true } sm && int.TryParse(sm.Groups["v"].ValueSpan, out var sec) && sec is 512 or 4096 ? sec : 512;
            var chunkSize = ChunkSizePattern().Match(turtle) is { Success: true } cm && int.TryParse(cm.Groups["v"].ValueSpan, out var cs) && cs >= 512 ? cs : DefaultChunkSize;
            var perSeg = PerSegmentPattern().Match(turtle) is { Success: true } pm && int.TryParse(pm.Groups["v"].ValueSpan, out var ps) && ps >= 1 ? ps : DefaultChunksPerSegment;
            var method = CompressionPattern().Match(turtle) is { Success: true } mm ? mm.Groups["v"].Value : MethodDeflate;
            var sha256 = Sha256Pattern().Match(turtle) is { Success: true } s2 ? s2.Groups["h"].Value.ToUpperInvariant() : "";
            var sha512 = Sha512Pattern().Match(turtle) is { Success: true } s5 ? s5.Groups["h"].Value.ToUpperInvariant() : "";

            // Locate the bevy stream prefix from the .index entry in the archive.
            var firstIndex = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/00000000.index", StringComparison.Ordinal));
            if (firstIndex is null) return (null, "This AFF4 file has no readable bevy stream (00000000.index).");
            var prefix = firstIndex.FullName[..^"/00000000.index".Length];
            return (new Info(prefix, size, sector, chunkSize, perSeg, method, sha256, sha512), "");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return (null, $"This AFF4 file cannot be read: {e.Message.TrimEnd('.')}.");
        }
    }

    internal static (string Sha256, string Sha512) Write(IEffigiMedium from, long size, int sector, string destPath, string level, EffigiEvidence meta, string notes, Action<long> progress, CancellationToken stop)
    {
        var volUrn = $"aff4://{Guid.NewGuid()}";
        var imgUrn = $"aff4://{Guid.NewGuid()}";
        var prefix = EscapeUrn(imgUrn);
        var compress = level != "none";
        var method = compress ? MethodDeflate : MethodStored;
        var deflateLevel = level == "best" ? CompressionLevel.SmallestSize : CompressionLevel.Fastest;

        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        using var fs = new FileStream(destPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        var chunkBuf = new byte[DefaultChunkSize];
        var bevyData = new MemoryStream();
        var bevyIndex = new MemoryStream();
        var indexRec = new byte[12];
        var totalChunks = (size + DefaultChunkSize - 1) / DefaultChunkSize;
        var totalBevies = (totalChunks + DefaultChunksPerSegment - 1) / DefaultChunksPerSegment;

        long pos = 0;
        for (long b = 0; b < totalBevies; b++)
        {
            bevyData.SetLength(0);
            bevyIndex.SetLength(0);
            var chunksInBevy = (int)Math.Min(DefaultChunksPerSegment, totalChunks - b * DefaultChunksPerSegment);
            for (var c = 0; c < chunksInBevy; c++)
            {
                stop.ThrowIfCancellationRequested();
                var n = (int)Math.Min(DefaultChunkSize, size - pos);
                from.Read(pos, chunkBuf, n);
                sha256.AppendData(chunkBuf, 0, n);
                sha512.AppendData(chunkBuf, 0, n);

                var offset = (ulong)bevyData.Length;
                uint storedLen = 0;
                if (chunkBuf.AsSpan(0, n).IndexOfAnyExcept((byte)0) >= 0)
                {
                    if (compress)
                    {
                        using var comp = new MemoryStream();
                        using (var ds = new DeflateStream(comp, deflateLevel, leaveOpen: true)) ds.Write(chunkBuf, 0, n);
                        if (comp.Length < n)
                        {
                            comp.Position = 0;
                            comp.CopyTo(bevyData);
                            storedLen = (uint)comp.Length;
                        }
                        else
                        {
                            // AFF4 1.0: uncompressed fallback when compressed >= raw.
                            bevyData.Write(chunkBuf, 0, n);
                            storedLen = (uint)n;
                        }
                    }
                    else
                    {
                        bevyData.Write(chunkBuf, 0, n);
                        storedLen = (uint)n;
                    }
                }
                BinaryPrimitives.WriteUInt64LittleEndian(indexRec.AsSpan(0, 8), storedLen == 0 ? 0UL : offset);
                BinaryPrimitives.WriteUInt32LittleEndian(indexRec.AsSpan(8, 4), storedLen);
                bevyIndex.Write(indexRec);
                pos += n;
                progress(pos);
            }
            var segName = $"{prefix}/{b:D8}";
            WriteEntry(zip, segName, bevyData.ToArray());
            WriteEntry(zip, segName + ".index", bevyIndex.ToArray());
        }

        var sha256Hex = Convert.ToHexString(sha256.GetHashAndReset());
        var sha512Hex = Convert.ToHexString(sha512.GetHashAndReset());

        WriteText(zip, "container.description", volUrn + "\n");
        WriteText(zip, "version.txt", "major=1\nminor=0\ntool=Effigi (Spoke-Generalmajor)\n");
        WriteText(zip, "information.turtle", BuildTurtle(volUrn, imgUrn, size, sector, method, sha256Hex, sha512Hex, meta, notes));
        return (sha256Hex, sha512Hex);
    }

    internal static byte[] Start(string path, int count)
    {
        var (info, why) = Inspect(path);
        if (info is null) throw new IOException(why);
        var outBuf = new byte[(int)Math.Min(count, info.Size)];
        ReadStream(path, info, (pos, data) =>
        {
            if (pos >= outBuf.Length) return false;
            var take = (int)Math.Min(data.Length, outBuf.Length - pos);
            data[..take].CopyTo(outBuf.AsSpan((int)pos));
            return pos + take < outBuf.Length;
        }, _ => { }, default);
        return outBuf;
    }

    internal static (string Sha256, string Sha512) Unpack(string path, FileStream raw, Action<long> progress, CancellationToken stop)
    {
        var (info, why) = Inspect(path);
        if (info is null) throw new IOException(why);
        raw.SetLength(info.Size);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        ReadStream(path, info, (pos, data) =>
        {
            sha256.AppendData(data);
            sha512.AppendData(data);
            if (data.IndexOfAnyExcept((byte)0) >= 0)
            {
                raw.Position = pos;
                raw.Write(data);
            }
            return true;
        }, progress, stop);
        raw.Flush(true);
        var got256 = Convert.ToHexString(sha256.GetHashAndReset());
        var got512 = Convert.ToHexString(sha512.GetHashAndReset());
        CheckHashes(info, got256, got512);
        return (got256, got512);
    }

    internal static (string Sha256, string Sha512) Verify(string path, Action<long> progress, CancellationToken stop)
    {
        var (info, why) = Inspect(path);
        if (info is null) throw new IOException(why);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        ReadStream(path, info, (_, data) =>
        {
            sha256.AppendData(data);
            sha512.AppendData(data);
            return true;
        }, progress, stop);
        var got256 = Convert.ToHexString(sha256.GetHashAndReset());
        var got512 = Convert.ToHexString(sha512.GetHashAndReset());
        CheckHashes(info, got256, got512);
        return (got256, got512);
    }

    private static void CheckHashes(Info info, string got256, string got512)
    {
        if (info.Sha256.Length > 0 && !info.Sha256.Equals(got256, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"the AFF4 file is damaged: SHA-256 is {got256}, stored {info.Sha256}");
        if (info.Sha512.Length > 0 && !info.Sha512.Equals(got512, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"the AFF4 file is damaged: SHA-512 is {got512}, stored {info.Sha512}");
    }

    private static void ReadStream(string path, Info info, Func<long, ReadOnlySpan<byte>, bool> emit, Action<long> progress, CancellationToken stop)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false);
        var totalChunks = (info.Size + info.ChunkSize - 1) / info.ChunkSize;
        var totalBevies = (totalChunks + info.ChunksPerSegment - 1) / info.ChunksPerSegment;
        var chunkBuf = new byte[info.ChunkSize];
        var zeroBuf = new byte[info.ChunkSize];
        long pos = 0;

        for (long b = 0; b < totalBevies; b++)
        {
            var segName = $"{info.StreamPrefix}/{b:D8}";
            var idxEntry = zip.GetEntry(segName + ".index") ?? throw new IOException($"missing AFF4 bevy index {segName}.index");
            var datEntry = zip.GetEntry(segName) ?? throw new IOException($"missing AFF4 bevy data {segName}");
            byte[] idxBytes, datBytes;
            using (var ms = new MemoryStream()) { using var es = idxEntry.Open(); es.CopyTo(ms); idxBytes = ms.ToArray(); }
            using (var ms = new MemoryStream()) { using var es = datEntry.Open(); es.CopyTo(ms); datBytes = ms.ToArray(); }

            var chunksInBevy = (int)Math.Min(info.ChunksPerSegment, totalChunks - b * info.ChunksPerSegment);
            if (idxBytes.Length < chunksInBevy * 12) throw new IOException($"AFF4 bevy index {segName}.index is truncated");

            for (var c = 0; c < chunksInBevy; c++)
            {
                stop.ThrowIfCancellationRequested();
                var expected = (int)Math.Min(info.ChunkSize, info.Size - pos);
                var offset = BinaryPrimitives.ReadUInt64LittleEndian(idxBytes.AsSpan(c * 12, 8));
                var len = BinaryPrimitives.ReadUInt32LittleEndian(idxBytes.AsSpan(c * 12 + 8, 4));

                ReadOnlySpan<byte> outSpan;
                if (len == 0) outSpan = zeroBuf.AsSpan(0, expected);
                else
                {
                    if ((long)offset + len > datBytes.Length) throw new IOException($"AFF4 chunk {b}:{c} points outside bevy data");
                    if (len == expected || info.Compression == MethodStored)
                        outSpan = datBytes.AsSpan((int)offset, expected);
                    else if (info.Compression == MethodDeflate)
                    {
                        using var comp = new MemoryStream(datBytes, (int)offset, (int)len, false);
                        using var ds = new DeflateStream(comp, CompressionMode.Decompress);
                        ds.ReadExactly(chunkBuf, 0, expected);
                        outSpan = chunkBuf.AsSpan(0, expected);
                    }
                    else if (info.Compression.Contains("lz4", StringComparison.OrdinalIgnoreCase))
                    {
                        var decoded = LZ4Codec.Decode(datBytes, (int)offset, (int)len, chunkBuf, 0, expected);
                        if (decoded != expected) throw new IOException($"AFF4 LZ4 chunk {b}:{c} decoded to {decoded} bytes, expected {expected}");
                        outSpan = chunkBuf.AsSpan(0, expected);
                    }
                    else throw new IOException($"unsupported AFF4 compression method: {info.Compression}");
                }

                if (!emit(pos, outSpan)) return;
                pos += expected;
                progress(pos);
            }
        }
    }

    private static string EscapeUrn(string urn) => urn.Replace("://", "%3A%2F%2F");

    private static void WriteEntry(ZipArchive zip, string name, byte[] data)
    {
        var e = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var s = e.Open();
        s.Write(data);
    }

    private static void WriteText(ZipArchive zip, string name, string text) => WriteEntry(zip, name, Encoding.UTF8.GetBytes(text));

    private static string TurtleLiteral(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");

    private static string BuildTurtle(string volUrn, string imgUrn, long size, int sector, string method, string sha256, string sha512, EffigiEvidence meta, string notes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("@prefix rdf: <http://www.w3.org/1999/02/22-rdf-syntax-ns#> .");
        sb.AppendLine("@prefix aff4: <http://aff4.org/Schema#> .");
        sb.AppendLine("@prefix xsd: <http://www.w3.org/2001/XMLSchema#> .");
        sb.AppendLine();
        sb.AppendLine($"<{volUrn}>");
        sb.AppendLine("    a aff4:ZipVolume ;");
        sb.AppendLine("    aff4:creationTime \"" + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\"^^xsd:dateTime .");
        sb.AppendLine();
        sb.AppendLine($"<{imgUrn}>");
        sb.AppendLine("    a aff4:DiskImage, aff4:ImageStream ;");
        sb.AppendLine($"    aff4:stored <{volUrn}> ;");
        sb.AppendLine($"    aff4:size {size} ;");
        sb.AppendLine($"    aff4:sectorSize {sector} ;");
        sb.AppendLine($"    aff4:chunkSize {DefaultChunkSize} ;");
        sb.AppendLine($"    aff4:chunksPerSegment {DefaultChunksPerSegment} ;");
        sb.AppendLine($"    aff4:compressionMethod <{method}> ;");
        sb.AppendLine($"    aff4:hash \"{sha256.ToLowerInvariant()}\"^^aff4:SHA256 ;");
        sb.AppendLine($"    aff4:hash \"{sha512.ToLowerInvariant()}\"^^aff4:SHA512 ;");
        if (meta.Case.Length > 0) sb.AppendLine($"    aff4:caseName \"{TurtleLiteral(meta.Case)}\" ;");
        if (meta.Evidence.Length > 0) sb.AppendLine($"    aff4:evidenceNumber \"{TurtleLiteral(meta.Evidence)}\" ;");
        if (meta.Examiner.Length > 0) sb.AppendLine($"    aff4:examiner \"{TurtleLiteral(meta.Examiner)}\" ;");
        if (meta.Description.Length > 0) sb.AppendLine($"    aff4:description \"{TurtleLiteral(meta.Description)}\" ;");
        if (notes.Length > 0) sb.AppendLine($"    aff4:notes \"{TurtleLiteral(notes)}\" ;");
        sb.AppendLine("    aff4:tool \"Effigi (Spoke-Generalmajor)\" .");
        return sb.ToString();
    }
}
