using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Generalmajor.Engine;

/// <summary>Random data that can be made again for the check. Block k is AES-256 of random lanes, under a key made from a master key and k; both live only in memory.</summary>
internal sealed class WipeStream : IDisposable
{
    public const int Block = 16 << 20;

    private readonly byte[] master = RandomNumberGenerator.GetBytes(32), lanes = RandomNumberGenerator.GetBytes(Block);
    private readonly Aes aes = Aes.Create();

    public void Fill(long index, byte[] into)
    {
        Span<byte> seed = stackalloc byte[40];
        master.CopyTo(seed);
        BinaryPrimitives.WriteInt64LittleEndian(seed[32..], index);
        aes.Key = SHA256.HashData(seed);
        aes.EncryptEcb(lanes, into, PaddingMode.None);
    }

    public void Dispose() => aes.Dispose();

    /// <summary>Where the sample check reads 1 MB each: the first, the last, and evenly between.</summary>
    public static IReadOnlyList<long> Sample(long size, int count = 256)
    {
        var slots = size >> 20;
        var n = Math.Min(count, slots);
        var plan = new List<long>();
        for (var i = 0; i < n; i++)
        {
            var at = (n > 1 ? (long)Math.Floor((slots - 1) * (i / (double)(n - 1))) : 0) << 20;
            if (!plan.Contains(at)) plan.Add(at);
        }
        return plan;
    }
}
