using System.Security.Cryptography;

namespace Generalmajor.Engine;

// Image files of other kinds: unpacked before the copy, made after it, or one made out of another.
public sealed partial class EffigiJob
{
    /// <summary>The raw working file that the From image was unpacked into.</summary>
    private string unpacked = "";

    private void Delete(params string[] files)
    {
        foreach (var f in files)
            try { if (Directory.Exists(f)) Directory.Delete(f, true); else File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("not deleted: " + e.Message); }
    }

    private Action<double> Percent => p => Progress = new(old.Size, (long)(old.Size * p / 100), 0);

    private Action<long> Bytes => n => Progress = new(old.Size, n, 0);

    /// <summary>The From image of another kind, unpacked into a raw working file; the copy then reads that.</summary>
    private void Unpack(CancellationToken stop)
    {
        var (file, format, word, before) = (old.ImageFile, old.ImageFormat, EffigiTools.Word(old.ImageFormat), Progress);
        var volumes = ask.Volumes();
        EffigiVolume? On(string path) => EffigiImages.VolumeOf(path, volumes);
        bool OnTo(string path) => !to.IsFile && On(path) is { } v && v.Disks.Contains(to.Number);
        if (OnTo(file)) throw Failed("The From image is on the To disk. Nothing was done.");
        // A Clonezilla image is a folder.
        var mark = $"{old.Size} " + string.Join(' ', (Directory.Exists(file) ? Directory.GetFiles(file) : EffigiEwf.Is(format) ? EffigiEwf.Files(file) : format == "001" ? EffigiImages.SplitParts(file).Parts ?? [file] : [file]).Select(f => new FileInfo(f)).Select(f => $"{f.Length} {f.LastWriteTimeUtc.Ticks}"));
        // Beside it, beside the result, or where the copies are kept.
        var places = new[] { Path.GetDirectoryName(file)!, to.IsImageTarget ? Path.GetDirectoryName(to.ImageFile)! : ask.Root, ask.Root }.Distinct().Where(d => !OnTo(d)).Select(d => Path.Combine(d, Path.GetFileName(file) + ".effigi-unpacked.raw")).ToList();
        var at = places.FirstOrDefault(p => File.Exists(p + ".ok") && File.ReadAllText(p + ".ok") == mark && File.Exists(p) && new FileInfo(p).Length == old.Size);
        if (at is null)
        {
            at = places.FirstOrDefault(Room) ?? throw Failed($"Too little room. To read {(EffigiEwf.Is(format) ? "an" : "a")} {word}, Effigi first unpacks it into a raw working file of {Words.Size(old.Size)}, and there is no room for that beside it, beside the result, or where the copies are kept. Nothing was written.");
            stopText = "Stopped while unpacking. The half working file was deleted; nothing else was changed.";
            Doing(format == "clonezilla" ? "Rebuilding the disk from the Clonezilla image" : $"Unpacking the {word}", Path.GetFileName(file));
            Log($"unpacking {file} ({format}) into {at}");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                Delete(at + ".ok", at);
                if (EffigiTools.IsQemu(format))
                {
                    var image = EffigiTools.Image(file, format);
                    EffigiTools.Whole(file, format, stop);
                    EffigiTools.Convert(image, at, "img", Percent, stop);
                    Doing($"Checking the {word}", Path.GetFileName(file));
                    if (!EffigiTools.Same(image, EffigiTools.Image(at, "img", old.Size), Percent, stop)) throw new IOException("what was unpacked differs from the image");
                }
                else if (format == "clonezilla")
                {
                    var (image, why) = EffigiClonezilla.Read(file);
                    if (image is null) throw new IOException(why);
                    foreach (var p in image.Empty) Log($"  /dev/{p} has no image (swap or skipped): it is left empty");
                    using var raw = Sparse(at);
                    EffigiClonezilla.Rebuild(image, raw, Bytes, stop);
                    raw.Flush(true);
                }
                else if (EffigiEwf.Is(format)) Log("  MD5 of what was in it: " + EffigiEwf.Unpack(file, at, Percent, stop) + (EffigiEwf.Read(file).Inside is { Md5.Length: > 0 } ? ", as stored inside it" : "; none is stored inside it"));
                else if (format == "001") UnpackSplit(at, stop);
                else if (format == "ova") UnpackOva(file, at, stop);
                else if (format == "simg") { using var raw = Sparse(at); EffigiSimg.Unpack(file, raw, Bytes, stop); }
                else if (format == "aff4") { using var raw = Sparse(at); var (s256, _) = EffigiAff4.Unpack(file, raw, Bytes, stop); Log("  AFF4 SHA-256 verified: " + s256); }
                else UnpackRaw(file, format, at, stop);
                if (new FileInfo(at).Length is var n && n != old.Size) throw new IOException($"{n} bytes were in it, not {old.Size}");
                File.WriteAllText(at + ".ok", mark);
            }
            catch (Exception e)
            {
                Delete(at, at + ".info");
                if (e is OperationCanceledException) throw;
                Log("ERROR " + e);
                throw Failed($"The From image cannot be read: {e.Message.TrimEnd('.')}. Nothing was written.");
            }
        }
        else Log("the raw working file of an earlier run is used again: " + at);
        unpacked = at;
        old = (old with { Target = at, ImageFormat = "img", WholeOnly = false }).WithTable();
        (Progress, stopText) = (before, "Stopped. Nothing was copied.");

