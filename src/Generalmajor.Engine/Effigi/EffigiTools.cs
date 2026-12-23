using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.SharpZipLib.BZip2;
using K4os.Compression.LZ4;
using K4os.Compression.LZ4.Streams;

namespace Generalmajor.Engine;

/// <summary>The programs Effigi starts for the other kinds of image: qemu-img, zstd, xz and libewf's. The one place that starts them: hidden, and on files only.</summary>
public static partial class EffigiTools
{
    /// <summary>The seam. The programs come with this one, in "tools" beside it.</summary>
    internal static string Folder { get; set; } = Path.Combine(AppContext.BaseDirectory, "tools");

    public static string QemuImg => Path.Combine(Folder, "qemu", "qemu-img.exe");
    public static string Zstd => Path.Combine(Folder, "pack", "zstd.exe");
    public static string Xz => Path.Combine(Folder, "pack", "xz.exe");

    /// <summary>qemu-img's own names. "vpc" is a growing .vhd; a fixed one is this program's own.</summary>
    private static readonly Dictionary<string, string> names = new()
    {
        ["vhdx"] = "vhdx", ["vpc"] = "vpc", ["qcow2"] = "qcow2", ["vmdk"] = "vmdk", ["vdi"] = "vdi", ["hdd"] = "parallels", ["dmg"] = "dmg", ["qed"] = "qed", ["qcow"] = "qcow", ["bochs"] = "bochs", ["cloop"] = "cloop",
    };

    public static bool IsQemu(string format) => names.ContainsKey(format);

    public static bool IsPacked(string format) => format is "gz" or "xz" or "zst" or "lz4" or "bz2";

    /// <summary>The image's kind in words, for the messages.</summary>
    public static string Word(string format) => format switch { "gz" => "gzip file", "zst" => "zstd file", "lz4" => "lz4 file", "bz2" => "bzip2 file", "001" => "split raw image", "ova" => "OVA archive", "simg" => "Android sparse image", "aff4" => "AFF4 file", "e01" => "E01", "ex01" => "Ex01", "vpc" => "vhd file", "clonezilla" => "Clonezilla image", _ => format + " file" };

    /// <summary>zstd's own number for a level.</summary>
    internal static int Level(string level) => level switch { "fast" => 1, "best" => 19, _ => 3 };

    [GeneratedRegex(@"^([A-Za-z]:\\|\\\\[^.?\\])")]
    private static partial Regex Ordinary();

    /// <summary>The full name of an ordinary file. Windows' own names for disks and devices never reach a program.</summary>
    internal static string Plain(string path)
    {
        var full = Path.GetFullPath(path);
        return Ordinary().IsMatch(full) ? full : throw new EffigiException("This is a disk, not an image file.");
    }

    /// <summary>Runs a program to its end. "write" gives it what it reads; "read" takes what it says, and may say that it has enough.</summary>
    private static (int Code, string Said) Run(string program, IEnumerable<string> args, Func<Stream, bool> read, CancellationToken stop, Action<Stream>? write = null)
    {
        var (code, said) = Run(new ProcessStartInfo(program, args), read, stop, write);
        var why = string.Join(' ', said.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(2));
        return (code, why.Length > 0 ? why.TrimEnd('.') : $"{Path.GetFileName(program)} ended with the code {code}");
    }

    /// <summary>Runs an MSYS program to its end, its orders given as one line: all that it said. "heard" gets that piece by piece.</summary>
    internal static (int Code, string Text) Talk(string program, string line, Action<string> heard, CancellationToken stop)
    {
        var text = new StringBuilder();
        // noglob: else it takes brackets in a file's name as a pattern.
        var how = new ProcessStartInfo(program, line) { Environment = { ["MSYS"] = "noglob", ["LC_ALL"] = "C.UTF-8" } };
        var (code, said) = Run(how, s =>
        {
            using var from = new StreamReader(s, Encoding.UTF8);
            var b = new char[4096];
            while (from.Read(b) is > 0 and var n)
            {
                text.Append(b, 0, n);
                heard(new(b, 0, n));
            }
            return true;
        }, stop, null, heard);
        return (code, $"{text}\n{said}");
    }

