using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Generalmajor.Engine;
using static Generalmajor.App.EffigiLook;

namespace Generalmajor.App;

// The one card below the two columns: built again when the step changes, never on a timer.
internal sealed partial class EffigiWindow
{
    private Row? liveCount, liveMain, liveAmount, liveTime;
    private Bar? liveBar;

    private static LookButton Put(WrapPanel row, LookButton b, Action click)
    {
        b.Click += (_, _) => click();
        row.Children.Add(b);
        return b;
    }

    private void ShowBand()
    {
        (liveCount, liveMain, liveAmount, liveTime, liveBar) = (null, null, null, null, null);
        band.Children.Clear();
        band.Children.Add(step switch { "pick" => PickBand(), "confirm" => ConfirmBand(), "countdown" => CountBand(), "copying" => CopyBand(), _ => EndBand() });
        if (note.Length > 0) band.Children.Add(new Row(noteBad ? "warn" : "info", note, noteBad ? Theme.Warn : Theme.TextDim));
        SayLive();
    }

    private static Row Dimmed(string text) => new("info", text, Theme.TextDim, Theme.TextDim);

    private static Row Plain(string text, string icon = "", Brush? colour = null) => new(icon, text, colour);

    // ---------------------------------------------------------------- pick

    /// <summary>What will be copied, from the partition table alone: the From disk is not read before the copy starts.</summary>
    private List<string> Preview()
    {
        var (o, t) = (old!, to!);
        if (EveryByte) return [$"1. The whole disk, every byte, {Words.Size(o.Size)}: the partitions with their empty space, and everything between and after them, where TestDisk looks for lost partitions."];
        var parts = o.Parts.OrderBy(p => p.Offset).ToList();
        if (parts.Count == 0) return [$"The From disk has no partition table that can be read: the whole disk is copied, {Words.Size(o.Size)}."];
        var order = parts.Where(p => p is { Kind: "data", IsNtfs: true }).OrderByDescending(p => p.Size).Take(1).ToList();
        order.AddRange(parts.Where(p => p.Kind == "efi"));
        order.AddRange(parts.Where(p => p.Kind == "recovery"));
        order.AddRange(parts.Where(p => !order.Contains(p)).ToList());
        var move = EffigiPlan.MoveOf(o, t);
        return order.Select((p, i) => $"{i + 1}. {p.Label}, {Words.Size(p.Size)}: "
            + (p.IsNtfs ? o.WholeOnly ? o.ImageFormat == "img" ? "NTFS in a .img file: copied whole" : $"copied whole, from the {EffigiTools.Word(o.ImageFormat)}" : "NTFS: only the used space" : p.Kind != "msr" && p.Fs.Length > 0 ? p.Fs + ": copied whole" : "copied whole") + (move?.Index == p.Index ? ", to the end of the To disk" : "")).ToList();
    }