        bool Room(string path)
        {
            if (On(path) is { FileSystem: "FAT" or "FAT32" } or { IsReadOnly: true }) return false;
            try { return (On(path)?.Free ?? new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace) >= old.Size + (1 << 20); } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
        }
    }

    private static FileStream Sparse(string file)
    {
        using (new FileStream(file, FileMode.CreateNew)) { }
        EffigiMedium.MakeSparse(file);
        return new(file, FileMode.Open, FileAccess.ReadWrite);
    }

    private void UnpackOva(string file, string at, CancellationToken stop)
    {
        var (ova, why) = EffigiOva.Inspect(file);
        if (ova is null) throw new IOException(why);
        var tmpVmdk = at + ".ova.vmdk";
        try
        {
            Doing("Extracting disk from OVA", Path.GetFileName(ova.VmdkName));
            EffigiOva.ExtractVmdk(file, ova.VmdkName, tmpVmdk, Bytes, stop);
            Doing("Unpacking the vmdk inside OVA", Path.GetFileName(ova.VmdkName));
            var image = EffigiTools.Image(tmpVmdk, "vmdk");
            EffigiTools.Whole(tmpVmdk, "vmdk", stop);
            EffigiTools.Convert(image, at, "img", Percent, stop);
            Doing("Checking the unpacked OVA disk", Path.GetFileName(file));
            if (!EffigiTools.Same(image, EffigiTools.Image(at, "img", old.Size), Percent, stop)) throw new IOException("what was unpacked differs from the image");
        }
        finally { Delete(tmpVmdk); }
    }

    /// <summary>Streams a healthy disk directly into .img.zst without a raw working copy; returns false to fall back to EffigiCopier if reading fails.</summary>
    private bool TryStreamZstd(IEffigiMedium from, CancellationToken stop)
    {
        var (file, name, before) = (to.ImageFile, Path.GetFileName(to.ImageFile), Progress);
        var readFailed = false;
        using var shaHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5Hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        Doing("Packing into zstd", name);
        stopText = "Stopped. The zstd file was not finished, so it was deleted.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            EffigiTools.Pack(s => ReadAll(from, stop, (b, n) =>
            {
                try { shaHash.AppendData(b, 0, n); md5Hash.AppendData(b, 0, n); s.Write(b, 0, n); }
                catch (IOException) { throw; }
            }), old.Size, file, EffigiTools.Level(ask.Level), stop);
        }
        catch (IOException e)
        {
            readFailed = true;
            Delete(file);
            Log("direct zstd stream fell back to working copy: " + e.Message);
        }
        catch (OperationCanceledException) { Delete(file); throw; }
        if (readFailed) { Progress = before; return false; }

        var went = System.Convert.ToHexString(shaHash.GetHashAndReset());
        var wentMd5 = System.Convert.ToHexString(md5Hash.GetHashAndReset());
        if (hashing) (sha, md5) = (went, wentMd5);
        Doing("Checking the zstd file", name);
        long size = 0;
        EffigiTools.Unpack(file, "zst", s => Pieces(s, stop, (b, n) => { shaHash.AppendData(b, 0, n); size += n; }), stop);
        var back = System.Convert.ToHexString(shaHash.GetHashAndReset());
        if (size != old.Size || back != went) throw Wrong("Checked the zstd file", $"it unpacks to {size} bytes with SHA-256 {back}, but {old.Size} bytes with {went} went in");
        var bytes = new FileInfo(file).Length;
        if (!hashing)
            try { File.WriteAllText(ReportFile = file + ".effigi-report.txt", ZstdReport(bytes, back)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("report not written: " + e.Message); }
        Steps = [new("Packed into zstd", true, $"{Words.Size(bytes)}, level {ask.Level} (streamed directly)"), new("Checked the zstd file", true, $"read back whole: it unpacks to {size} bytes with SHA-256 {back}, the same as what went in")];
        if (hashing) Steps = [new("Hashes of the copy", true, $"SHA-256 {sha}, MD5 {md5} (in the report)"), .. Steps];
        foreach (var s in Steps) Log($"{s.Step}: {s.Message}");
        throw new End("done", $"{Words.Size(old.Size)} copied.");
    }

    private List<EffigiStep> StreamPackedToZstd(string sourceFile, string sourceFormat, CancellationToken stop)
    {
        var (file, name) = (to.ImageFile, Path.GetFileName(to.ImageFile));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Doing("Packing into zstd", name);
        long written = 0;
        EffigiTools.Pack(dst => EffigiTools.Unpack(sourceFile, sourceFormat, src => Pieces(src, stop, (b, n) =>
        {
            hash.AppendData(b, 0, n);
            dst.Write(b, 0, n);
            written += n;
        }), stop), old.Size, file, EffigiTools.Level(ask.Level), stop);
        var went = System.Convert.ToHexString(hash.GetHashAndReset());
        if (written != old.Size) throw Wrong("Checked the zstd file", $"{written} bytes came out of the source, expected {old.Size}");
        Doing("Checking the zstd file", name);
        long size = 0;
        EffigiTools.Unpack(file, "zst", s => Pieces(s, stop, (b, n) => { hash.AppendData(b, 0, n); size += n; }), stop);
        var back = System.Convert.ToHexString(hash.GetHashAndReset());
        if (size != old.Size || back != went) throw Wrong("Checked the zstd file", $"it unpacks to {size} bytes with SHA-256 {back}, but {old.Size} bytes with {went} went in");
        var bytes = new FileInfo(file).Length;
        try { File.WriteAllText(ReportFile = file + ".effigi-report.txt", ZstdReport(bytes, back)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("report not written: " + e.Message); }
        return [new("Packed into zstd", true, $"{Words.Size(bytes)}, level {ask.Level} (streamed directly)"), new("Checked the zstd file", true, $"read back whole: it unpacks to {size} bytes with SHA-256 {back}, the same as what went in")];
    }

    private void UnpackSplit(string at, CancellationToken stop)
    {
        using var raw = Sparse(at);
        using var src = Open(old, false);
        ReadAll(src, stop, (b, n) =>
        {
            if (b.AsSpan(0, n).IndexOfAnyExcept((byte)0) >= 0) raw.Write(b, 0, n); else raw.Position += n;
        });
        raw.SetLength(old.Size);
        raw.Flush(true);
    }

    private void UnpackRaw(string file, string format, string at, CancellationToken stop)
    {
        using var raw = Sparse(at);
        EffigiTools.Unpack(file, format, s => Pieces(s, stop, (b, n) =>
        {
            if (raw.Position + n > old.Size) throw new IOException($"more than {old.Size} bytes were in it");
            // Zeros are left out: they take no room.
            if (b.AsSpan(0, n).IndexOfAnyExcept((byte)0) >= 0) raw.Write(b, 0, n); else raw.Position += n;
        }), stop);
        raw.SetLength(raw.Position);
        raw.Flush(true);
    }

    /// <summary>A stream to its end, piece by piece.</summary>
    private bool Pieces(Stream s, CancellationToken stop, Action<byte[], int> piece)
    {
        var b = new byte[1 << 20];
        long at = 0;
        while (s.ReadAtLeast(b, b.Length, false) is > 0 and var n)
        {
            stop.ThrowIfCancellationRequested();
            piece(b, n);
            Progress = new(old.Size, at += n, 0);
        }
        return true;
    }

    /// <summary>The image file that was asked for, made out of a raw one, read back and compared.</summary>
    private List<EffigiStep> Make(EffigiDisk from, CancellationToken stop)
    {
        var (file, word, before, copy) = (to.ImageFile, EffigiTools.Word(to.ImageFormat), Progress, from.IsImageTarget);
        var again = copy ? $"The raw working copy is kept ({from.Target}): press Go on, and Effigi makes it out of that without copying the disk again." : "Press Next to start again.";
        if (File.Exists(file) || Directory.Exists(file)) throw Failed("A file with this name is already there. Change the name. Nothing was written.");
        if (EffigiEwf.Is(to.ImageFormat) && EffigiEwf.Taken(file)) throw Failed("Parts of an E01 with this name are already there. Change the name. Nothing was written.");
        stopText = $"Stopped. The {word} was not finished, so it was deleted. {again}";
        List<EffigiStep> steps;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            steps = to.ImageFormat switch { "zst" => MakeZstd(from, stop), "lz4" => MakeLz4(from, stop), "aff4" => MakeAff4(from, stop), "clonezilla" => MakeClonezilla(from, stop), "e01" or "ex01" => MakeEwf(from, stop), _ => MakeQemu(from, copy, stop) };
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Delete([.. EffigiEwf.Is(to.ImageFormat) ? EffigiEwf.Parts(file) : [file]]);
            if (e is OperationCanceledException) throw;
            Log("ERROR " + e);
            throw Failed($"The {word} could not be made: {e.Message.TrimEnd('.')}. The half {(to.ImageFormat == "clonezilla" ? "folder" : "file")} was deleted. {again}");
        }
        foreach (var s in steps) Log($"{s.Step}: {s.Message}");
        if (copy)
        {
            Delete(from.Target);
            steps.Add(new("Raw working copy", !File.Exists(from.Target), File.Exists(from.Target) ? "could NOT be deleted: " + from.Target : "deleted"));
        }
        (Progress, stopText) = (before, StoppedText);
        return steps;
    }

    /// <summary>The result is not what went in. It is kept, so that it can be looked at.</summary>
    private End Wrong(string step, string why)
    {
        Steps = [.. Steps, new(step, false, why)];
        return Failed($"The {EffigiTools.Word(to.ImageFormat)} is not right: {why}. Do not use it. It was kept at {to.ImageFile} so it can be looked at.");
    }

    private List<EffigiStep> MakeQemu(EffigiDisk from, bool copy, CancellationToken stop)
    {
        var (file, format) = (to.ImageFile, to.ImageFormat);
        var area = copy ? Path.GetFileName(file) : $"{ask.Old.ImageFormat} to {format}";
        var source = EffigiTools.Image(from.Target, from.ImageFormat, EffigiTools.IsQemu(from.ImageFormat) ? 0 : from.Size);
        Doing(copy ? $"Making the {format} file" : "Converting", area);
        EffigiTools.Whole(from.Target, from.ImageFormat, stop);
        EffigiTools.Convert(source, file, format, Percent, stop, ask.Esxi && format == "vmdk" ? "subformat=streamOptimized" : "");
        // Windows opens no VHDX that is sparse.
        if (format == "vhdx") EffigiMedium.MakeSparse(file, false);
        Doing("Comparing", area);
        if (EffigiTools.DiskSize(file, format) is var n && n != from.Size) throw Wrong("Compared", $"it holds a disk of {n} bytes, but {from.Size} went in");
        if (!EffigiTools.Same(source, EffigiTools.Image(file, format), Percent, stop)) throw Wrong("Compared", "it differs from " + (copy ? "the raw working copy" : "the source"));
        return [new(copy ? $"Made the {format} file" : "Converted", true, $"into {format} ({EffigiImages.Text(format)}); the file takes {Words.Size(new FileInfo(file).Length)}"), new("Compared", true, $"the result holds the same disk as the {(copy ? "raw working copy" : "source")}, byte for byte")];
    }

    private List<EffigiStep> MakeClonezilla(EffigiDisk from, CancellationToken stop)
    {
        var (dir, name) = (to.ImageFile, Path.GetFileName(to.ImageFile));
        Doing("Writing the Clonezilla image", name);
        using (var m = Open(from, false))
            foreach (var line in EffigiClonezilla.Write(from.WithTable(), m, dir, EffigiTools.Level(ask.Level), Bytes, stop)) Log("  " + line);
        Doing("Checking the Clonezilla image", name);
        var (image, why) = EffigiClonezilla.Read(dir);
        if (image is null) throw Wrong("Checked the Clonezilla image", "it cannot be read back: " + why.TrimEnd('.'));
        if (image.Size != from.Size) throw Wrong("Checked the Clonezilla image", $"it says a disk of {image.Size} bytes, but {from.Size} went in");
        using (var raw = new FileStream(from.Target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            try { EffigiClonezilla.Compare(image, raw, Bytes, stop); } catch (IOException e) { throw Wrong("Checked the Clonezilla image", e.Message); }
        return [new("Written as a Clonezilla image", true, $"{Words.Size(image.Bytes)} in {image.Parts.Count} partition image(s), level {ask.Level}"), new("Checked the Clonezilla image", true, "read back with Effigi's own reader (every checksum) and every block equal to the disk it was made of. What lies outside the partitions is not in such an image")];
    }

    private List<EffigiStep> MakeZstd(EffigiDisk from, CancellationToken stop)
    {
        var (file, name) = (to.ImageFile, Path.GetFileName(to.ImageFile));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Doing("Packing into zstd", name);
        using (var m = Open(from, false))
            EffigiTools.Pack(s => ReadAll(m, stop, (b, n) =>
            {
                hash.AppendData(b, 0, n);
                s.Write(b, 0, n);
            }), from.Size, file, EffigiTools.Level(ask.Level), stop);
        var went = System.Convert.ToHexString(hash.GetHashAndReset());
        if (sha.Length > 0 && sha != went) throw Wrong("Checked the zstd file", $"SHA-256 {went} went in, but the copy's own hash is {sha}");
        Doing("Checking the zstd file", name);
        long size = 0;
        EffigiTools.Unpack(file, "zst", s => Pieces(s, stop, (b, n) =>
        {
            hash.AppendData(b, 0, n);
            size += n;
        }), stop);
        var back = System.Convert.ToHexString(hash.GetHashAndReset());
        if (size != from.Size || back != went) throw Wrong("Checked the zstd file", $"it unpacks to {size} bytes with SHA-256 {back}, but {from.Size} bytes with {went} went in");
        var bytes = new FileInfo(file).Length;
        if (!hashing)
            try { File.WriteAllText(ReportFile = file + ".effigi-report.txt", ZstdReport(bytes, back)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("report not written: " + e.Message); }
        return [new("Packed into zstd", true, $"{Words.Size(bytes)}, level {ask.Level}"), new("Checked the zstd file", true, $"read back whole: it unpacks to {size} bytes with SHA-256 {back}, the same as what went in")];
    }

    private string ZstdReport(long bytes, string hash)
    {
        var from = ask.Old.ImageFile.Length > 0 ? ask.Old.ImageFile : $"disk {old.Number} {old.Model} {old.Serial}, by way of a raw working copy";
        return Ascii($"""
            EFFIGI ZSTD REPORT
            ==================
            Made by Effigi in Spoke-Generalmajor. This is a plain text file; the numbers are exact.

              Started:        {Started:yyyy-MM-dd HH:mm:ss}
              Ended:          {DateTime.Now:yyyy-MM-dd HH:mm:ss}
              File:           {to.ImageFile}
              Size on disk:   {bytes} bytes ({Words.Size(bytes)})
              Format:         zstd (a compressed raw disk image; unpack it with zstd -d to get the raw .img)
              Made from:      {from}
              Level:          {ask.Level}
              Disk inside:    {old.Size} bytes
              SHA-256 of the disk inside:  {hash}
              Checked:        read back whole: the zstd file unpacks to the same bytes as went in; zstd's own checksum passed.

            """);
    }

    private List<EffigiStep> MakeLz4(EffigiDisk from, CancellationToken stop)
    {
        var (file, name) = (to.ImageFile, Path.GetFileName(to.ImageFile));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Doing("Packing into lz4", name);
        using (var m = Open(from, false))
            EffigiTools.PackLz4(s => ReadAll(m, stop, (b, n) =>
            {
                hash.AppendData(b, 0, n);
                s.Write(b, 0, n);
            }), from.Size, file, ask.Level, stop);
        var went = System.Convert.ToHexString(hash.GetHashAndReset());
        if (sha.Length > 0 && sha != went) throw Wrong("Checked the lz4 file", $"SHA-256 {went} went in, but the copy's own hash is {sha}");
        Doing("Checking the lz4 file", name);
        long size = 0;
        EffigiTools.Unpack(file, "lz4", s => Pieces(s, stop, (b, n) =>
        {
            hash.AppendData(b, 0, n);
            size += n;
        }), stop);
        var back = System.Convert.ToHexString(hash.GetHashAndReset());
        if (size != from.Size || back != went) throw Wrong("Checked the lz4 file", $"it unpacks to {size} bytes with SHA-256 {back}, but {from.Size} bytes with {went} went in");
        var bytes = new FileInfo(file).Length;
        return [new("Packed into lz4", true, $"{Words.Size(bytes)}, level {ask.Level}"), new("Checked the lz4 file", true, $"read back whole: it unpacks to {size} bytes with SHA-256 {back}, the same as what went in")];
    }

    private List<EffigiStep> MakeAff4(EffigiDisk from, CancellationToken stop)
    {
        var (file, name) = (to.ImageFile, Path.GetFileName(to.ImageFile));
        Doing("Packing into AFF4", name);
        (string Sha256, string Sha512) went;
        using (var m = Open(from, false))
            went = EffigiAff4.Write(m, from.Size, old.Sector, file, ask.Ewf.Compression, ask.Ewf, ask.Notes, Bytes, stop);
        if (sha.Length > 0 && sha != went.Sha256) throw Wrong("Packed into AFF4", $"SHA-256 {went.Sha256} went in, but the copy's own hash is {sha}");
        Doing("Checking the AFF4 file", name);
        (string Sha256, string Sha512) back;
        try { back = EffigiAff4.Verify(file, Bytes, stop); } catch (IOException e) { throw Wrong("Checked the AFF4 file", "reading it back failed: " + e.Message); }
        if (back.Sha256 != went.Sha256 || back.Sha512 != went.Sha512) throw Wrong("Checked the AFF4 file", $"it holds SHA-256 {back.Sha256}, but {went.Sha256} went in");
        var bytes = new FileInfo(file).Length;
        return [new("Packed into AFF4", true, $"{Words.Size(bytes)}, compression {ask.Ewf.Compression}"), new("Checked the AFF4 file", true, $"read back whole: SHA-256 {back.Sha256} and SHA-512 verified")];
    }

    private List<EffigiStep> MakeEwf(EffigiDisk from, CancellationToken stop)
    {
        var (file, name, word) = (to.ImageFile, Path.GetFileName(to.ImageFile), EffigiTools.Word(to.ImageFormat));
        var (packed, check) = ("Packed into " + word, "Checked the " + word);
        Doing("Packing into " + word, name);
        // Read here as well: what the program read is never taken on its word alone.
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var hash = sha.Length > 0 ? Task.FromResult(sha) : Task.Run(() => Sha(from, both.Token), CancellationToken.None);
        (string Md5, string Sha) said;
        try { said = EffigiEwf.Pack(from.Target, from.Size, old.Sector, file, ask.Ewf, ask.Notes, Percent, stop); }
        catch
        {
            both.Cancel();
            Task.WaitAny(hash);
            throw;
        }
        var went = hash.GetAwaiter().GetResult();
        Log($"packed: MD5 {said.Md5}, SHA-256 {said.Sha}");
        if (EffigiEwf.Parts(file) is not { Count: > 0 } parts) throw new IOException($"ewfacquire said it was done, but no {word} file is there");
        if (said.Sha != went) throw Wrong(packed, $"SHA-256 {went} was to go in, but {said.Sha} did");
        Doing("Checking the " + word, name);
        (string Md5, string Sha) back;
        try { back = EffigiEwf.Verify(file, Percent, stop); } catch (IOException e) { throw Wrong(check, "reading it back failed: " + e.Message); }
        if (back.Sha != went) throw Wrong(check, $"it holds SHA-256 {back.Sha}, but {went} went in");
        var (inside, why) = EffigiEwf.Read(file);
        if (inside is null) throw Wrong(check, why.TrimEnd('.'));
        if (inside.Size != from.Size) throw Wrong(check, $"it holds a disk of {inside.Size} bytes, but {from.Size} went in");
        if (inside.Md5 != said.Md5) throw Wrong(check, $"the MD5 stored inside it is {inside.Md5}, but that of what went in is {said.Md5}");
        try { File.WriteAllText(EwfReportFile = file + ".effigi-e01.txt", EwfReport(parts, inside, back.Sha)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("report not written: " + e.Message); }
        return [new(packed, true, $"{parts.Count} file(s), {Words.Size(parts.Sum(p => new FileInfo(p).Length))}, compression {ask.Ewf.Compression}"), new(check, true, $"read back whole: SHA-256 {back.Sha} is what went in; MD5 stored inside {inside.Md5}")];
    }

    private static string Sha(EffigiDisk from, CancellationToken stop)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var s = new FileStream(from.Target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var b = new byte[4 << 20];
        for (long at = 0; at < from.Size; at += b.Length)
        {
            stop.ThrowIfCancellationRequested();
            var n = (int)Math.Min(b.Length, from.Size - at);
            s.ReadExactly(b, 0, n);
            hash.AppendData(b, 0, n);
        }
        return System.Convert.ToHexString(hash.GetHashAndReset());
    }

    private string EwfReport(IReadOnlyList<string> parts, EffigiEwf.Inside inside, string hash)
    {
        var from = ask.Old.ImageFile.Length > 0 ? ask.Old.ImageFile : $"disk {old.Number} {old.Model} {old.Serial}, by way of a raw working copy";
        var bytes = parts.Sum(p => new FileInfo(p).Length);
        static string Or(string s) => s.Length > 0 ? s : "(left empty)";
        return Ascii($"""
            EFFIGI E01 REPORT
            =================
            Made by Effigi in Spoke-Generalmajor. This is a plain text file; the numbers are exact.

              Started:        {Started:yyyy-MM-dd HH:mm:ss}
              Ended:          {DateTime.Now:yyyy-MM-dd HH:mm:ss}
              File:           {parts[0]}{(parts.Count > 1 ? $" and {parts.Count - 1} more part(s), to {Path.GetFileName(parts[^1])}" : "")}
              Size on disk:   {bytes} bytes ({Words.Size(bytes)}) in {parts.Count} file(s)
              Format:         {(to.ImageFormat == "ex01" ? "Ex01 (EnCase 7, version 2). EXPERIMENTAL: libewf calls its Ex01 writing work in progress." : "E01 (EnCase 6)")}
              Made from:      {from}
              Compression:    {ask.Ewf.Compression}; parts of at most {(ask.Ewf.PartBytes == EffigiEwf.OneFile ? "any size (one file)" : ask.Ewf.Part)}
              Disk inside:    {inside.Size} bytes, {inside.Sector}-byte sectors
              Case number:    {Or(inside.Case)}
              Evidence number: {Or(inside.Evidence)}
              Examiner:       {Or(inside.Examiner)}
              Description:    {Or(inside.Description)}
              Notes:          {Or(inside.Notes)}
              (These five are stored inside the E01, as read back from it.)
              MD5, stored inside the E01:  {inside.Md5}
              SHA-256 of the disk inside:  {hash} (in this report only: the E01 format as libewf writes it stores MD5 alone)
              Checked:        read back whole by ewfverify: every block passed its checksum, the MD5 stored inside matches, and the SHA-256 equals that of the data that went in{(sha.Length > 0 ? " and the hash of the copy" : "")}.
              Tool:           {EffigiEwf.About("ewfacquire.exe")}
              Tool:           {EffigiEwf.About("ewfverify.exe")}

            The E01 tools are libewf 20260924, built from source for Generalmajor (its author marks the release experimental).

            """);
    }

    // ---- one image file into another

    private void Convert(CancellationToken stop)
    {
        Doing("Checking the image file");
        var (image, why) = EffigiImages.Source(ask.Old.ImageFile);
        old = image ?? throw Failed($"The From image cannot be read: {why} Nothing was written.");
        to = EffigiImages.Stub(old, ask.NewImage);
        if (ask.Root.Length == 0) throw Failed(MissingRoot("convert"));
        Folder = Path.Combine(ask.Root, $"{DateTime.Now:yyyyMMdd-HHmmss}-convert-{EffigiFolder.Safe(Path.GetFileNameWithoutExtension(old.ImageFile))}");
        Directory.CreateDirectory(Folder);
        log = Path.Combine(Folder, "effigi.log");
        var kind = old.ImageFormat;
        Log($"START convert {old.ImageFile} -> {to.ImageFile}");
        var need = EffigiImages.Need(old, null, to.ImageFormat, "", true, ask.Ewf.Compression == "none").Bytes;
        if (EffigiImages.TargetWhy(old, to.ImageFile, ask.Volumes(), need, part: ask.Ewf.PartBytes) is { Count: > 0 } no) throw Failed(string.Join(' ', no) + " Nothing was written.");
        // Streaming packed raw (.gz/.xz) directly into .zst needs no unpacked working file at all.
        if (kind is "gz" or "xz" && to.ImageFormat == "zst")
        {
            var keptDirect = new EffigiStep("Source file", true, "kept, not changed");
            Directory.CreateDirectory(Path.GetDirectoryName(to.ImageFile)!);
            try { Steps = [.. StreamPackedToZstd(old.ImageFile, kind, stop), keptDirect]; }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                Delete(to.ImageFile);
                if (e is OperationCanceledException) throw;
                Log("ERROR " + e);
                throw Failed($"The zstd file could not be made: {e.Message.TrimEnd('.')}. The half file was deleted. Press Next to start again.");
            }
            throw new End("done", "Converted into zstd file and compared: the result holds the same disk as the source. The source file is kept.");
        }
        // qemu-img makes one of its kinds out of another by itself; split raw only needs unpacking for qemu-img, E01/Ex01 or Clonezilla.
        var needsSingle = EffigiTools.IsQemu(to.ImageFormat) || EffigiEwf.Is(to.ImageFormat) || to.ImageFormat == "clonezilla";
        if (!EffigiImages.Own.Contains(kind) && !(EffigiTools.IsQemu(kind) && EffigiTools.IsQemu(to.ImageFormat)) && (kind != "001" || needsSingle)) Unpack(stop);
        var kept = new EffigiStep("Source file", true, "kept, not changed");
        var done = $"Converted into {(EffigiEwf.Is(to.ImageFormat) ? EffigiTools.Word(to.ImageFormat) : to.ImageFormat)} and compared: the result holds the same disk as the source. The source file is kept.";
        if (!EffigiImages.Own.Contains(to.ImageFormat))
        {
            Steps = [.. Make(old, stop), kept];
            throw new End("done", done);
        }
        if (EffigiImages.Create(to) is { Length: > 0 } not) throw Failed(not);
        try
        {
            var (a, b) = (new byte[1 << 20], new byte[1 << 20]);
            using (var from = Open(old, false))
            using (var target = Open(to, true))
            {
                foreach (var compare in new[] { false, true })
                {
                    Doing(compare ? "Comparing" : "Converting", $"{kind} to {to.ImageFormat}");
                    stopText = compare ? "Stopped while comparing. The result was not proved, so the half-checked file was deleted. Press Next to convert it again."
                        : "Stopped. The half file was deleted; nothing else was changed. A convert cannot go on from where it stopped: press Next to start it again.";
                    for (long at = 0; at < old.Size; at += a.Length)
                    {
                        stop.ThrowIfCancellationRequested();
                        var n = (int)Math.Min(a.Length, old.Size - at);
                        from.Read(at, a, n);
                        if (compare)
                        {
                            target.Read(at, b, n);
                            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n)))
                            {
                                Steps = [new("Compared", false, $"the result differs from the source near byte {at}")];
                                throw Failed($"The result differs from the source (near byte {at}). Do not use it. It was kept at {to.ImageFile} so it can be looked at.");
                            }
                        }
                        else if (a.AsSpan(0, n).IndexOfAnyExcept((byte)0) >= 0) target.Write(at, a, n);
                        Progress = new(old.Size, at + n, 0);
                    }
                    if (!compare) target.Flush();
                }
            }
            EffigiImages.Finish(to);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            Delete(to.ImageFile);
            if (e is IOException) { Log("ERROR " + e.Message); throw Failed($"The image could not be converted: {e.Message.TrimEnd('.')}. The half file was deleted."); }
            throw;
        }
        Steps = [new("Converted", true, $"into {to.ImageFormat} ({EffigiImages.Text(to.ImageFormat)}); the file takes {Words.Size(new FileInfo(to.ImageFile).Length)}"), new("Compared", true, "the result holds the same disk as the source, byte for byte"), kept];
        throw new End("done", done);
    }
}
