using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Generalmajor.Engine;
using static Generalmajor.App.EffigiLook;

namespace Generalmajor.App;

/// <summary>Copies a disk to a new disk or an image file. The two columns at the top stay on screen; the one band below them changes.</summary>
internal sealed partial class EffigiForm : ToolForm, IPictures
{
    private sealed record Status(string Phase = "", string Area = "", EffigiProgress? Progress = null, string Message = "", string Folder = "", string Report = "", string EwfReport = "", IReadOnlyList<EffigiStep>? Steps = null);

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly ScrollPage page;
    private readonly RoundButton again = Button("Look again", "refresh");
    private readonly Head fromHead, toHead;
    private readonly Canvas fromList = new() { BackColor = Theme.Slate }, toList = new() { BackColor = Theme.Slate }, arrow = new() { BackColor = Theme.Slate };
    private readonly FlowLayoutPanel band = ScrollPage.CardList(246);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 500 }, countTimer = new() { Interval = 1000 };

    private IReadOnlyList<EffigiDisk> disks = [];
    private IReadOnlyList<EffigiVolume> volumes = [];
    private IReadOnlyList<EffigiImage> images = [];
    private Dictionary<int, string> windowsLines = [];
    private EffigiDisk? old, to;
    private HandOff? hand;
    private bool folded, readOnce;

    /// <summary>pick, confirm, countdown, copying, quiet, stopped, done or failed.</summary>
    private string step = "pick";

    private bool fromImage, toImage, toPathAuto = true, everyByte, verify, fresh, codeFromSerial;
    private EffigiVolume? toVol;
    private string toPath = "", toFormat = "vhd", toSpecial = "", level = "normal", looking = "", code = "", typed = "", notes = "", note = "";
    private EffigiEvidence ewf = new();
    private bool noteBad, examinerRead;
    private EffigiFolder.Info? resume;
    private int count = 10;

    private EffigiJob? job;
    private CancellationTokenSource? stop;
    private Thread? worker;
    private Status? status;
    private DateTime jobStart, lastWord, mapRead;
    private bool closeAsked;
    private IReadOnlyList<EffigiRun> domain = [], copied = [], unread = [];
    private Control? oldBar, focusMe;
    private Process? back;
    private int lastWidth;

    public EffigiForm(Launch launch) : base("Effigi (copy to a new disk)", 1000, 720, "effigi")
    {
        (this.launch, storage) = (launch, launch.Storage);
        (folded, everyByte) = (launch.Disk >= 0, launch.Has("--every-byte"));
        page = new(this);
        var h = Make.Header("Effigi");
        h.Location = new(18, 12);
        var sub = Make.Label("Effigi copies all the partitions from one disk onto another, creating a copy. The From disk is not changed.", dim: true);
        sub.Location = new(20, 46);
        (fromHead, toHead) = (new(this, true), new(this, false));
        arrow.Paint += (_, e) => Arrow(arrow, e.Graphics, IsConvert ? "converts to" : "copies to");
        page.Root.Controls.AddRange(h, sub, again, fromHead, toHead, fromList, toList, arrow, band);
        page.AddFoot((storage.IsTest ? "TEST DISKS: image files, no real disk is touched. " : "")
            + "Effigi is an open-source disk cloning tool. It copies the way GNU ddrescue does, the good parts of a failing disk first, with code of its own. Each copy keeps its progress file, log and partition table backups in "
            + (Root is { Length: > 0 } r && !Pc.IsPe ? r : @"\ianitorpe\copies on the stick") + ".");

        again.Click += (_, _) => { note = ""; ReadDisks(); ShowAll(); };
        timer.Tick += (_, _) => Look();
        countTimer.Tick += (_, _) =>
        {
            if (--count > 0) { SayLive(); return; }
            countTimer.Stop();
            StartJob();
        };
        Resize += (_, _) =>
        {
            if (Math.Abs(page.Root.ClientSize.Width - lastWidth) <= 8) return;
            lastWidth = page.Root.ClientSize.Width;
            ShowAll();
        };
        Load += (_, _) =>
        {
            ReadDisks();
            if (!Pc.IsPe && !storage.IsTest && note.Length == 0) note = Words.Why("outside", "copyto");
            lastWidth = page.Root.ClientSize.Width;
            ShowAll();
        };
    }

    private string Root => EffigiFolder.Root(storage);

    private bool IsConvert => toImage && fromImage && old is { ImageFile.Length: > 0 };

    private bool EveryByteOffered => old is not null && !IsConvert;

    private bool EveryByte => everyByte && EveryByteOffered;

    private static string BadgeOf(string format) => format switch { "clonezilla" => "CZ", "vpc" => "VHD", _ => format.ToUpperInvariant() };

    private static string NameOf(EffigiDisk d) => d.ImageFile.Length > 0 ? "the image file " + Path.GetFileName(d.ImageFile) : $"disk {d.Number} ({d.Model})";

    private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    // ---------------------------------------------------------------- what there is

    private void ReadDisks()
    {
        disks = EffigiDisk.All(storage);
        // Test disks never look at this PC's own volumes.
        volumes = launch.Value("--volumes") is { Length: > 0 } fake ? EffigiImages.FakeVolumes(fake) : storage.IsTest ? [] : Volumes();
        images = EffigiImages.Find(volumes);
        if (toVol is { } v) toVol = volumes.FirstOrDefault(x => x.Letter == v.Letter);
        windowsLines = disks.Select(d => (d.Number, Line: storage.IsTest ? d.Disk.WindowsLine : Pc.WindowsLine(d.Disk))).Where(x => x.Line.Length > 0).ToDictionary(x => x.Number, x => x.Line);
        var first = !readOnce;
        readOnce = true;
        var said = new List<string>();
        if (!fromImage)
        {
            if (first && launch.Disk >= 0)
            {
                // A refused disk is never kept as the From disk: its column stays folded on the greyed card with the reason.
                hand = HandOff.Resolve(disks.Select(d => d.Disk).ToList(), launch.Disk, launch.Key, launch.From, "copyfrom", d => WhyNotFrom(disks.First(x => x.Number == d.Number)));
                (old, folded) = (hand.Chosen is { } c ? disks.First(d => d.Number == c.Number) : null, hand.Fold);
            }
            else if (old is { } was)
            {
                var now = disks.FirstOrDefault(d => d.Number == was.Number);
                old = null;
                if (now is null) said.Add($"Disk {was.Number} (the From disk) is not here any more. Choose the From disk again.");
                else if (now.Disk.Key != was.Disk.Key) said.Add($"Disk {was.Number} is another disk now (a disk was plugged in or out). Choose the From disk again.");
                else if (WhyNotFrom(now) is { Length: > 0 } why) said.Add(Words.Refusal(now.Number, "copyfrom", why));
                else old = now;
            }
        }
        var keep = -1;
        if (first) keep = int.TryParse(launch.Value("--to"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        else if (to is { IsImageTarget: false } was)
        {
            // It is erased: kept only when it is the same disk.
            var now = disks.FirstOrDefault(d => d.Number == was.Number);
            if (now is null) said.Add($"Disk {was.Number} (the To disk) is not here any more. Choose the To disk again.");
            else if (now.Disk.Key != was.Disk.Key) said.Add($"Disk {was.Number} is another disk now (a disk was plugged in or out). Choose the To disk again.");
            else keep = was.Number;
        }
        SetChoices(keep);
        if (said.Count > 0) (note, noteBad) = (string.Join(' ', said), true);
    }

    private IReadOnlyList<EffigiVolume> Volumes() => launch.Value("--volumes") is { Length: > 0 } fake ? EffigiImages.FakeVolumes(fake) : EffigiImages.Volumes(storage.Read(), Stick.Find(storage, storage.Read()));

    private static string WhyNotFrom(EffigiDisk d) => d.Refuse.FirstOrDefault() ?? "";

    /// <summary>Why it cannot be the To disk: the first reason only.</summary>
    private string WhyNotTo(EffigiDisk d)
    {
        if (old is { ImageFile: "" } o && o.Number == d.Number) return "This is the From disk.";
        var why = old is null ? WhyNotFrom(d) : EffigiDisk.NewWhy(old, d).FirstOrDefault() ?? "";
        return why.Length > 0 ? why : InUse.Writing(d.Disk);
    }

    private void SetChoices(int keep)
    {
        to = null;
        // A .vhd, the first choice, cannot hold every disk: no volume could be picked, and so no other kind.
        if (toVol is null && toFormat == "vhd" && old is { } o && (o.Sector != 512 || o.Size > 2040L << 30)) toFormat = "img";
        if (toImage) UpdateToImage();
        else if (disks.FirstOrDefault(d => d.Number == keep) is { } d)
        {
            var why = WhyNotTo(d);
            if (why.Length == 0) to = d;
            else if (why != "This is the From disk.") (note, noteBad) = (Words.Refusal(keep, "copyto", why), true);
        }
        UpdateResume();
    }

    /// <summary>The copy folder of this pair, if there is one: the copy goes on from it.</summary>
    private void UpdateResume()
    {
        (resume, fresh) = (null, false);
        if (old is null || to is null || IsConvert || to.IsImageTarget && !File.Exists(to.Target)) return;
        if (EffigiFolder.Find(Root, old, to, EveryByte) is { Length: > 0 } f) resume = EffigiFolder.About(f);
    }

    /// <summary>The image the copy will make: the path that is proposed, until another is typed.</summary>
    private void UpdateToImage()
    {
        to = null;
        if (old is null || toVol is null) return;
        if (toPath.Length == 0 || toPathAuto) (toPath, toPathAuto) = (Resumable() is { Length: > 0 } left ? left : EffigiImages.PathOn(toVol, old, toFormat), true);
        to = StubAt(toPath);
    }

    /// <summary>The file a stopped copy of this disk left on this volume: the same name again, so that the copy goes on in it.</summary>
    private string Resumable()
    {
        var dir = Path.Combine(toVol!.Root, EffigiImages.Dir);
        if (IsConvert || !Directory.Exists(dir)) return "";
        // Of another kind: its raw working copy. That may be whole, and the file not yet made out of it.
        var direct = EffigiImages.DirectVhdx(old!, toFormat);
        var working = direct || EffigiImages.Own.Contains(toFormat) ? "" : EffigiImages.Working;
        return Directory.GetFiles(dir, $"*.{toFormat}{working}").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).Where(f => direct || new FileInfo(f).Length == old!.Size + (toFormat == "vhd" ? 512 : 0)).Select(f => f[..^working.Length])
            .FirstOrDefault(f => EffigiFolder.Find(Root, old!, EffigiImages.Stub(old!, f), EveryByte) is { Length: > 0 } c && EffigiFolder.About(c) is { } a && (!a.Done || working.Length > 0)) ?? "";
    }

    private EffigiDisk? StubAt(string path)
    {
        if (old is null || path.Length == 0) return null;
        try { return EffigiImages.Stub(old, path); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private long Need(EffigiVolume v) => old is null ? 0 : EffigiImages.Need(old, null, toFormat, v.FileSystem, EveryByte || IsConvert, ewf.Compression == "none").Bytes;

    /// <summary>Why this volume cannot hold the image: the first reason only.</summary>
    private string VolumeWhy(EffigiVolume v)
    {
        var o = old ?? new EffigiDisk { Disk = new() { Number = -9 } };
        return EffigiImages.TargetWhy(o, EffigiImages.PathOn(v, o, toFormat), volumes, Need(v), part: ewf.PartBytes).FirstOrDefault() ?? "";
    }

    /// <summary>Every reason the chosen pair cannot be copied.</summary>
    private List<string> PairWhy()
    {
        if (old is null || to is null) return [];
        var why = old.Refuse.Concat(EffigiDisk.NewWhy(old, to)).ToList();
        if (to.IsImageTarget) why.AddRange(EffigiImages.TargetWhy(old, to.ImageFile, volumes, EffigiImages.VolumeOf(to.ImageFile, volumes) is { } v ? Need(v) : 0, resume is not null && !fresh && !IsConvert, ewf.PartBytes));
        if (!Pc.IsAdmin && (!old.IsFile || !to.IsFile)) why.Add("A disk can only be copied from or to as administrator. Close Effigi, press Restart as administrator in Disk Generalmajor, and open Effigi again.");
        return why.Distinct().ToList();
    }

    // ---------------------------------------------------------------- choosing

    /// <summary>The Disk / Image file switch over a column.</summary>
    private void SetMode(bool isOld, bool image)
    {
        if (step != "pick" || (isOld ? fromImage : toImage) == image) return;
        if (isOld) (fromImage, old) = (image, null); else (toImage, to) = (image, null);
        note = "";
        SetChoices(-1);
        ShowAll();
    }

    private void Pick(EffigiDisk d, bool isOld)
    {
        if (step != "pick") return;
        if (noteBad) note = "";
        if (isOld)
        {
            var keep = to is { IsImageTarget: false } t && t.Number != d.Number ? t.Number : -1;
            old = d;
            SetChoices(keep);
        }
        else
        {
            to = d;
            UpdateResume();
        }
        ShowAll();
    }

    private async void PickImage(string path)
    {
        if (step != "pick") return;
        // One that does not say how big its disk is must be read through.
        (old, to, resume, looking, note, noteBad) = (null, toImage ? null : to, null, path, $"Looking at {Path.GetFileName(path)} ...", false);
        ShowAll();
        var (found, why) = await Task.Run(() => EffigiImages.Source(path));
        if (IsDisposed || step != "pick" || looking != path || !fromImage) return;
        var keep = to is { IsImageTarget: false } t ? t.Number : -1;
        (old, looking) = (found, "");
        (note, noteBad) = (old is null ? $"{Path.GetFileName(path)}: {why}" : "", old is null);
        SetChoices(keep);
        ShowAll();
    }

    private const string Endings = "*.vhdx;*.vhd;*.img;*.001;*.qcow2;*.vmdk;*.vdi;*.hdd;*.hds;*.dmg;*.ova;*.simg;*.e01;*.ex01;*.aff4;*.gz;*.xz;*.zst;*.lz4;*.bz2;*.qed;*.qcow;*.bochs;*.cloop;*.raw;*.dd;*.bin;*.iso";

    private void PickOtherImage()
    {
        using var d = new OpenFileDialog { Title = "Effigi: the image file to copy from", Filter = $"Disk images|{Endings}|All files (*.*)|*.*" };
        if (d.ShowDialog(this) == DialogResult.OK) PickImage(d.FileName);
    }

    private void PickImageFolder()
    {
        using var d = new FolderBrowserDialog { Description = "Effigi: the Clonezilla image folder to copy from", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) == DialogResult.OK) PickImage(d.SelectedPath);
    }

    private void PickVolume(EffigiVolume v)
    {
        if (step != "pick") return;
        (toVol, toPathAuto) = (v, true);
        UpdateToImage();
        UpdateResume();
        ShowAll();
    }

    private void SetFormat(string format)
    {
        // Two of them are another kind made in one special way.
        var (kind, special) = format switch { "azure" => ("vhd", format), "esxi" => ("vmdk", format), _ => (format, "") };
        if (step != "pick" || (toFormat, toSpecial) == (kind, special)) return;
        (toFormat, toSpecial) = (kind, special);
        if (toPath.Length > 0) toPath = EffigiImages.As(toPath, kind);
        UpdateToImage();
        UpdateResume();
        ShowAll();
    }

    /// <summary>Typed in the path box: the band follows at once, the volume cards when the box is left.</summary>
    private void SetPath(string path)
    {
        (toPath, toPathAuto) = (path.Trim(), false);
        if (EffigiImages.FormatOf(toPath) is var f && f != toFormat && EffigiImages.Made.Contains(f) && EffigiImages.Needs(f).Length == 0) (toFormat, toSpecial) = (f, "");
        to = StubAt(toPath);
        UpdateResume();
        ShowBand();
    }

    private void SetEveryByte(bool on)
    {
        everyByte = on;
        if (toImage) UpdateToImage();
        UpdateResume();
        ShowAll();
    }

    /// <summary>The last six characters of a real serial number, else a code made up and shown.</summary>
    private void AskConfirm()
    {
        var s = new string(to!.Serial.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        codeFromSerial = Words.SerialOk(to.Serial);
        code = codeFromSerial ? s[^6..] : new(Random.Shared.GetItems<char>("ACDEFHJKLMNPRTUVWXY3479", 6));
        (typed, step) = ("", "confirm");
    }

    // ---------------------------------------------------------------- the two columns

    /// <summary>The heading over a column: its colour, what happens to what is in it, and the Disk / Image file switch.</summary>
    private sealed class Head : Panel
    {
        private readonly EffigiForm form;
        private readonly bool isOld;
        private readonly Label title = Make.Label("", heading: true), dim = Make.Label("", dim: true);
        private readonly Choice disk = new("Disk", 24), image = new("Image file", 24);
        private readonly FlowLayoutPanel both = new() { WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Slate, Margin = Padding.Empty };

        public Head(EffigiForm form, bool isOld)
        {
            (this.form, this.isOld, Height, BackColor) = (form, isOld, 26, Theme.Slate);
            (title.ForeColor, title.Location) = (Accent(isOld), new(12, 2));
            both.Controls.AddRange(disk, image);
            Controls.AddRange(title, dim, both);
            disk.Click += (_, _) => form.SetMode(isOld, false);
            image.Click += (_, _) => form.SetMode(isOld, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Make.Fill(e.Graphics, Accent(isOld), 0, 4, 4, 18);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            dim.Location = new(title.Right + 8, 6);
            both.Location = new(Width - both.Width - 2, 1);
            // The dim words give way to the switch when the column is narrow.
            dim.Visible = title.Right + 8 + dim.PreferredWidth < both.Left - 6;
        }

        public void Say()
        {
            var img = isOld ? form.fromImage : form.toImage;
            var live = form.step == "pick";
            title.Text = (isOld ? "From " : "To ") + (img ? "image file" : "disk");
            dim.Text = isOld ? "only read, never changed" : img ? "a new file; nothing else on the volume changes" : "everything on it will be erased";
            disk.Show(!img, live || !img, Accent(isOld));
            image.Show(img, live || img, Accent(isOld));
            PerformLayout();
        }
    }

    private int BandWidth => Math.Max(420, page.Root.ClientSize.Width - 40);

    private void ShowAll()
    {
        if (IsDisposed) return;
        ShowLists();
        again.Enabled = step == "pick";
        ShowBand();
        focusMe?.Focus();
        focusMe = null;
    }

    /// <summary>While picking, every disk shows; from the confirm step on only the two chosen ones, so that the copy's bar is easy to follow.</summary>
    private void ShowLists()
    {
        oldBar = null;
        var at = -page.Root.AutoScrollPosition.Y;
        page.Root.AutoScrollPosition = Point.Empty;
        again.Location = new(page.Root.ClientSize.Width - again.Width - 18, 14);
        var live = step == "pick";
        // The arrow and its gap only when just the two chosen ones show.
        var gap = live ? 14 : 76;
        const int top = 80;
        var width = (int)Math.Round((page.Root.ClientSize.Width - 36 - gap) / 2.0);
        var bottom = top + 32;
        foreach (var isOld in new[] { true, false })
        {
            var (head, list, x) = isOld ? (fromHead, fromList, 18) : (toHead, toList, 18 + width + gap);
            (head.Location, head.Width) = (new(x, top), width);
            head.Say();
            list.SuspendLayout();
            Make.Clear(list.Controls);
            var y = live && (isOld ? fromImage : toImage) ? ImageColumn(list, isOld, width) : DiskColumn(list, isOld, width, live);
            (list.Location, list.Size) = (new(x, top + 32), new(width, Math.Max(1, y)));
            list.ResumeLayout();
            bottom = Math.Max(bottom, top + 32 + y);
        }
        (arrow.Location, arrow.Size, arrow.Visible) = (new(18 + width + 4, top), new(gap - 8, Math.Max(80, bottom - top)), !live);
        arrow.Invalidate();
        band.Location = new(18, bottom + 6);
        if (at > 0) page.Root.AutoScrollPosition = new(0, at);
    }

    private int DiskColumn(Panel list, bool isOld, int width, bool live)
    {
        // Folded on a disk that is not the one the sender meant: its card is greyed with that reason.
        var changed = folded && hand is { State: "changed" } ? hand.Asked : -1;
        var mine = isOld ? old : to;
        var items = live ? disks.Select(d => (d.Disk, Why: !isOld ? WhyNotTo(d) : d.Number == changed ? hand!.Why : WhyNotFrom(d))).ToList() : mine is null ? [] : [(mine.Disk, Why: "")];
        var busy = items.Where(i => i.Why.StartsWith("In use:", StringComparison.Ordinal)).Select(i => i.Disk.Number).ToList();
        var busyText = busy.Count == 0 ? "" : busy.Count == 1 ? $"disk {busy[0]} is in use" : $"disks {string.Join(", ", busy[..^1])} and {busy[^1]} are in use";
        var empty = isOld ? items.Any(i => i.Why.Length > 0) ? "No disk can be copied from." : "No disk found. Plug one in and press Look again."
            : busyText.Length > 0 ? $"No disk is free to copy to now: {busyText} (see below). Wait, or plug in another disk and press Look again."
            : disks.Count <= 1 ? "Only one disk was found. Plug in the disk to copy to, then press Look again." : "No disk left to copy to. Plug one in and press Look again.";
        var picks = isOld && live && !fromImage;
        var fold = picks && folded && hand is { Fold: true };
        var says = picks && hand is { Line.Length: > 0 } h && (fold || h.Bad && old is null);
        return DiskList.Add(list, width, items, (d, why) => Card(mine is { } m && !live ? m : disks.First(x => x.Number == d.Number), isOld, why, width, live), empty: empty, fold: fold ? hand!.Asked : -1,
            unfold: () => { folded = false; ShowAll(); }, line: says ? hand!.Line : "", lineBad: says && hand!.Bad);
    }

    private DiskCard Card(EffigiDisk d, bool isOld, string why, int width, bool live)
    {
        var chosen = (isOld ? old : to) is { } m && m.Number == d.Number && m.ImageFile == d.ImageFile;
        var off = why.Length > 0;
        var o = new CardOptions { Why = why, Chosen = chosen, Accent = Accent(isOld), PartText = EffigiDisk.PartText, Click = live ? () => Pick(d, isOld) : null };
        var (lines, warn, danger) = (new List<string>(), new List<string>(), new List<string>());
        if (d.ImageFile.Length > 0)
        {
            o.Badge = BadgeOf(d.ImageFormat);
            o.KindLine = d.ImageFormat == "clonezilla" ? "Image folder, Clonezilla (experimental support)"
                : "Image file, " + (d.ImageFormat == "img" ? "raw (.img)" : d.ImageFormat is "vhd" or "vpc" or "vhdx" ? BadgeOf(d.ImageFormat) + " (opens in Windows)" : EffigiImages.Text(d.ImageFormat));
            o.Title = $"{Path.GetFileName(d.ImageFile)}   {Words.Size(d.Size)}";
            o.IdLine = false;
            lines.Add("In " + Path.GetDirectoryName(d.ImageFile));
            if (d.ImageFormat == "clonezilla" && !d.IsImageTarget) lines.Add("Partclone images of one disk. Experimental support: not yet tried on a real Clonezilla image.");
            // What is written inside it.
            if (!d.IsImageTarget && EffigiEwf.Is(d.ImageFormat) && EffigiEwf.Read(d.ImageFile).Inside is { } x)
            {
                var said = new[] { ("case number ", x.Case), ("evidence number ", x.Evidence), ("examiner ", x.Examiner) }.Where(s => s.Item2.Length > 0).Select(s => s.Item1 + s.Item2).ToList();
                lines.Add(said.Count > 0 ? $"Inside: {string.Join(", ", said)}." : "Inside: no case number, evidence number or examiner.");
                lines.Add(x.Md5.Length > 0 ? "MD5 stored inside: " + x.Md5 : "No MD5 is stored inside.");
            }
            var running = step is not ("pick" or "confirm" or "countdown");
            lines.Add(!d.IsImageTarget ? $"A disk of {Words.Size(d.Size)}, {d.Sector}-byte sectors" + (d.Parts.Count > 0 ? ", " + d.Shown.ShortId : "")
                : !IsConvert && !d.DirectTarget && !EffigiImages.Own.Contains(d.ImageFormat) ? running ? "The copy goes into a raw working copy first, which is then packed into this file and checked."
                    : File.Exists(d.Target) ? "The raw working copy a stopped copy left is there: the copy goes on in it, then it is packed into this file." : "A new file, made from a raw working copy when the copy is done."
                : IsConvert ? running ? "The convert is written into this file." : "A new file, made when the convert starts."
                : running ? "The copy is written into this file." : File.Exists(d.ImageFile) ? "The file a stopped copy left: the copy goes on in it." : "A new file, made when the copy starts.");
        }
        else if (!off)
        {
            var n = d.Parts.Count;
            if (d.TableNote.Length > 0) lines.Add(d.TableNote);
            else if (!isOld && step == "done" && chosen) lines.Add(n == 0 ? "Its partitions could not be read yet. Press Pick other disks, then Look again." : "It now holds the copy: " + (n == 1 ? "1 partition." : n + " partitions."));
            else if (!isOld && n > 0) lines.Add(n == 1 ? "It holds 1 partition now; the copy replaces it." : $"It holds {n} partitions now; the copy replaces them.");
        }
        if (isOld && d.ImageFile.Length == 0 && step == "pick")
        {
            // Only read, so another tool on it is a warning; a wipe is said in red.
            if (InUse.Reading(d.Disk, "copy") is { Text.Length: > 0 } use) (use.Wipe ? danger : warn).Add(use.Text);
            if (chosen && !off) warn.Add(EffigiJob.HiddenText(d));
        }
        if (!isOld && d.ImageFile.Length == 0 && windowsLines.TryGetValue(d.Number, out var w)) o.WindowsLine = w;
        (o.Lines, o.Warn, o.Danger) = (lines, warn, danger);
        if (isOld && chosen) o.StripPaint = (c, g) => CopyStrip(c, g, d.Size, domain, copied, unread);
        var card = new DiskCard(d.Shown, width, o);
        if (isOld && chosen) oldBar = card.Strip;
        return card;
    }

    /// <summary>A column on Image file, while picking. From: the images found. To: the volumes, and under the chosen one the file.</summary>
    private int ImageColumn(Panel list, bool isOld, int width)
    {
        var y = 0;
        void Add(Control c, int x = 0)
        {
            c.Location = new(x, y);
            list.Controls.Add(c);
            y += c.Height + 8;
        }
        void Off(IReadOnlyList<string> lines)
        {
            if (lines.Count > 0) Add(Dim("Cannot be used:\r\n" + string.Join("\r\n", lines), width - 8, Point.Empty));
        }
        if (isOld)
        {
            foreach (var i in images.Where(i => i.Why.Length == 0))
                Add(SmallCard(BadgeOf(i.Format), i.Name, $"{i.Volume.Name}, {(i.DiskSize > 0 ? "a disk of " + Words.Size(i.DiskSize) : "which does not say how big its disk is")}, the file takes {Words.Size(i.FileSize)}", true, i.Path.Equals(old?.ImageFile, StringComparison.OrdinalIgnoreCase), width, () => PickImage(i.Path)));
            if (old is { ImageFile.Length: > 0 } o && !images.Any(i => i.Path.Equals(o.ImageFile, StringComparison.OrdinalIgnoreCase)))
                Add(SmallCard(BadgeOf(o.ImageFormat), Path.GetFileNameWithoutExtension(o.ImageFile), $"In {Path.GetDirectoryName(o.ImageFile)}, a disk of {Words.Size(o.Size)}", true, true, width, () => PickImage(o.ImageFile)));
            if (images.Count == 0 && old is null) Add(Dim($"No image found in \\{EffigiImages.Dir}\\ on any volume. Press Other file to pick one somewhere else.", width, Point.Empty));
            var other = Button("Other file ...", "folder");
            other.Click += (_, _) => PickOtherImage();
            Add(other);
            var folder = Button("Clonezilla folder ...", "folder");
            folder.Enabled = EffigiImages.Missing("clonezilla").Length == 0;
            folder.Click += (_, _) => PickImageFolder();
            Add(folder);
            if (!folder.Enabled) Add(Dim(EffigiImages.Missing("clonezilla"), width - 8, Point.Empty), 4);
            Off(images.Where(i => i.Why.Length > 0).Select(i => $"{i.Name}: {i.Why}").ToList());
            return y;
        }
        var off = new List<string>();
        foreach (var v in volumes)
        {
            var (why, chosen) = (VolumeWhy(v), toVol?.Letter == v.Letter);
            if (why.Length > 0 && !chosen) { off.Add($"{v.Name}: {why}"); continue; }
            Add(SmallCard(v.FileSystem, v.Name, $"{Words.Size(v.Free)} free of {Words.Size(v.Size)}" + (v.IsStick ? ", on the IanitorPE stick" : "") + (why.Length > 0 ? "\r\n" + why : ""), false, chosen, width, () => PickVolume(v)));
            if (chosen) y = FileBox(list, y, width, v);
        }
        if (volumes.Count == 0) Add(Dim("No volume with a drive letter was found. Plug in a disk with room for the image, then press Look again.", width, Point.Empty));
        Off(off);
        return y;
    }

    /// <summary>The file's path, its kind, and the room it takes.</summary>
    private int FileBox(Panel list, int y, int width, EffigiVolume v)
    {
        Control Put(Control c)
        {
            list.Controls.Add(c);
            return c;
        }
        y = Put(Dim("Image file (you can change the folder and the name):", width, new(4, y))).Bottom + 3;
        var box = new TextBox { Width = width - 8, Location = new(4, y), BackColor = Theme.SlateDark, ForeColor = Theme.Text, Font = Theme.Ui, BorderStyle = BorderStyle.FixedSingle, Text = toPath };
        box.TextChanged += (_, _) => { if (box.Focused) SetPath(box.Text); };
        box.Leave += (_, _) =>
        {
            if (EffigiImages.VolumeOf(toPath, volumes) is not { } now || now.Letter == toVol?.Letter) return;
            toVol = now;
            BeginInvoke(ShowAll);
        };
        y = Put(box).Bottom + 6;
        var (x, shown) = (4, EffigiImages.Made.AsEnumerable());
        static string Needs(string f) => EffigiImages.Needs(f switch { "azure" => "vhd", "esxi" => "vmdk", _ => f });
        if (IsConvert) shown = shown.SelectMany(f => f switch { "vhd" => new[] { f, "azure" }, "vmdk" => [f, "esxi"], _ => [f] });
        var formats = shown.ToList();
        foreach (var f in formats)
        {
            var b = new Choice(f switch { "azure" => "VHD fixed for Azure: not tried on Azure", "esxi" => "vmdk for ESXi (streamOptimized): not tried on ESXi", "hdd" => "Parallels .hdd: not tried in Parallels", _ => EffigiImages.Text(f) }, 28);
            if (x + b.Width > width && x > 4) (x, y) = (4, y + 34);
            b.Location = new(x, y);
            x += b.Width + 6;
            b.Show(toSpecial.Length > 0 ? toSpecial == f : toFormat == f, Needs(f).Length == 0, Teal);
            b.Click += (_, _) => SetFormat(f);
            list.Controls.Add(b);
        }
        y += 34;
        if (formats.Select(Needs).Where(n => n.Length > 0).Distinct().ToList() is { Count: > 0 } needs)
            y = Put(Dim($"Effigi cannot make the grey ones yet: {(needs.Count == 1 ? "that needs a program that is" : "those need programs that are")} not here ({string.Join(", ", needs)}).", width - 8, new(4, y))).Bottom + 6;
        void Choose(string label, IEnumerable<(string Value, string Text)> all, string now, Action<string> set)
        {
            x = Math.Max(118, Put(Dim(label, width, new(4, y + 5))).Right + 6);
            foreach (var (value, text) in all)
            {
                var b = new Choice(text, 28);
                if (x + b.Width > width && x > 118) (x, y) = (118, y + 34);
                b.Location = new(x, y);
                x += b.Width + 6;
                b.Show(value == now, true, Teal);
                b.Click += (_, _) =>
                {
                    set(value);
                    ShowAll();
                };
                list.Controls.Add(b);
            }
            y += 34;
        }
        if (toFormat is "zst" or "lz4" or "clonezilla") Choose("Compression:", [("fast", "Fast"), ("normal", "Normal"), ("best", "Smallest (slow)")], level, l => level = l);
        if (EffigiEwf.Is(toFormat) || toFormat == "aff4")
        {
            Choose("Compression:", [("none", "None"), ("fast", "Fast"), ("best", "Best")], ewf.Compression, c => ewf = ewf with { Compression = c });
            if (EffigiEwf.Is(toFormat)) Choose("Parts of at most:", EffigiEvidence.Sizes.Select(s => (s.Name, s.Name)), ewf.Part, p => ewf = ewf with { Part = p });
        }
        if (toFormat == "ex01")
        {
            var warn = Dim("Ex01 is experimental: the program that writes it (libewf) calls its Ex01 writing work in progress. Use E01 unless Ex01 is asked for.", width - 8, new(4, y));
            warn.ForeColor = Theme.Warn;
            y = Put(warn).Bottom + 6;
        }
        var made = toFormat is "clonezilla" or "e01" or "ex01" or "aff4" or "lz4" ? EffigiTools.Word(toFormat) : $".{toFormat} file";
        var directVhdx = old is not null && EffigiImages.DirectVhdx(old, toFormat);
        var raw = old is null ? 0 : EffigiImages.Need(old, null, "img", v.FileSystem, EveryByte).Bytes;
        var need = $"Needs {(EffigiImages.Own.Contains(toFormat) || directVhdx ? "about" : "up to")} {Words.Size(Need(v))} on {v.Name} ({Words.Size(v.Free)} free)";
        y = Put(Dim(old is null ? "Pick the From disk first: the room the image needs is then shown here."
            : !EffigiImages.Own.Contains(toFormat) && !directVhdx ? need + (IsConvert ? $": the {made} itself. It usually takes less." : $": the raw working copy ({Words.Size(raw)}) and the {made} made from it. The working copy is deleted once the {made} is checked.")
            : IsConvert ? need + "." : need + ". The copy checks it again once it has read what is used.", width - 8, new(4, y))).Bottom;
        return y + 8;
    }

    // ---------------------------------------------------------------- the copy

    private void StartJob(bool goingOn = false)
    {
        if (old is null || to is null) return;
        if (Root.Length == 0)
        {
            (note, noteBad, step) = (EffigiJob.MissingRoot("copy"), true, "pick");
            ShowAll();
            return;
        }
        var request = new EffigiRequest
        {
            Old = old, New = to.IsImageTarget ? null : to, NewImage = to.IsImageTarget ? to.ImageFile : "", Root = Root, EveryByte = EveryByte, Fresh = fresh, GoingOn = goingOn, Verify = verify && (EveryByte || EffigiJob.ReadsBack(to)),
            Notes = EveryByte || EffigiEwf.Is(to.ImageFormat) || to.ImageFormat == "aff4" ? notes : "", Ewf = ewf, Volumes = Volumes, Level = level, Esxi = toSpecial == "esxi",
        };
        if (EffigiEwf.Is(to.ImageFormat) || to.ImageFormat == "aff4") SaveExaminer();
        (stop, job) = (new(), new(storage, request));
        (status, note, domain, copied, unread) = (new(), "", [], [], []);
        (jobStart, lastWord, mapRead, fresh, step) = (DateTime.Now, DateTime.Now, DateTime.MinValue, false, "copying");
        var (j, token) = (job, stop.Token);
        // It is waited for when the window closes: the From disk must get its setting back.
        worker = new(() => j.Run(token)) { Name = "Effigi" };
        worker.Start();
        timer.Start();
        ShowAll();
    }

    /// <summary>The examiner's name, kept for the next time.</summary>
    private string ExaminerFile => Root.Length > 0 ? Path.Combine(Root, "effigi-examiner.txt") : "";

    private void ReadExaminer()
    {
        if (examinerRead) return;
        examinerRead = true;
        try { if (ewf.Examiner.Length == 0 && File.Exists(ExaminerFile)) ewf = ewf with { Examiner = (File.ReadLines(ExaminerFile).FirstOrDefault() ?? "").Trim() }; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void SaveExaminer()
    {
        // It only has to be typed again when that cannot be written.
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(ExaminerFile, ewf.Examiner.Trim());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void StopJob()
    {
        stop?.Cancel();
        (note, noteBad) = (IsConvert ? "Stopping the convert. The half file will be deleted." : "Stopping the copy. What is already copied is kept.", false);
        ShowBand();
    }

    private static Status StatusOf(EffigiJob j) => new(j.Phase, j.Area, j.Progress, j.Message, j.Folder, j.ReportFile, j.EwfReportFile, j.Steps);

    private void Look()
    {
        if (job is not { } j) return;
        var gone = worker is { IsAlive: false };
        var now = StatusOf(j);
        if (now.Phase != status?.Phase || now.Progress != status.Progress) lastWord = DateTime.Now;
        status = now;
        ReadMap(j, gone);
        if (!gone) { tick++; SayLive(); return; }
        timer.Stop();
        step = j.State is "done" or "failed" or "stopped" or "quiet" ? j.State : "failed";
        (job, worker, note) = (null, null, "");
        // Its card shows the copy's partitions now.
        if (step == "done" && to is { IsImageTarget: false } t) to = EffigiDisk.All(storage).FirstOrDefault(d => d.Number == t.Number) ?? t;
        if (closeAsked) { Close(); return; }
        ShowAll();
    }

    /// <summary>For the From disk's bar, at most once a second.</summary>
    private void ReadMap(EffigiJob j, bool now)
    {
        if (j.Plan is not { } p || j.Map is not { } m || !now && (DateTime.Now - mapRead).TotalSeconds < 1) return;
        (mapRead, domain, copied, unread) = (DateTime.Now, p.Domain, m.Runs("+"), m.Runs("-/*"));
        oldBar?.Invalidate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        countTimer.Stop();
        if (worker is { IsAlive: true } w)
        {
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                stop?.Cancel();
                w.Join(TimeSpan.FromSeconds(15));
            }
            else
            {
                e.Cancel = true;
                if (!closeAsked && MessageBox.Show(this, IsConvert ? "A convert is running. Stop it and close the window?\r\n\r\nThe half file is deleted. The source file is not changed."
                    : "A copy is running. Stop it and close the window?\r\n\r\nWhat is already copied is kept, but the copy cannot be used yet. To go on, open Effigi again and choose the same From and To.", "Effigi", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    closeAsked = true;
                    StopJob();
                }
            }
        }
        base.OnFormClosing(e);
    }

    // ---------------------------------------------------------------- back to the tool that sent the disk here

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    private string BackText
    {
        get
        {
            var t = launch.From switch { "disk-general" => "Back to Disk Generalmajor", "unformat" => "Recover files from the copy", "testdisk" => "Find lost partitions on the copy", _ => "" };
            return to is null || launch.From != "disk-general" && to.IsImageTarget ? "" : t;
        }
    }

    /// <summary>Why there is no button back, when the copy went into an image file for a tool that works on disks.</summary>
    private string NoBackText => launch.From is "testdisk" or "unformat" && to is { IsImageTarget: true } t
        ? $"To go on, open the image file in {Words.Tool(launch.From)} yourself." + (t.ImageFormat == "img" ? "" : " It opens .img files: convert this one to .img in Effigi first.") : "";

    private void GoBack()
    {
        var (name, disk) = (Words.Tool(launch.From), to is { IsImageTarget: false } t ? t.Number : -1);
        void Say(string text, bool bad = false)
        {
            (note, noteBad) = (text, bad);
            ShowBand();
        }
        if (storage.IsTest) { Say($"Test disks: {name} is not opened (it would get disk {disk})."); return; }
        var title = launch.From switch { "unformat" => "Salvage", "testdisk" => "TestDisk-I", _ => "Disk Generalmajor" };
        using var me = Process.GetCurrentProcess();
        var open = Process.GetProcessesByName(me.ProcessName).FirstOrDefault(p => p.Id != Environment.ProcessId && p.MainWindowTitle.StartsWith(title, StringComparison.Ordinal));
        if (open is not null)
        {
            if (launch.From == "disk-general" || back is { HasExited: false } b && b.Id == open.Id)
            {
                Say(SetForegroundWindow(open.MainWindowHandle) ? $"{name} is in front again. Effigi stays open here with its report." : $"{name} is still open behind this window. Effigi stays open here with its report.");
                return;
            }
            // Never a second one beside it, on the failing original.
            var on = old is { ImageFile: "" } o ? " on disk " + o.Number : "";
            if (MessageBox.Show(this, $"{name} is still open{on}. Close it and open it on the copy{(disk >= 0 ? $" (disk {disk})" : "")}?", "Effigi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                SetForegroundWindow(open.MainWindowHandle);
                Say($"{name} is still open on the original disk. Choose disk {disk}, the copy, there, or close it and press the button again.", true);
                return;
            }
            open.CloseMainWindow();
            if (!open.WaitForExit(15000)) { Say($"{name} did not close (it may still be working). Finish or stop there and close it, then press the button again.", true); return; }
        }
        try
        {
            string[] args = disk >= 0 ? ["--tool", launch.From, "--disk", disk.ToString(CultureInfo.InvariantCulture), "--key", to!.Disk.KeyArg, "--from", "effigi"] : ["--tool", launch.From];
            back = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
            Say($"{name} is open" + (disk >= 0 ? $" with disk {disk}, the copy, chosen." : "."));
        }
        catch (System.ComponentModel.Win32Exception e) { Say($"{name} did not start: {e.Message}", true); }
    }

    private void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo("notepad.exe", [path]) { UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception e)
        {
            (note, noteBad) = ($"Could not open {path}: {e.Message}", true);
            ShowBand();
        }
    }
}