    /// <summary>What happens when an image of another kind is read or made.</summary>
    private IEnumerable<string> KindRows()
    {
        var (o, t) = (old!, to!);
        var where = $"beside it, beside the result, or {(Pc.IsPe ? "on the stick" : "in Effigi's copies folder")}: wherever there is room";
        var needsUnpack = o.ImageFile.Length > 0 && !EffigiImages.Own.Contains(o.ImageFormat)
            && !(IsConvert && EffigiTools.IsQemu(o.ImageFormat) && EffigiTools.IsQemu(t.ImageFormat))
            && !(IsConvert && o.ImageFormat is "gz" or "xz" && t.ImageFormat == "zst")
            && (o.ImageFormat != "001" || IsConvert && (EffigiTools.IsQemu(t.ImageFormat) || EffigiEwf.Is(t.ImageFormat) || t.ImageFormat == "clonezilla"));
        if (needsUnpack)
            yield return EffigiEwf.Is(o.ImageFormat) ? $"The {EffigiTools.Word(o.ImageFormat)} is first unpacked into a raw working file of {Words.Size(o.Size)} ({where}) and checked against the MD5 stored inside it. The working file is deleted when the job has ended; the {EffigiTools.Word(o.ImageFormat)} itself is only read."
                : o.ImageFormat == "aff4" ? $"The AFF4 file is first unpacked into a raw working file of {Words.Size(o.Size)} ({where}) and checked against the SHA-256 and SHA-512 stored inside it. The working file is deleted when the job has ended; the AFF4 file itself is only read."
                : o.ImageFormat == "clonezilla" ? $"The Clonezilla image is first rebuilt as a raw disk file of {Words.Size(o.Size)} ({where}), and every checksum in its partclone images is checked as it is read. The working file is deleted when the job has ended; the image folder itself is only read. Experimental support: Effigi has not yet read an image made by a real Clonezilla."
                : $"The {EffigiTools.Word(o.ImageFormat)} is first unpacked into a raw working file of {Words.Size(o.Size)} ({where}), and checked as it is unpacked. The working file is deleted when the job has ended; the image file itself is only read.";
        if (!t.IsImageTarget) yield break;
        if (IsConvert && (toSpecial.Length > 0 || t.ImageFormat == "hdd"))
            yield return $"Experimental: Effigi makes this file and reads it back, but has not tried it on {toSpecial switch { "esxi" => "ESXi", "azure" => "Azure", _ => "Parallels" }}.";
        if (EffigiImages.Own.Contains(t.ImageFormat) || t.DirectTarget) yield break;
        var word = EffigiTools.Word(t.ImageFormat);
        var hashed = t.ImageFormat is "zst" or "lz4" or "aff4" || EffigiEwf.Is(t.ImageFormat);
        if (t.ImageFormat == "clonezilla")
        {
            if (!IsConvert) yield return "The copy goes into a raw working copy first. That is written into the Clonezilla image folder, the folder is read back and checked against the raw copy, and only then is the working copy deleted.";
            yield return "The folder holds one zstd-packed image per partition; NTFS partitions hold their used clusters only, every other file system is saved whole. Experimental support: it is built to the format Clonezilla restores, but a real Clonezilla has not yet restored one made by Effigi.";
        }
        else if (!IsConvert) yield return $"The copy goes into a raw working copy first. The {word} is made from that, read back whole and checked, and only then is the working copy deleted.{(t.ImageFormat == "zst" || EffigiEwf.Is(t.ImageFormat) ? $" A text report is written beside the {word}." : "")}";
        else if (EffigiEwf.Is(t.ImageFormat)) yield return "A text report is written beside it.";
        if (t.ImageFormat == "clonezilla" && EveryByte) yield return "A Clonezilla image holds the partitions only, and of NTFS only what is used. For TestDisk or as evidence, take .img, zstd or AFF4.";
        if (!IsConvert && !EveryByte && hashed) yield return $"Only the used space is copied, so the {word} holds zeros where the disk is empty and its hash is not the disk's own. For an evidence copy, tick Copy every byte.";
    }

