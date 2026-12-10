using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Generalmajor.Engine;

/// <summary>What a piece of the test data read back as, in bytes.</summary>
/// <param name="Over">Holds another place's test data: the drive wraps round.</param>
/// <param name="FirstBad">The first bad place, -1: none.</param>
/// <param name="OverFrom">The place the overwriting data belongs to.</param>
public sealed record LitmusMeasure(long Good, long Over, long Changed, long FirstBad, long OverFrom);

/// <summary>The test data: pseudo-random, the same every time for the same place, and every 4 KiB block names its own place.</summary>
public sealed class LitmusPattern : IDisposable
{
    public const int Block = 4096;

    private readonly Aes aes = Aes.Create();
    private byte[] zeros = [];

    public LitmusPattern() => aes.KeySize = 128;

    /// <summary>This run's number, in every block.</summary>
    public int Run { get; } = RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue) | 1;

    public void Fill(long place, Span<byte> into)
    {
        if (zeros.Length < into.Length) zeros = new byte[into.Length];
        Span<byte> iv = stackalloc byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(iv, place);
        BinaryPrimitives.WriteInt32LittleEndian(iv[8..], Run);
        aes.EncryptCbc(zeros.AsSpan(0, into.Length), iv, into, PaddingMode.None);
        for (var o = 0; o < into.Length; o += Block)
        {
            "IFC1"u8.CopyTo(into[o..]);
            BinaryPrimitives.WriteInt32LittleEndian(into[(o + 4)..], Run);
            BinaryPrimitives.WriteInt64LittleEndian(into[(o + 8)..], place + o);
        }
    }

    public byte[] Bytes(long place, int count)
    {
        var b = new byte[count];
        Fill(place, b);
        return b;
    }

    /// <summary>The place a block says it belongs to; -1: it is not one of this run's.</summary>
    public long Stamp(ReadOnlySpan<byte> block) => block.StartsWith("IFC1"u8) && BinaryPrimitives.ReadInt32LittleEndian(block[4..]) == Run ? BinaryPrimitives.ReadInt64LittleEndian(block[8..]) : -1;

    public LitmusMeasure Measure(ReadOnlySpan<byte> got, ReadOnlySpan<byte> want, long place)
    {
        if (got.SequenceEqual(want)) return new(got.Length, 0, 0, -1, -1);
        var (good, over, changed, firstBad, overFrom) = (0L, 0L, 0L, -1L, -1L);
        for (var o = 0; o < got.Length; o += Block)
        {
            var b = got.Slice(o, Block);
            if (b.SequenceEqual(want.Slice(o, Block))) { good += Block; continue; }
            if (firstBad < 0) firstBad = place + o;
            var s = Stamp(b);
            if (s >= 0 && s != place + o)
            {
                over += Block;
                if (overFrom < 0) overFrom = s;
            }
            else changed += Block;
        }
        return new(good, over, changed, firstBad, overFrom);
    }

    public void Dispose() => aes.Dispose();
}
