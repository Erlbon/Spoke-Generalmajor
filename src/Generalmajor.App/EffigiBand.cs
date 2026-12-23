using System.Globalization;
using Generalmajor.Engine;
using static Generalmajor.App.EffigiLook;

namespace Generalmajor.App;

// The one card below the two columns: built again when the step changes, never on a timer.
internal sealed partial class EffigiForm
{
    private Row? liveCount, liveMain, liveAmount, liveTime;
    private Canvas? liveBar;
    private double part = -1;
    private int tick;

    private static FlowLayoutPanel NewBand(string title, string icon, int width)
    {
        var c = new CanvasFlow
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Padding = new(14, 8, 12, 10), Margin = new(0, 0, 0, 10), MinimumSize = new(width, 0),
        };
        c.Paint += (_, e) => Make.Fill(e.Graphics, Theme.Amber, 0, 0, 3, c.Height);
        c.Controls.Add(new Row(icon, title, width - 28, Theme.WhiteWarm, Theme.Amber, bold: true));
        return c;
    }

    private FlowLayoutPanel ButtonRow(FlowLayoutPanel c)
    {
        var f = new FlowLayoutPanel { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = new(0, 4, 0, 2), MaximumSize = new(BandWidth - 28, 0) };
        c.Controls.Add(f);
        return f;
    }

    private static RoundButton Put(FlowLayoutPanel row, RoundButton b, Action click)
    {
        b.Click += (_, _) => click();
        row.Controls.Add(b);
        return b;
    }

    private void ShowBand()
    {
        (liveCount, liveMain, liveAmount, liveTime, liveBar) = (null, null, null, null, null);
        band.SuspendLayout();
        Make.Clear(band.Controls);
        band.Controls.Add(step switch { "pick" => PickBand(), "confirm" => ConfirmBand(), "countdown" => CountBand(), "copying" => CopyBand(), _ => EndBand() });
        if (note.Length > 0) band.Controls.Add(new Row(noteBad ? "warn" : "info", note, BandWidth - 4, noteBad ? Theme.Warn : Theme.TextDim) { BackColor = Theme.Slate });
        band.ResumeLayout();
        SayLive();
    }

    private Row Dimmed(string text) => new("info", text, BandWidth - 28, Theme.TextDim, Theme.TextDim);

    private Row Plain(string text, string icon = "", Color? colour = null) => new(icon, text, BandWidth - 28, colour);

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

    private static CheckBox Tick(string text, bool on, Font font, int left, Action<bool> changed)
    {
        var b = new CheckBox { Text = text, UseMnemonic = false, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, BackColor = Theme.SlateRise, Font = font, Margin = new(left, 2, 0, 0), Checked = on };
        b.CheckedChanged += (_, _) => changed(b.Checked);
        return b;
    }

    private FlowLayoutPanel PickBand()
    {
        var c = NewBand(IsConvert ? "What will be made" : "What will be copied", "copy", BandWidth);
        var why = PairWhy();
        if (EveryByteOffered)
        {
            // First: it decides what the rows below say.
            c.Controls.Add(Tick("Copy every byte (for TestDisk, or as evidence)", everyByte, Theme.UiBold, 0, on => BeginInvoke(() => SetEveryByte(on))));
            c.Controls.Add(Dimmed(everyByte ? $"The whole disk is read, also its empty space, so TestDisk can look for lost partitions on the copy. The copy gets SHA-256 and MD5 hashes and a text report. Slower than a used-space copy. The To {(toImage ? "image" : "disk")} needs room for all {Words.Size(old!.Size)}."
                : "Tick it when TestDisk is to look for lost partitions on the copy, or when the copy is evidence (hashes and a text report): a used-space copy leaves out the empty space where lost partitions are found."));
            if (everyByte)
            {
                c.Controls.Add(Tick("Afterwards, compare the copy with the From disk (reads the From disk a second time)", verify, Theme.Ui, 26, on => verify = on));
                c.Controls.Add(Dimmed("Only runs when the copy ended with nothing unreadable: a disk that is failing is never read twice."));
            }
            else if (to is not null && EffigiJob.ReadsBack(to))
            {
                c.Controls.Add(Tick("Afterwards, read the copy back and compare it", verify, Theme.Ui, 0, on => verify = on));
                c.Controls.Add(Dimmed("Each piece is compared with what was read from the From disk, which is not read again. It takes about as long as reading the image file. Without it, the copy is not checked."));
            }
        }
        if (old is { ImageFile: "" }) c.Controls.Add(Plain(EffigiJob.HiddenText(old), "warn", Theme.Warn));
        if (old is null || to is null)
            c.Controls.Add(Dimmed($"Pick {(fromImage ? "the image file to copy from on the left" : "the From disk on the left")} and {(toImage ? "the volume for the image file on the right" : "the To disk on the right")}. Both stay on screen the whole time. Each column's switch (Disk / Image file) copies into, or from, an image file instead of a disk."));
        else if (why.Count > 0) foreach (var w in why) c.Controls.Add(Plain(w, "bad", Theme.Bad));
        else if (IsConvert)
        {
            c.Controls.Add(Plain($"1. {Path.GetFileName(old.ImageFile)} ({old.ImageFormat.ToUpperInvariant()}, a disk of {Words.Size(old.Size)}) is {(to.ImageFormat is "zst" or "lz4" or "aff4" || EffigiEwf.Is(to.ImageFormat) ? "packed" : to.ImageFormat == "clonezilla" ? "written" : "converted")} into {Path.GetFileName(to.ImageFile)} ({EffigiImages.Text(to.ImageFormat)})."));
            c.Controls.Add(Plain(to.ImageFormat == "clonezilla" ? "2. The folder is read back whole: every checksum in it, and every block against the source." : to.ImageFormat == "aff4" ? "2. The AFF4 file is read back whole: its SHA-256 and SHA-512 hashes are checked against what went in." : EffigiEwf.Is(to.ImageFormat) ? $"2. The {EffigiTools.Word(to.ImageFormat)} is read back whole: every block against its own checksum, and its hash against the hash of what went in." : to.ImageFormat is "zst" or "lz4" ? "2. The result is read back whole: its hash is checked against what went in." : "2. The two files are compared, byte for byte: the result must hold the same disk as the source. This takes about as long as the convert."));
            foreach (var r in KindRows()) c.Controls.Add(Dimmed(r));
            c.Controls.Add(Dimmed("The source file is only read and is kept. Nothing inside the disk is changed: the result keeps its disk IDs and partitions."));
        }
        else
        {
            foreach (var r in Preview()) c.Controls.Add(Plain(r));
            foreach (var r in KindRows()) c.Controls.Add(Dimmed(r));
            c.Controls.Add(Dimmed(EveryByte ? "Afterwards: nothing is changed on the copy. It keeps the From disk's own disk IDs and partition table, byte for byte, and nothing is grown or moved."
                    + (to.IsImageTarget ? "" : " The To disk stays hidden from Windows (offline), so Windows does not write to it; TestDisk reads it as it is.") + " The areas that could not be read are listed."
                : to.IsImageTarget ? "Afterwards: the image's partition table is checked and any damaged files are listed. Nothing inside the image is changed: it keeps the From disk's own disk IDs. A new disk ID, a bigger Windows partition and start files come when the image is written to a disk."
                : "Afterwards: a new disk ID (so Windows does not hide the copy), the Windows partition made bigger, start files written, and a list of any damaged files."));
            if (resume is { } rs && !fresh)
            {
                string On(string between) => rs.Made is { } m ? m.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + between + m.ToString("HH:mm", CultureInfo.InvariantCulture) : "an earlier date";
                c.Controls.Add(Plain(rs.Done ? $"You copied these two disks before (started {On(" ")}): {Words.Size(rs.Rescued)} copied, {Words.Size(rs.Bad)} unreadable. The copy will now only finish the last steps. To copy everything again, press Start fresh. Its copy folder: {rs.Folder}"
                    : $"A copy of these two disks was started on {On(" at ")} and is {rs.Pct}% done ({Words.Size(rs.Rescued)} copied, {Words.Size(rs.Bad)} unreadable). It will go on from there. Not the same disks? Press Start fresh. Its copy folder: {rs.Folder}", "warn", Theme.Warn));
            }
            else if (resume is not null) c.Controls.Add(Plain($"Starting fresh: a new folder is used. The old progress stays {(Pc.IsPe ? "on the stick" : "in its own folder")}.", "fresh"));
        }
        var row = ButtonRow(c);
        Put(row, Button("Next: check and confirm", "next", primary: true), () => { AskConfirm(); ShowAll(); }).Enabled = old is not null && to is not null && why.Count == 0;
        if (resume is not null)
        {
            if (fresh) Put(row, Button("Go on from the earlier copy", "back"), () => { fresh = false; ShowAll(); });
            else Put(row, Button("Start fresh", "fresh"), () => { fresh = true; ShowAll(); });
        }
        return c;
    }

    // ---------------------------------------------------------------- confirm

    /// <summary>Goes into the report of an every-byte copy. Never required.</summary>
    private void NotesBox(FlowLayoutPanel c)
    {
        if (EffigiEwf.Is(to!.ImageFormat) || to.ImageFormat == "aff4") { EvidenceBoxes(c); return; }
        if (!EveryByte) return;
        c.Controls.Add(new Row("log", "Notes for the report (case number, who handed in the disk, anything the report should say). Not required.", BandWidth - 28, bold: true));
        var box = new TextBox
        {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Width = Math.Min(620, BandWidth - 54), Height = 64, Margin = new(26, 2, 0, 6), Text = notes,
            BackColor = Theme.SlateDark, ForeColor = Theme.Text, Font = Theme.Ui, BorderStyle = BorderStyle.FixedSingle,
        };
        box.TextChanged += (_, _) => notes = box.Text;
        c.Controls.Add(box);
    }

    /// <summary>The five that are stored inside an E01. None is required.</summary>
    private void EvidenceBoxes(FlowLayoutPanel c)
    {
        ReadExaminer();
        c.Controls.Add(new Row("log", $"Stored inside the {EffigiTools.Word(to!.ImageFormat)} and in its report. None of these is required.", BandWidth - 28, bold: true));
        var width = Math.Min(900, BandWidth - 54);
        var wide = width >= 600;
        var p = new Panel { BackColor = Theme.SlateRise, Margin = new(26, 2, 0, 6) };
        static TextBox Box(string text, int most, Point at) => new() { Text = text, MaxLength = most, Location = at, BackColor = Theme.SlateDark, ForeColor = Theme.Text, Font = Theme.Ui, BorderStyle = BorderStyle.FixedSingle };
        var y = 0;
        void Field(string label, string now, Action<string> set)
        {
            var box = Box(now, 200, new(124, y));
            box.Width = wide ? 220 : Math.Max(120, width - 126);
            box.TextChanged += (_, _) => set(box.Text);
            p.Controls.AddRange(Dim(label, 120, new(0, y + 3)), box);
            y += 28;
        }
        Field("Case number", ewf.Case, s => ewf = ewf with { Case = s });
        Field("Evidence number", ewf.Evidence, s => ewf = ewf with { Evidence = s });
        Field("Examiner", ewf.Examiner, s => ewf = ewf with { Examiner = s });
        Field("Description", ewf.Description, s => ewf = ewf with { Description = s });
        var (left, top) = wide ? (362, 0) : (0, y + 4);
        var many = Box(notes, 1000, new(left + 52, top));
        (many.Multiline, many.AcceptsReturn, many.ScrollBars, many.Size) = (true, true, ScrollBars.Vertical, new(width - left - 54, wide ? y - 4 : 64));
        many.TextChanged += (_, _) => notes = many.Text;
        p.Controls.AddRange(Dim("Notes", 50, new(left, top + 3)), many);
        p.Size = new(width, wide ? y : top + 68);
        c.Controls.Add(p);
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

    private FlowLayoutPanel ConfirmBand()
    {
        var (o, t) = (old!, to!);
        var from = Capital(NameOf(o));
        if (t.IsImageTarget)
        {
            // A new file erases nothing: no code to type.
            var c = NewBand(IsConvert ? "Confirm the convert" : "Confirm the image file", "key", BandWidth);
            var volume = EffigiImages.VolumeOf(t.ImageFile, volumes);
            var where = volume is null ? "" : $" on {volume.Name}, about {Words.Size(Need(volume))}";
            var goingOn = resume is not null && !fresh;
            var other = !EffigiImages.Own.Contains(t.ImageFormat) && !t.DirectTarget;
            c.Controls.Add(Plain((IsConvert ? $"Effigi makes {t.ImageFile}{where}, and then compares it with the source. Nothing else on that volume is changed."
                : goingOn ? other ? $"The copy goes on in the raw working copy {t.Target}, which is then packed into {t.ImageFile} and checked." : $"The copy goes on in {t.ImageFile}."
                : other ? $"The {EffigiTools.Word(t.ImageFormat)} {t.ImageFile} will be made{where.Replace("about", "up to")} while the raw working copy is there too: first a raw working copy, which is made into the {EffigiTools.Word(t.ImageFormat)}, checked and then deleted. Nothing else on that volume is changed." : $"The image file {t.ImageFile} will be made{where}. Nothing else on that volume is changed.")
                + (EveryByte ? " Every byte of the From disk goes into it (for TestDisk), and nothing in it is changed afterwards." : "") + (EffigiEwf.Is(t.ImageFormat) ? $" Compression: {ewf.Compression}; parts of at most: {(ewf.Part == "One file" ? "any size (one file)" : ewf.Part)}." : t.ImageFormat == "aff4" ? $" Compression: {ewf.Compression}." : "") + $" {from} itself is only read.", "info"));
            NotesBox(c);
            var row = ButtonRow(c);
            focusMe = Put(row, Button(IsConvert ? "Convert" : goingOn ? "Go on with the image" : t.ImageFormat is "zst" or "lz4" or "aff4" || EffigiEwf.Is(t.ImageFormat) ? "Make the " + EffigiTools.Word(t.ImageFormat) : t.ImageFormat == "clonezilla" ? "Make the Clonezilla image folder" : "Make the image", "go", primary: true), StartCount);
            Put(row, Button("Back", "back"), ToPick);
            return c;
        }
        var b = NewBand("Confirm the To disk", "key", BandWidth);
        b.Controls.Add(Plain($"Everything on disk {t.Number} ({t.Model}, {Words.Size(t.Size)}, {t.Shown.ShortId}) will be erased and overwritten with {(EveryByte ? "every byte of" : "a copy of")} {NameOf(o)}. This cannot be undone. {from} itself is not changed.", "warn", Theme.Warn));
        NotesBox(b);
        b.Controls.Add(new Row("key", (codeFromSerial ? "Type the last 6 characters of the To disk's serial number: " : "This disk has no usable serial number. Type this code: ") + code, BandWidth - 28, bold: true));
        var r = ButtonRow(b);
        var box = new TextBox { Width = 140, CharacterCasing = CharacterCasing.Upper, MaxLength = 6, BackColor = Theme.SlateDark, ForeColor = Theme.Text, Font = Theme.Mono, BorderStyle = BorderStyle.FixedSingle, Margin = new(0, 7, 8, 4), Text = typed };
        r.Controls.Add(box);
        var go = Put(r, Button("Copy", "go", primary: true), () => { if (typed == code) StartCount(); });
        go.Enabled = typed == code;
        box.TextChanged += (_, _) =>
        {
            typed = box.Text;
            go.Enabled = typed == code;
        };
        Put(r, Button("Back", "back"), ToPick);
        focusMe = box;
        return b;
    }

    private FlowLayoutPanel CountBand()
    {
        var c = NewBand(IsConvert ? "Starting the convert" : "Starting the copy", "clock", BandWidth);
        c.Controls.Add(liveCount = new("clock", " ", BandWidth - 28, bold: true));
        c.Controls.Add(Plain($"{Capital(NameOf(old!))}{(to!.IsImageTarget ? " into " : " onto ")}{NameOf(to)}. Press Stop if this is wrong; nothing has been written yet.", colour: Theme.TextDim));
        Put(ButtonRow(c), Button("Stop", "stop", Theme.Bad, 40), () => { countTimer.Stop(); ToPick(); });
        return c;
    }

    // ---------------------------------------------------------------- copying

    private FlowLayoutPanel CopyBand()
    {
        var c = NewBand(IsConvert ? "Converting" : "Copying", "copy", BandWidth);
        var bar = liveBar = new() { Size = new(Math.Min(620, BandWidth - 54), 12), BackColor = Theme.SlateDark, Margin = new(26, 6, 0, 4) };
        bar.Paint += (_, e) =>
        {
            var w = bar.Width / 5;
            if (part < 0) Make.Fill(e.Graphics, Theme.Amber, tick * (bar.Width / 12) % (bar.Width + w) - w, 0, w, bar.Height);
            else Make.Fill(e.Graphics, Theme.Amber, 0, 0, (int)(bar.Width * Math.Min(1, part)), bar.Height);
        };
        c.Controls.Add(bar);
        c.Controls.Add(liveMain = Plain(" ", "copy"));
        c.Controls.Add(liveAmount = Plain(" ", "disk"));
        c.Controls.Add(liveTime = new("clock", " ", BandWidth - 28, Theme.TextDim, Theme.TextDim));
        const string bars = "The bar on the From side shows the copy: green copied, red unreadable, grey still to do. ";
        c.Controls.Add(Dimmed(IsConvert ? "Effigi reads the source and writes the new file, then reads both to compare them. The source is not changed."
            : to!.IsImageTarget ? bars + "The image file grows as the copy goes on."
            : EveryByte ? bars + "Every byte is read, so this takes longer than a used-space copy. The To disk is hidden from Windows (offline) now and stays so afterwards, so nothing writes to the copy TestDisk is to search."
            : bars + "While copying, the To disk is hidden from Windows (set offline). It comes back when the copy is finished."));
        Put(ButtonRow(c), Button(IsConvert ? "Stop (the half file is deleted)" : "Stop and keep what is copied", "stop", Theme.Bad), StopJob).Enabled = stop is not { IsCancellationRequested: true };
        return c;
    }

    private static string Said(string phase) => phase.Split(' ')[0] switch { "Unpacking" => "unpacked", "Packing" => "packed", "Rebuilding" => "rebuilt", "Writing" => "written", "Making" => "made", "Comparing" => "compared", "Checking" => "read back and checked", _ => "" };

    /// <summary>Only words and bars: nothing is built again.</summary>
    private void SayLive()
    {
        liveCount?.Say($"The {(IsConvert ? "convert" : "copy")} starts in {count} s.");
        if (liveMain is null || status is not { } s) return;
        var p = s.Progress ?? new(0, 0, 0);
        part = p.Domain > 0 ? Math.Clamp(p.Pct, 0, 100) / 100.0 : -1;
        var phase = s.Phase.Length > 0 ? s.Phase : "Getting ready";
        liveMain.Say(phase + (s.Area.Length > 0 ? ": " + s.Area : "") + (p.Domain > 0 ? $"  ({p.Pct}%)" : ""));
        var amount = $"{Words.Size(p.Rescued)} of {Words.Size(p.Domain)} ";
        liveAmount!.Say(p.Domain <= 0 ? IsConvert ? "The convert is starting" : $"Reading what is used on the From disk (once; it is kept {(Pc.IsPe ? "on the stick" : "in the copy folder")})"
            : IsConvert ? amount + (Said(phase) is { Length: > 0 } w ? w : "converted") : Said(phase) is { Length: > 0 } x ? amount + x : phase.StartsWith("Reading the ", StringComparison.Ordinal) ? amount + "read" : amount + $"copied, {Words.Size(p.Bad)} unreadable");
        var quiet = DateTime.Now - lastWord;
        liveTime!.Say("Running for " + Duration(DateTime.Now - jobStart) + (quiet.TotalSeconds > 60 ? $". No word from the copy for {Duration(quiet)}; a slow area on a failing disk can take this long." : ""));
        liveBar!.Invalidate();
    }

    // ---------------------------------------------------------------- the end of a run

    private FlowLayoutPanel EndBand()
    {
        var (title, icon, colour) = step switch
        {
            "quiet" => ("The From disk stopped answering", "snow", Theme.Warn), "stopped" => ("Stopped", "stop", Theme.Text),
            "done" => (IsConvert ? "The convert is ready" : "The copy is ready", "ok", Theme.Good), _ => (IsConvert ? "The convert did not finish" : "The copy did not finish", "bad", Theme.Bad),
        };
        var (c, s) = (NewBand(title, icon, BandWidth), status ?? new());
        if (s.Message.Length > 0) c.Controls.Add(Plain(s.Message, colour: colour));
        if (step == "quiet") c.Controls.Add(Plain("The From disk has stopped answering. Let it rest for a while, plug it in again, then press Go on. What was already copied is kept.", "snow"));
        foreach (var x in s.Steps ?? []) c.Controls.Add(new Row(x.Ok ? "ok" : "bad", $"{x.Step}: {x.Message}", BandWidth - 28, x.Ok ? Theme.Text : Theme.Bad, x.Ok ? Theme.Good : Theme.Bad));
        if (to is { IsImageTarget: true } && step != "failed" && !(IsConvert && step == "stopped")) c.Controls.Add(Plain("Saved as: " + to.ImageFile, "disk"));
        if (s.Folder.Length > 0) c.Controls.Add(new Row("folder", (IsConvert ? "Log folder: " : "Copy folder (progress, log, partition table backups): ") + s.Folder, BandWidth - 28, Theme.TextDim, Theme.TextDim));
        if (step == "done" && NoBackText.Length > 0) c.Controls.Add(Dimmed(NoBackText));
        var row = ButtonRow(c);
        if (step == "done" && BackText.Length > 0) Put(row, Button(BackText, launch.From == "disk-general" ? "back" : "next", primary: true), GoBack);
        if (step is "quiet" or "stopped") Put(row, Button(IsConvert ? "Convert again" : "Go on", "go", primary: true), () => StartJob(goingOn: true));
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