    private Card PickBand()
    {
        var c = new Card("copyfile", IsConvert ? "What will be made" : "What will be copied");
        var why = PairWhy();
        if (EveryByteOffered)
        {
            // First: it decides what the rows below say.
            c.Add(Make.Tick("Copy every byte (for TestDisk, or as evidence)", everyByte, SetEveryByte, bold: true));
            c.Add(Dimmed(everyByte ? $"The whole disk is read, also its empty space, so TestDisk can look for lost partitions on the copy. The copy gets SHA-256 and MD5 hashes and a text report. Slower than a used-space copy. The To {(toImage ? "image" : "disk")} needs room for all {Words.Size(old!.Size)}."
                : "Tick it when TestDisk is to look for lost partitions on the copy, or when the copy is evidence (hashes and a text report): a used-space copy leaves out the empty space where lost partitions are found."));
            if (everyByte)
            {
                c.Add(Make.Tick("Afterwards, compare the copy with the From disk (reads the From disk a second time)", verify, on => verify = on)).Margin = new(26, 4, 0, 0);
                c.Add(Dimmed("Only runs when the copy ended with nothing unreadable: a disk that is failing is never read twice."));
            }
            else if (to is not null && EffigiJob.ReadsBack(to))
            {
                c.Add(Make.Tick("Afterwards, read the copy back and compare it", verify, on => verify = on));
                c.Add(Dimmed("Each piece is compared with what was read from the From disk, which is not read again. It takes about as long as reading the image file. Without it, the copy is not checked."));
            }
        }
        if (old is { ImageFile: "" }) c.Add(Plain(EffigiJob.HiddenText(old), "warn", Theme.Warn));
        if (old is null || to is null)
            c.Add(Dimmed($"Pick {(fromImage ? "the image file to copy from on the left" : "the From disk on the left")} and {(toImage ? "the volume for the image file on the right" : "the To disk on the right")}. Both stay on screen the whole time. Each column's switch (Disk / Image file) copies into, or from, an image file instead of a disk."));
        else if (why.Count > 0) foreach (var w in why) c.Add(Plain(w, "bad", Theme.Bad));
        else if (IsConvert)
        {
            c.Add(Plain($"1. {Path.GetFileName(old.ImageFile)} ({old.ImageFormat.ToUpperInvariant()}, a disk of {Words.Size(old.Size)}) is {(to.ImageFormat is "zst" or "lz4" or "aff4" || EffigiEwf.Is(to.ImageFormat) ? "packed" : to.ImageFormat == "clonezilla" ? "written" : "converted")} into {Path.GetFileName(to.ImageFile)} ({EffigiImages.Text(to.ImageFormat)})."));
            c.Add(Plain(to.ImageFormat == "clonezilla" ? "2. The folder is read back whole: every checksum in it, and every block against the source." : to.ImageFormat == "aff4" ? "2. The AFF4 file is read back whole: its SHA-256 and SHA-512 hashes are checked against what went in." : EffigiEwf.Is(to.ImageFormat) ? $"2. The {EffigiTools.Word(to.ImageFormat)} is read back whole: every block against its own checksum, and its hash against the hash of what went in." : to.ImageFormat is "zst" or "lz4" ? "2. The result is read back whole: its hash is checked against what went in." : "2. The two files are compared, byte for byte: the result must hold the same disk as the source. This takes about as long as the convert."));
            foreach (var r in KindRows()) c.Add(Dimmed(r));
            c.Add(Dimmed("The source file is only read and is kept. Nothing inside the disk is changed: the result keeps its disk IDs and partitions."));
        }
        else
        {
            foreach (var r in Preview()) c.Add(Plain(r));
            foreach (var r in KindRows()) c.Add(Dimmed(r));
            c.Add(Dimmed(EveryByte ? "Afterwards: nothing is changed on the copy. It keeps the From disk's own disk IDs and partition table, byte for byte, and nothing is grown or moved."
                    + (to.IsImageTarget ? "" : " The To disk stays hidden from Windows (offline), so Windows does not write to it; TestDisk reads it as it is.") + " The areas that could not be read are listed."
                : to.IsImageTarget ? "Afterwards: the image's partition table is checked and any damaged files are listed. Nothing inside the image is changed: it keeps the From disk's own disk IDs. A new disk ID, a bigger Windows partition and start files come when the image is written to a disk."
                : "Afterwards: a new disk ID (so Windows does not hide the copy), the Windows partition made bigger, start files written, and a list of any damaged files."));
            if (resume is { } rs && !fresh)
            {
                string On(string between) => rs.Made is { } m ? m.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + between + m.ToString("HH:mm", CultureInfo.InvariantCulture) : "an earlier date";
                c.Add(Plain(rs.Done ? $"You copied these two disks before (started {On(" ")}): {Words.Size(rs.Rescued)} copied, {Words.Size(rs.Bad)} unreadable. The copy will now only finish the last steps. To copy everything again, press Start fresh. Its copy folder: {rs.Folder}"
                    : $"A copy of these two disks was started on {On(" at ")} and is {rs.Pct}% done ({Words.Size(rs.Rescued)} copied, {Words.Size(rs.Bad)} unreadable). It will go on from there. Not the same disks? Press Start fresh. Its copy folder: {rs.Folder}", "warn", Theme.Warn));
            }
            else if (resume is not null) c.Add(Plain($"Starting fresh: a new folder is used. The old progress stays {(Pc.IsPe ? "on the stick" : "in its own folder")}.", "fresh"));
        }
        var row = c.Buttons();
        Put(row, Button("Next: check and confirm", "next", primary: true), () => { AskConfirm(); ShowAll(); }).IsEnabled = old is not null && to is not null && why.Count == 0;
        if (resume is not null)
        {
            if (fresh) Put(row, Button("Go on from the earlier copy", "back"), () => { fresh = false; ShowAll(); });
            else Put(row, Button("Start fresh", "fresh"), () => { fresh = true; ShowAll(); });
        }
        return c;
    }