    private static (int Code, string Said) Run(ProcessStartInfo how, Func<Stream, bool> read, CancellationToken stop, Action<Stream>? write = null, Action<string>? heard = null)
    {
        stop.ThrowIfCancellationRequested();
        if (!File.Exists(how.FileName)) throw new IOException(Path.GetFileName(how.FileName) + " is not there");
        (how.UseShellExecute, how.CreateNoWindow, how.RedirectStandardInput, how.RedirectStandardOutput, how.RedirectStandardError, how.StandardErrorEncoding) = (false, true, true, true, true, Encoding.UTF8);
        using var p = Process.Start(how)!;
        void Kill() { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        using var asked = stop.Register(Kill);
        var fed = Task.CompletedTask;
        try
        {
            var said = Task.Run(() =>
            {
                var (all, b) = (new StringBuilder(), new char[4096]);
                while (p.StandardError.Read(b) is > 0 and var n)
                {
                    all.Append(b, 0, n);
                    heard?.Invoke(new(b, 0, n));
                }
                return all.ToString();
            }, CancellationToken.None);
            // In a thread of its own, or its reading and its talking would wait for each other.
            fed = Task.Run(() =>
            {
                using var to = p.StandardInput.BaseStream;
                try { write?.Invoke(to); }
                catch
                {
                    Kill();
                    throw;
                }
            }, CancellationToken.None);
            var enough = !read(p.StandardOutput.BaseStream);
            if (enough) Kill();
            p.WaitForExit();
            stop.ThrowIfCancellationRequested();
            // One that has ended reads no more: its own words say why.
            try { fed.GetAwaiter().GetResult(); } catch (IOException) when (enough || said.Result.Trim().Length > 0 && p.ExitCode != 0) { }
            return (p.ExitCode, said.Result);
        }
        finally
        {
            Kill();
            Task.WaitAny(fed);
        }
    }

    private static string Text(string program, params string[] args)
    {
        var text = new MemoryStream();
        var (code, said) = Run(program, args, s => { s.CopyTo(text); return true; }, default);
        return code == 0 ? Encoding.UTF8.GetString(text.ToArray()) : throw new IOException(said);
    }

    // ---- qemu-img

    /// <summary>One image as qemu-img is told of it: its kind always said, never guessed. With a size, only so many bytes from its start: the end of a fixed .vhd is not the disk's.</summary>
    internal static string Image(string path, string format, long size = 0)
    {
        var file = Plain(path).Replace(",", ",,");
        var first = $"driver=raw,offset=0,size={size},";
        if (!names.TryGetValue(format, out var name)) return $"{first}file.driver=file,file.filename={file}";
        var at = size > 0 ? "file." : "";
        return (size > 0 ? first : "") + $"{at}driver={name},{at}file.driver=file,{at}file.filename={file}";
    }

    internal static long DiskSize(string path, string format)
    {
        using var j = JsonDocument.Parse(Text(QemuImg, "info", "--output=json", "--image-opts", Image(path, format)));
        return j.RootElement.GetProperty("virtual-size").GetInt64();
    }

    /// <summary>How much of the disk inside is data; of a raw image, how much room it takes.</summary>
    internal static long Data(string path, string format)
    {
        if (!IsQemu(format))
        {
            using var i = JsonDocument.Parse(Text(QemuImg, "info", "--output=json", "-f", "raw", Plain(path)));
            return i.RootElement.GetProperty("actual-size").GetInt64();
        }
        using var j = JsonDocument.Parse(Text(QemuImg, "map", "--output=json", "--image-opts", Image(path, format)));
        return j.RootElement.EnumerateArray().Where(x => x.GetProperty("data").GetBoolean()).Sum(x => x.GetProperty("length").GetInt64());
    }

    [GeneratedRegex(@"\((\d+\.\d+)/100%\)")]
    private static partial Regex Percent();

    private static (int Code, string Said) Qemu(Action<double> progress, CancellationToken stop, params string[] args) => Run(QemuImg, args, s =>
    {
        var (b, text) = (new byte[4096], "");
        while (s.Read(b) is > 0 and var n)
        {
            text += Encoding.ASCII.GetString(b, 0, n);
            if (Percent().Matches(text) is not { Count: > 0 } m) continue;
            progress(double.Parse(m[^1].Groups[1].ValueSpan, CultureInfo.InvariantCulture));
            text = text[(m[^1].Index + m[^1].Length)..];
        }
        return true;
    }, stop);

    internal static void Convert(string image, string to, string format, Action<double> progress, CancellationToken stop, string options = "")
    {
        string[] how = options.Length > 0 ? ["-o", options] : [];
        var (code, said) = Qemu(progress, stop, ["convert", "-p", "-t", "writeback", "--image-opts", image, "-O", names.GetValueOrDefault(format, "raw"), .. how, Plain(to)]);
        if (code != 0) throw new IOException(said);
    }

    /// <summary>An <see cref="IOException"/> when the image is cut short: qemu-img itself would read zeros there, and say nothing.</summary>
    internal static void Whole(string path, string format, CancellationToken stop)
    {
        if (format is "qcow2" or "qed" or "vhdx" or "vmdk")
        {
            // 3: some of the file is not used, which does no harm. 63: no check for images of that make.
            var (code, said) = Qemu(_ => { }, stop, "check", "--image-opts", Image(path, format));
            if (code is not (0 or 3 or 63)) throw new IOException($"the image is damaged or cut short ({said})");
        }
        if (format is not ("vdi" or "hdd")) return;
        using var s = new FileStream(Plain(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var h = new byte[512];
        s.ReadExactly(h);
        long U32(int at) => BitConverter.ToUInt32(h, at);
        long end;
        if (format == "vdi") end = U32(0x158) + (U32(0x184) - 1) * (U32(0x178) + U32(0x17C));
        else
        {
            // Where each cluster lies: in sectors, or in clusters in the newer make.
            var list = new byte[Math.Min(U32(32), s.Length / 4) * 4];
            s.Position = 64;
            s.ReadExactly(list);
            end = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(list).ToArray().DefaultIfEmpty().Max() * 512L * (h[9] == 'S' ? U32(28) : 1);
        }
        if (end >= s.Length) throw new IOException("the image is cut short");
    }

    /// <summary>Whether two images hold the same disk, byte for byte.</summary>
    internal static bool Same(string one, string other, Action<double> progress, CancellationToken stop)
    {
        var (code, said) = Qemu(progress, stop, "compare", "-p", "--image-opts", one, other);
        return code is 0 or 1 ? code == 0 : throw new IOException(said);
    }

    // ---- packed raw images

    /// <summary>What is inside a packed file, handed on as it is read. An <see cref="IOException"/> when the file is damaged: each kind carries a checksum of its own.</summary>
    internal static void Unpack(string path, string format, Func<Stream, bool> read, CancellationToken stop)
    {
        using var file = new FileStream(Plain(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Unpack(file, format, read, stop);
    }

    internal static void Unpack(Stream file, string format, Func<Stream, bool> read, CancellationToken stop)
    {
        if (format == "gz")
        {
            using var inside = new GZipStream(file, CompressionMode.Decompress);
            try { read(inside); } catch (InvalidDataException e) { throw new IOException(e.Message, e); }
            return;
        }
        if (format == "lz4")
        {
            using var inside = LZ4Stream.Decode(file, leaveOpen: true);
            // A damaged length in it comes as an ArgumentException.
            try { read(inside); } catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException) { throw new IOException(e.Message, e); }
            return;
        }
        if (format == "bz2")
        {
            using var inside = new BZip2InputStream(file) { IsStreamOwner = false };
            try { read(inside); } catch (Exception e) when (e is BZip2Exception or InvalidDataException) { throw new IOException(e.Message, e); }
            return;
        }
        var all = true;
        string[] args = format == "xz" ? ["-d", "-c", "-q"] : ["-d", "-c", "-q", "--long=31"];
        var (code, said) = Run(format == "xz" ? Xz : Zstd, args, s => all = read(s), stop, file.CopyTo);
        if (all && code != 0) throw new IOException(said);
    }

    /// <summary>The first bytes inside a packed file; fewer when it holds no more.</summary>
    internal static byte[] Start(string path, string format, int count)
    {
        var b = new byte[count];
        var got = 0;
        Unpack(path, format, s => (got = s.ReadAtLeast(b, count, false)) < count, default);
        return b[..got];
    }

    [GeneratedRegex(@"Decompressed Size:[^\(]*\((\d+) B\)")]
    private static partial Regex ZstdSize();

    /// <summary>The size of what is inside a packed file, as the file itself says it; 0 when it does not.</summary>
    internal static long SaidSize(string path, string format)
    {
        path = Plain(path);
        if (format == "xz") return Text(Xz, "--robot", "--list", "--", path).Split('\n').Select(l => l.Split('\t')).FirstOrDefault(f => f[0] == "totals") is { Length: > 4 } t && long.TryParse(t[4], out var x) ? x : 0;
        if (format == "zst") return ZstdSize().Match(Text(Zstd, "-lv", "--", path)) is { Success: true } m ? long.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : 0;
        if (format == "bz2") return 0;
        if (format == "lz4")
        {
            using var ls = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var h = new byte[14];
            return ls.ReadAtLeast(h, 14, false) == 14 && (h[4] & 0x08) != 0 ? BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(6)) : 0;
        }
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var b = new byte[4];
        if (s.Length < 22) return 0;
        s.Position = s.Length - 4;
        s.ReadExactly(b);
        // gzip keeps only the last 32 bits of it. They are all of it when 4 GB more could not have been packed so small.
        var size = (long)BitConverter.ToUInt32(b);
        return size + (1L << 32) > s.Length * 1032 ? size : 0;
    }

    /// <summary>The size of what is inside a packed file. One that does not say it is read through.</summary>
    internal static long PackedSize(string path, string format)
    {
        if (SaidSize(path, format) is > 0 and var said) return said;
        long n = 0;
        Unpack(path, format, s =>
        {
            var b = new byte[1 << 20];
            while (s.Read(b) is > 0 and var got) n += got;
            return true;
        }, default);
        return n;
    }

    /// <summary>Packs what "write" gives; zstd is told its size where that is known. The level is zstd's own number.</summary>
    internal static void Pack(Action<Stream> write, long size, string to, int level, CancellationToken stop)
    {
        var (code, said) = Run(Zstd, ["-q", "-f", "-T0", "-" + level, .. size > 0 ? new[] { "--stream-size=" + size } : [], "-o", Plain(to)], s => { s.CopyTo(Stream.Null); return true; }, stop, write);
        if (code != 0) throw new IOException(said);
    }

    /// <summary>Packs what "write" gives into a standard LZ4 frame (.img.lz4), with a checksum of all that is in it.</summary>
    internal static void PackLz4(Action<Stream> write, long size, string to, string level, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var settings = new LZ4EncoderSettings
        {
            CompressionLevel = level == "best" ? LZ4Level.L09_HC : level == "fast" ? LZ4Level.L00_FAST : LZ4Level.L03_HC,
            ContentChecksum = true,
        };
        using var fs = new FileStream(Plain(to), FileMode.Create, FileAccess.Write, FileShare.None);
        using var lz4 = LZ4Stream.Encode(fs, settings, leaveOpen: false);
        write(lz4);
    }
}
