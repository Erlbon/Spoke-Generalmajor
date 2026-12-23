using System.Security.Cryptography;

namespace Generalmajor.Engine;

/// <summary>The checksum of every piece as it was read from the From disk. It is kept beside the map, so that a copy that goes on later can be compared whole.</summary>
internal sealed class EffigiSums : IDisposable
{
    private const int Length = 8 + 8 + 4 + 32;
    private readonly FileStream file;

    /// <summary>Read from the file: a large disk has millions of them.</summary>
    public IEnumerable<(long Out, int Count, byte[] Hash)> All()
    {
        file.Position = 0;
        var r = new byte[Length];
        while (file.ReadAtLeast(r, Length, false) == Length) yield return (BitConverter.ToInt64(r, 8), BitConverter.ToInt32(r, 16), r[20..]);
    }

    /// <summary>What was written before the map was saved is copied again: only what the map calls copied counts.</summary>
    public EffigiSums(string path, EffigiMap map)
    {
        file = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        var b = new byte[file.Length / Length * Length];
        file.ReadExactly(b);
        file.SetLength(0);
        var copied = map.Runs("+");
        for (var i = 0; i < b.Length; i += Length)
        {
            var r = b.AsSpan(i, Length);
            var (from, to, count) = (BitConverter.ToInt64(r), BitConverter.ToInt64(r[8..]), BitConverter.ToInt32(r[16..]));
            if (Within(copied, from, from + count)) Add(from, to, count, r[20..].ToArray());
        }
    }

    private static bool Within(List<EffigiRun> runs, long start, long end)
    {
        var (low, high) = (0, runs.Count - 1);
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (start < runs[mid].Start) high = mid - 1;
            else if (start >= runs[mid].End) low = mid + 1;
            else return end <= runs[mid].End;
        }
        return false;
    }

    public void Add(long from, long to, ReadOnlySpan<byte> bytes) => Add(from, to, bytes.Length, SHA256.HashData(bytes));

    private void Add(long from, long to, int count, byte[] hash)
    {
        file.Write(BitConverter.GetBytes(from));
        file.Write(BitConverter.GetBytes(to));
        file.Write(BitConverter.GetBytes(count));
        file.Write(hash);
    }

    public void Save() => file.Flush(true);

    public void Dispose() => file.Dispose();
}