    // ---------------------------------------------------------------- confirm

    /// <summary>Goes into the report of an every-byte copy. Never required.</summary>
    private void NotesBox(Card c)
    {
        if (EffigiEwf.Is(to!.ImageFormat) || to.ImageFormat == "aff4") { EvidenceBoxes(c); return; }
        if (!EveryByte) return;
        c.Add(new Row("log", "Notes for the report (case number, who handed in the disk, anything the report should say). Not required.", bold: true));
        c.Add(new Grid { Margin = new(26, 2, 0, 6), ColumnDefinitions = { new() { MaxWidth = 620 } }, Children = { ManyLines(64) } });
    }

    private TextBox ManyLines(double height)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Height = height, Text = notes };
        box.TextChanged += (_, _) => notes = box.Text;
        return box;
    }

    /// <summary>The five that are stored inside an E01. None is required.</summary>
    private void EvidenceBoxes(Card c)
    {
        ReadExaminer();
        c.Add(new Row("log", $"Stored inside the {EffigiTools.Word(to!.ImageFormat)} and in its report. None of these is required.", bold: true));
        var fields = new StackPanel { Margin = new(0, 0, 18, 0) };
        void Field(string label, string now, Action<string> set)
        {
            var box = Make.Input(now, 220);
            box.MaxLength = 200;
            box.TextChanged += (_, _) => set(box.Text);
            fields.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 4), Children = { new Border { Width = 124, Child = Dim(label).At(0, 4, 0, 0) }, box } });
        }
        Field("Case number", ewf.Case, s => ewf = ewf with { Case = s });
        Field("Evidence number", ewf.Evidence, s => ewf = ewf with { Evidence = s });
        Field("Examiner", ewf.Examiner, s => ewf = ewf with { Examiner = s });
        Field("Description", ewf.Description, s => ewf = ewf with { Description = s });
        var many = ManyLines(120);
        (many.MaxLength, many.Width, many.VerticalAlignment) = (1000, 420, VerticalAlignment.Top);
        c.Add(Make.Flow(fields, new StackPanel { Orientation = Orientation.Horizontal, Children = { Dim("Notes").At(0, 4, 10, 0), many } })).Margin = new(26, 2, 0, 6);
    }

    private void StartCount()
    {
        (count, step) = (10, "countdown");
        ShowAll();
        countTimer.Start();
    }

    private void ToPick()
    {
        step = "pick";
        ShowAll();
    }

    private Card ConfirmBand()
    {
        var (o, t) = (old!, to!);
        var from = Capital(NameOf(o));
        if (t.IsImageTarget)
        {
            // A new file erases nothing: no code to type.
            var c = new Card("key", IsConvert ? "Confirm the convert" : "Confirm the image file");
            var volume = EffigiImages.VolumeOf(t.ImageFile, volumes);
            var where = volume is null ? "" : $" on {volume.Name}, about {Words.Size(Need(volume))}";
            var goingOn = resume is not null && !fresh;
            var other = !EffigiImages.Own.Contains(t.ImageFormat) && !t.DirectTarget;
            c.Add(Plain((IsConvert ? $"Effigi makes {t.ImageFile}{where}, and then compares it with the source. Nothing else on that volume is changed."
                : goingOn ? other ? $"The copy goes on in the raw working copy {t.Target}, which is then packed into {t.ImageFile} and checked." : $"The copy goes on in {t.ImageFile}."
                : other ? $"The {EffigiTools.Word(t.ImageFormat)} {t.ImageFile} will be made{where.Replace("about", "up to")} while the raw working copy is there too: first a raw working copy, which is made into the {EffigiTools.Word(t.ImageFormat)}, checked and then deleted. Nothing else on that volume is changed." : $"The image file {t.ImageFile} will be made{where}. Nothing else on that volume is changed.")
                + (EveryByte ? " Every byte of the From disk goes into it (for TestDisk), and nothing in it is changed afterwards." : "") + (EffigiEwf.Is(t.ImageFormat) ? $" Compression: {ewf.Compression}; parts of at most: {(ewf.Part == "One file" ? "any size (one file)" : ewf.Part)}." : t.ImageFormat == "aff4" ? $" Compression: {ewf.Compression}." : "") + $" {from} itself is only read.", "info"));
            NotesBox(c);
            var row = c.Buttons();
            focusMe = Put(row, Button(IsConvert ? "Convert" : goingOn ? "Go on with the image" : t.ImageFormat is "zst" or "lz4" or "aff4" || EffigiEwf.Is(t.ImageFormat) ? "Make the " + EffigiTools.Word(t.ImageFormat) : t.ImageFormat == "clonezilla" ? "Make the Clonezilla image folder" : "Make the image", "play", primary: true), StartCount);
            Put(row, Button("Back", "back"), ToPick);
            return c;
        }
        var b = new Card("key", "Confirm the To disk");
        b.Add(Plain($"Everything on disk {t.Number} ({t.Model}, {Words.Size(t.Size)}, {t.Shown.ShortId}) will be erased and overwritten with {(EveryByte ? "every byte of" : "a copy of")} {NameOf(o)}. This cannot be undone. {from} itself is not changed.", "warn", Theme.Warn));
        NotesBox(b);
        b.Add(new Row("key", (codeFromSerial ? "Type the last 6 characters of the To disk's serial number: " : "This disk has no usable serial number. Type this code: ") + code, bold: true));
        var r = b.Buttons();
        var box = Make.Input(typed, 140).At(0, 4, 10, 4);
        Theme.Mono.On(box);
        (box.CharacterCasing, box.MaxLength) = (CharacterCasing.Upper, 6);
        r.Children.Add(box);
        var go = Put(r, Button("Copy", "play", primary: true), () => { if (typed == code) StartCount(); });
        go.IsEnabled = typed == code;
        box.TextChanged += (_, _) =>
        {
            typed = box.Text;
            go.IsEnabled = typed == code;
        };
        Put(r, Button("Back", "back"), ToPick);
        focusMe = box;
        return b;
    }

    private Card CountBand()
    {
        var c = new Card("clock", IsConvert ? "Starting the convert" : "Starting the copy");
        c.Add(liveCount = new("clock", " ", bold: true));
        c.Add(Plain($"{Capital(NameOf(old!))}{(to!.IsImageTarget ? " into " : " onto ")}{NameOf(to)}. Press Stop if this is wrong; nothing has been written yet.", colour: Theme.TextDim));
        Put(c.Buttons(), Button("Stop", "stop", Theme.Bad), () => { countTimer.Stop(); ToPick(); }).MinHeight = 40;
        return c;
    }

    // ---------------------------------------------------------------- copying

    private Card CopyBand()
    {
        var c = new Card("copyfile", IsConvert ? "Converting" : "Copying");
        c.Add(liveBar = new());
        c.Add(liveMain = Plain(" ", "copyfile"));
        c.Add(liveAmount = Plain(" ", "disk"));
        c.Add(liveTime = new("clock", " ", Theme.TextDim, Theme.TextDim));
        const string bars = "The bar on the From side shows the copy: green copied, red unreadable, grey still to do. ";
        c.Add(Dimmed(IsConvert ? "Effigi reads the source and writes the new file, then reads both to compare them. The source is not changed."
            : to!.IsImageTarget ? bars + "The image file grows as the copy goes on."
            : EveryByte ? bars + "Every byte is read, so this takes longer than a used-space copy. The To disk is hidden from Windows (offline) now and stays so afterwards, so nothing writes to the copy TestDisk is to search."
            : bars + "While copying, the To disk is hidden from Windows (set offline). It comes back when the copy is finished."));
        Put(c.Buttons(), Button(IsConvert ? "Stop (the half file is deleted)" : "Stop and keep what is copied", "stop", Theme.Bad), StopJob).IsEnabled = stop is not { IsCancellationRequested: true };
        return c;
    }

    private static string Said(string phase) => phase.Split(' ')[0] switch { "Unpacking" => "unpacked", "Packing" => "packed", "Rebuilding" => "rebuilt", "Writing" => "written", "Making" => "made", "Comparing" => "compared", "Checking" => "read back and checked", _ => "" };

    /// <summary>Only words and bars: nothing is built again.</summary>
    private void SayLive()
    {
        liveCount?.Said = $"The {(IsConvert ? "convert" : "copy")} starts in {count} s.";
        if (liveMain is null || status is not { } s) return;
        var p = s.Progress ?? new(0, 0, 0);
        var phase = s.Phase.Length > 0 ? s.Phase : "Getting ready";
        liveMain.Said = phase + (s.Area.Length > 0 ? ": " + s.Area : "") + (p.Domain > 0 ? $"  ({p.Pct}%)" : "");
        var amount = $"{Words.Size(p.Rescued)} of {Words.Size(p.Domain)} ";
        liveAmount!.Said = p.Domain <= 0 ? IsConvert ? "The convert is starting" : $"Reading what is used on the From disk (once; it is kept {(Pc.IsPe ? "on the stick" : "in the copy folder")})"
            : IsConvert ? amount + (Said(phase) is { Length: > 0 } w ? w : "converted") : Said(phase) is { Length: > 0 } x ? amount + x : phase.StartsWith("Reading the ", StringComparison.Ordinal) ? amount + "read" : amount + $"copied, {Words.Size(p.Bad)} unreadable";
        var quiet = DateTime.Now - lastWord;
        liveTime!.Said = "Running for " + Duration(DateTime.Now - jobStart) + (quiet.TotalSeconds > 60 ? $". No word from the copy for {Duration(quiet)}; a slow area on a failing disk can take this long." : "");
        liveBar!.Show(p.Domain > 0 ? Math.Clamp(p.Pct, 0, 100) / 100.0 : -1);
    }

    // ---------------------------------------------------------------- the end of a run

    private Card EndBand()
    {
        var (title, icon, colour) = step switch
        {
            "quiet" => ("The From disk stopped answering", "snow", Theme.Warn), "stopped" => ("Stopped", "stop", Theme.Text),
            "done" => (IsConvert ? "The convert is ready" : "The copy is ready", "ok", Theme.Good), _ => (IsConvert ? "The convert did not finish" : "The copy did not finish", "bad", Theme.Bad),
        };
        var (c, s) = (new Card(icon, title), status ?? new());
        if (s.Message.Length > 0) c.Add(Plain(s.Message, colour: colour));
        if (step == "quiet") c.Add(Plain("The From disk has stopped answering. Let it rest for a while, plug it in again, then press Go on. What was already copied is kept.", "snow"));
        foreach (var x in s.Steps ?? []) c.Add(new Row(x.Ok ? "ok" : "bad", $"{x.Step}: {x.Message}", x.Ok ? Theme.Text : Theme.Bad, x.Ok ? Theme.Good : Theme.Bad));
        if (to is { IsImageTarget: true } && step != "failed" && !(IsConvert && step == "stopped")) c.Add(Plain("Saved as: " + to.ImageFile, "disk"));
        if (s.Folder.Length > 0) c.Add(new Row("folder", (IsConvert ? "Log folder: " : "Copy folder (progress, log, partition table backups): ") + s.Folder, Theme.TextDim, Theme.TextDim));
        if (step == "done" && NoBackText.Length > 0) c.Add(Dimmed(NoBackText));
        var row = c.Buttons();
        if (step == "done" && BackText.Length > 0) Put(row, Button(BackText, launch.From == "disk-general" ? "back" : "next", primary: true), GoBack);
        if (step is "quiet" or "stopped") Put(row, Button(IsConvert ? "Convert again" : "Go on", "play", primary: true), () => StartJob(goingOn: true));
        void File_(string text, string path)
        {
            if (path.Length > 0 && File.Exists(path)) Put(row, Button(text, "log"), () => OpenFile(path));
        }
        File_("Open the report", s.Report);
        File_($"Open the {(s.EwfReport.Contains(".Ex01.", StringComparison.OrdinalIgnoreCase) ? "Ex01" : "E01")} report", s.EwfReport);
        if (s.Folder.Length > 0)
        {
            File_("Unread areas", Path.Combine(s.Folder, "unreadable-areas.txt"));
            File_("Files hit by unreadable parts", Path.Combine(s.Folder, "unreadable-files.txt"));
            File_("Open the log", Path.Combine(s.Folder, "effigi.log"));
        }
        Put(row, Button("Pick other disks", "back"), () =>
        {
            (step, status, domain, copied, unread, note) = ("pick", null, [], [], [], "");
            toPathAuto = true;
            ReadDisks();
            ShowAll();
        });
        return c;
    }
}
