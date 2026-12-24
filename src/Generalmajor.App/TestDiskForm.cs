using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>TestDisk-I: find lost partitions and write them back, or mend a broken boot sector.</summary>
internal sealed class TestDiskForm : ToolForm, IPictures, ITdAsk
{
    private const string Title = "TestDisk-I";

    private const string Credit = "Engine: TestDisk by Christophe Grenier (GPL 2), upstream code of 15 Nov 2026 (git 02941e1), built by Ianitor with some additional code patches: a GPT search fix and aids for this window "
        + "(their source is with each release on GitHub). The window is Ianitor's own.";

    private readonly IStorage storage;
    private readonly TdSession td;
    private readonly ScrollPage page;
    private readonly FlowLayoutPanel list = ScrollPage.CardList(120);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    private Label? progressText;
    private Panel? progressBar;
    private Process? effigi;
    private int lastWidth;

    public TestDiskForm(Launch launch) : base(Title, 820, 760, "testdisk")
    {
        storage = launch.Storage;
        // A picture may name a stand-in; it can only ever be given pretend disks' image files.
        var exe = storage.IsTest && launch.Value("--testdisk") is { Length: > 0 } t ? t : TdRun.Find();
        td = new(storage, this, exe, Path.Combine(Pc.IsPe ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath(), "ianitor-testdisk"), Pc.IsPe);

        page = new(this);
        var root = page.Root;
        var header = Make.Header("TestDisk");
        header.Location = new(18, 12);
        var mark = new Label { Text = "i", AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Amber, Font = new(Theme.Head.FontFamily, Math.Max(8, Theme.Head.Size * 0.55f), FontStyle.Bold) };
        var sub = Make.Label("Find lost partitions and write them back, or mend a broken boot sector. Nothing is written until you confirm it.", dim: true);
        sub.Location = new(20, 46);
        var again = Button("Look again", "refresh");
        again.Location = new(20, 74);
        var image = Button("Open an image file...", "image");
        image.Location = new(again.Right + 4, 74);
        root.Controls.AddRange(header, mark, sub, again, image, list);
        void Mark() => mark.Location = new(header.Right - 2, 10);
        Mark();
        header.SizeChanged += (_, _) => Mark();
        Foot();

        again.Click += (_, _) => { if (td.Busy) return; td.Look(); ShowView(); };
        image.Click += (_, _) => OpenImage();
        timer.Tick += (_, _) => Look();
        Resize += (_, _) =>
        {
            var w = root.ClientSize.Width;
            if (Math.Abs(w - lastWidth) <= 8) return;
            lastWidth = w;
            ShowView();
        };
        FormClosing += (_, e) => e.Cancel = !MayClose();
        FormClosed += (_, _) => timer.Dispose();

        td.Look(launch.Disk, launch.Key, launch.From);
        ShowView();
        timer.Start();
    }

    private void Foot()
    {
        page.AddFoot(Credit);
        var (foot, credit) = (page.Foot, (Label)page.Foot.Controls[0]);
        var full = Button("Open the full TestDisk", "console");
        full.Click += (_, _) => OpenFull();
        foot.Controls.Add(full);
        void Fit()
        {
            var x = 22 + full.Width + 14;
            var w = Math.Max(200, foot.ClientSize.Width - x - 160);
            credit.AutoSize = false;
            credit.Size = new(w, Make.HeightAt(credit, w));
            foot.Height = Math.Max(56, credit.Height + 20);
            full.Location = new(22, (foot.ClientSize.Height - full.Height) / 2);
            credit.Location = new(x, (foot.ClientSize.Height - credit.Height) / 2);
        }
        Fit();
        foot.Resize += (_, _) => Fit();
    }

    // ---------------------------------------------------------------- what runs

    private void Look()
    {
        timer.Stop();
        try
        {
            if (td.Tick()) ShowView();
            else if (td.Run is not null && progressText is not null)
            {
                var p = td.Run.Progress;
                progressText.Text = td.BusyText(p);
                if (progressBar is { } b && p is not null) b.Width = b.Parent!.Width * Math.Min(100, p.Percent) / 100;
            }
        }
        finally { if (!IsDisposed) timer.Start(); }
    }

    /// <summary>After the click: the view is built anew, with the clicked button in it.</summary>
    private void Then(Action act)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            act();
            ShowView();
        });
    }

    private bool MayClose()
    {
        if (!td.Busy) return true;
        if (OffScreen) { td.Close(); return true; }
        if (td.Writing)
        {
            MessageBox.Show(this, "TestDisk is writing to the disk. Wait until it has finished, then close.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (MessageBox.Show(this, "A search is running. Stop it and close?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        // The answer took time: it may have gone on to a write.
        if (td.Writing) return false;
        td.Close();
        return true;
    }

    private void OpenImage()
    {
        if (td.Busy) return;
        using var d = new OpenFileDialog { Filter = "Disk images (*.img;*.dd;*.raw;*.bin;*.001)|*.img;*.dd;*.raw;*.bin;*.001|All files (*.*)|*.*", Title = "An image (a sector-by-sector copy) of the disk" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        td.OpenImage(d.FileName);
        ShowView();
    }

    private void OpenFull()
    {
        if (td.Exe.Length == 0) td.Say("TestDisk is not on this PC.", true);
        else if (storage.IsTest) td.Say("Test mode: the full TestDisk is not opened.");
        // It can write any disk.
        else if (!Pc.IsPe) td.Say("The full TestDisk can write to any disk, so it opens only in IanitorPE.", true);
        else
        {
            var logs = Path.Combine(td.Work, "full");
            try
            {
                TdConsole.Start(td.Exe, Title, logs);
                td.Say($"The full TestDisk is open in its own window. Its log goes to {logs}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { td.Say("The full TestDisk could not be opened: " + e.Message, true); }
        }
        ShowView();
    }

    private void OpenEffigi()
    {
        if (td.Cur is not { } d) return;
        string[] args = ["--tool", "effigi", "--disk", $"{d.Number}", "--key", d.KeyArg, "--from", "testdisk"];
        if (storage.IsTest) { td.Say("Test mode: Effigi is not opened. It would get: " + string.Join(' ', args)); return; }
        if (effigi is { HasExited: false }) { td.Say("Effigi is already open."); return; }
        try
        {
            effigi = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
            td.Say("Effigi is open: copy this disk to a sound one, then search the copy here.");
        }
        catch (Exception e) when (e is Win32Exception or IOException) { td.Say("Effigi could not be opened: " + e.Message, true); }
    }

    // ---------------------------------------------------------------- the questions

    private bool Asked(string text, MessageBoxButtons buttons, MessageBoxIcon icon, DialogResult yes) => !OffScreen && MessageBox.Show(this, text, Title, buttons, icon, MessageBoxDefaultButton.Button2) == yes;

    bool ITdAsk.Go(string question) => Asked(question, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, DialogResult.OK);

    bool ITdAsk.WithoutBackup(string question) => Asked(question, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, DialogResult.Yes);

    string ITdAsk.BackupFolder() => Ask.Folder(this, "Where should the partition-table backup go?", "No IanitorPE stick found. Pick a folder on a disk that is not the one being changed.") ?? "";

    string ITdAsk.CopyFolder() => Ask.Folder(this, "Where should the files be copied?", "Pick a folder on another disk or on the stick, not on the disk being read. New folder makes one.") ?? "";

    bool ITdAsk.Write(string want)
    {
        if (OffScreen) return false;
        using var d = ConfirmBox(want);
        return d.ShowDialog(this) == DialogResult.OK;
    }

    /// <summary>The table now and after, where the backup goes, and Write or Cancel.</summary>
    private ToolForm ConfirmBox(string want)
    {
        var (disk, found, sector) = (td.Cur!, td.Result!, td.Sector);
        var f = Dialog(Title + " - Write the partition table", 640, 400);
        (f.ShowInTaskbar, f.Icon, f.MinimumSize) = (false, Icon, new(420, 320));
        Label Put(Label l, int x, int at, int width = 0)
        {
            (l.MaximumSize, l.Location) = (new(width, 0), new(x, at));
            f.Controls.Add(l);
            return l;
        }
        var y = 16;
        f.Controls.Add(new PictureBox { Size = new(20, 20), Image = TestDiskIcons.Get("warn", Theme.Amber, 20), Location = new(18, y + 2) });
        Put(Make.Label($"Write a new partition table to disk {(TdDisks.IsFile(disk) ? disk.Name : disk.Number)}?", heading: true), 46, y);
        y += 34;
        Put(Make.Label("Now on the disk", dim: true), 20, y);
        Put(Make.Label("After writing", dim: true), 320, y);
        y += 22;
        string Lines(IEnumerable<TdPart> parts) => string.Join("\r\n", parts.Select(p => p.Text(sector)));
        var now = Put(Make.Label(found.Current.Count > 0 ? Lines(found.Current) : "no partitions"), 20, y, 290);
        if (found.Current.Count == 0) now.ForeColor = Theme.Bad;
        var after = Put(Make.Label(Lines(td.Planned)), 320, y, 300);
        after.ForeColor = Theme.WhiteWarm;
        y += Math.Max(now.PreferredHeight, after.PreferredHeight) + 16;
        if (td.Dropped is { Count: > 0 } gone)
        {
            var l = Put(Make.Label($"No longer in the table after writing: {string.Join("; ", gone.Select(p => p.Text(sector)))}. Its data stays on the disk, but Windows will not see it."), 20, y, 600);
            l.ForeColor = Theme.Bad;
            y += l.PreferredHeight + 10;
        }
        var text = td.BackupLine + " The files themselves are not touched.";
        if (td.Kind == "deeper") text += " The deeper search runs once more before TestDisk writes (it takes about as long as the first time).";
        y += Put(Make.Label(text, dim: true), 20, y, 600).PreferredHeight + 18;
        TextBox? box = null;
        if (want.Length > 0)
        {
            var l = Put(Make.Label("To go ahead, type the disk number:  " + want), 20, y);
            l.ForeColor = Theme.Gold;
            box = Make.Input("", 120);
            box.Location = new(20, y + l.PreferredHeight + 6);
            f.Controls.Add(box);
            y = box.Bottom + 16;
        }
        var go = Button("Write", "write");
        (go.Edge, go.Location, go.DialogResult) = (Theme.Amber, new(20, y), DialogResult.OK);
        var no = Button("Cancel", "");
        (no.Location, no.DialogResult) = (new(go.Right + 8, y), DialogResult.Cancel);
        f.Controls.AddRange(go, no);
        (f.AcceptButton, f.CancelButton, f.ActiveControl) = (no, no, no);
        if (box is not null)
        {
            go.Enabled = false;
            box.TextChanged += (_, _) => go.Enabled = box.Text == want;
            f.ActiveControl = box;
        }
        f.ClientSize = new(640, y + 52);
        return f;
    }

    bool ITdAsk.Typed(string question, string want) => !OffScreen && Ask.Confirm(this, Title, question.Split("\r\n\r\n"), want);

    // ---------------------------------------------------------------- building blocks

    private int CardWidth => Math.Max(420, page.Root.ClientSize.Width - 40);

    private static RoundButton Button(string text, string icon, Color? iconColour = null, int height = 32)
    {
        var b = new RoundButton(text, TextRenderer.MeasureText(text, Theme.Ui).Width + 52, height) { Margin = new(0, 4, 8, 4) };
        if (icon.Length > 0) (b.Image, b.ImageAlign, b.TextImageRelation) = (TestDiskIcons.Get(icon, iconColour), ContentAlignment.MiddleLeft, TextImageRelation.ImageBeforeText);
        b.Padding = new(6, 0, 6, 0);
        return b;
    }

    private RoundButton Button(string text, string icon, bool enabled, Action click, Color? iconColour = null)
    {
        var b = Button(text, icon, iconColour);
        b.Enabled = enabled;
        b.Click += (_, _) => Then(click);
        return b;
    }

    private static Panel Row(string icon, string text, int width, Color? colour = null, Color? iconColour = null, bool bold = false, int indent = 0, Color? back = null)
    {
        var w = width - indent;
        var label = Make.Label(text);
        if (bold) label.Font = Theme.UiBold;
        if (colour is { } c) label.ForeColor = c;
        (label.MaximumSize, label.Location) = (new(w - 26, 0), new(26, 0));
        var row = new Canvas { BackColor = back ?? Theme.SlateRise, Margin = new(indent, 2, 0, 2), Size = new(w, Math.Max(20, Make.HeightAt(label, w - 26) + 2)) };
        if (icon.Length > 0) row.Controls.Add(new PictureBox { Size = new(18, 18), Location = new(0, 1), Image = TestDiskIcons.Get(icon, iconColour ?? colour) });
        row.Controls.Add(label);
        return row;
    }

    private Panel TickRow(string text, bool on, int width, Padding margin, bool enabled, Color colour, bool bold, Action<bool> set)
    {
        var box = new CheckBox { Text = text, UseMnemonic = false, AutoSize = false, Size = new(width, 22), FlatStyle = FlatStyle.Flat, BackColor = Theme.SlateRise, ForeColor = colour, Font = bold ? Theme.UiBold : Theme.Ui, Checked = on, Enabled = enabled };
        box.CheckedChanged += (_, _) => Then(() => set(box.Checked));
        var row = new Canvas { BackColor = Theme.SlateRise, Margin = margin, Size = new(width, 24) };
        row.Controls.Add(box);
        return row;
    }

    private Panel FileTick(TdFile f, HashSet<string> ticks, int width)
    {
        var key = f.Key;
        return TickRow(f.Name + (f.Folder ? "   (folder)" : "   " + Words.Size(f.Size)), ticks.Contains(key), width, new(26, 1, 0, 1), !td.Busy, f.Folder ? Theme.Amber : Theme.WhiteWarm, false, on => { if (on) ticks.Add(key); else ticks.Remove(key); });
    }

    private FlowLayoutPanel ButtonRow(int indent = 0) => new() { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = new(indent, 2, 0, 2), MaximumSize = new(CardWidth - 28 - indent, 0) };

    private CanvasFlow Card(string title, string icon, bool off)
    {
        var c = new CanvasFlow
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Padding = new(14, 8, 12, 10), Margin = new(0, 0, 0, 10), MinimumSize = new(CardWidth, 0),
        };
        c.Paint += (_, e) => Make.Fill(e.Graphics, off ? Theme.Line : Theme.Amber, 0, 0, 3, c.Height);
        c.Controls.Add(Row(icon, title, CardWidth - 28, off ? Theme.TextDim : Theme.WhiteWarm, off ? Theme.TextDim : Theme.Amber, bold: true));
        return c;
    }

    // ---------------------------------------------------------------- the page

    private void ShowView()
    {
        if (IsDisposed) return;
        var scrolled = -page.Root.AutoScrollPosition.Y;
        list.SuspendLayout();
        (progressText, progressBar) = (null, null);
        Make.Clear(list.Controls);
        Fill();
        list.ResumeLayout();
        page.Root.AutoScrollPosition = new(0, scrolled);
    }

    private void Fill()
    {
        var width = CardWidth;
        if (td.Note.Length > 0)
        {
            var n = Row(td.NoteBad ? "warn" : "info", td.Note, width, td.NoteBad ? Theme.Bad : Theme.Text, back: Theme.Slate);
            n.Margin = new(0, 0, 0, 8);
            list.Controls.Add(n);
        }
        list.Controls.Add(DiskSection());
        if (td.Cur is not { } disk)
        {
            if (td.Note.Length == 0 && td.Hand is not { Line.Length: > 0 }) list.Controls.Add(Row("info", "Choose the disk to search.", width, Theme.TextDim, back: Theme.Slate));
            return;
        }
        if (td.Why(disk).Length > 0) return;
        if (td.ExactCopy is { } copy)
        {
            var made = copy.MadeText(DateTime.Now);
            list.Controls.Add(Row("ok", copy.SomeUnread ? $"A copy of this disk was made {made} ({copy.Where}), but some areas of it could not be read." : $"An exact copy of this disk was made {made} ({copy.Where}).", width, Theme.Good, back: Theme.Slate));
            var row = ButtonRow(26);
            row.BackColor = Theme.Slate;
            row.Controls.Add(Button("Search the copy instead", "disk", !td.Busy, () => td.SearchCopy(copy)));
            list.Controls.Add(row);
            list.Controls.Add(Row("", "Safer for a failing disk: it is not read again.", width, Theme.TextDim, indent: 26, back: Theme.Slate));
        }
        list.Controls.AddRange(SearchCard(), FoundCard(), WriteCard());
    }

    private Panel DiskSection()
    {
        var w = CardWidth;
        var section = new Canvas { BackColor = Theme.Slate, Margin = new(0, 0, 0, 10) };
        section.Controls.Add(Row("disk", "1  Disk", 300, Theme.WhiteWarm, Theme.Amber, bold: true, back: Theme.Slate));
        section.Controls[0].Location = Point.Empty;
        var (hand, cur) = (td.Hand, td.Cur);
        // Folded on a disk that is not the one the sender meant: greyed, with that reason.
        var changed = td.Folded && hand is { State: "changed" } ? hand.Asked : -1;
        var items = td.Disks.Select(d => (d, d.Number == changed ? hand!.Why : td.Why(d))).ToList();
        var fold = !td.Folded ? -1 : cur is not null ? cur.Number : hand is { Fold: true } ? hand.Asked : -1;
        var (line, bad) = ("", false);
        if (hand is { Line.Length: > 0 } && (cur is null && (fold >= 0 || hand.Bad) || cur?.Number == hand.Asked && fold >= 0)) (line, bad) = (hand.Line, hand.Bad);
        var y = DiskList.Add(section, w, items, (d, why) => DiskCardOf(d, why, w), 30,
            items.Count > 0 ? "No disk can be searched here." : "No disk found. Connect the disk, wait a few seconds, then press \"Look again\". Or open an image file of it.",
            fold, () => { td.Folded = false; ShowView(); }, line, bad);
        section.Size = new(w, y);
        return section;
    }

    private DiskCard DiskCardOf(Disk d, string why, int width)
    {
        var chosen = td.Cur?.Number == d.Number;
        var (lines, warn, danger, buttons) = (new List<string>(), new List<string>(), new List<string>(), new List<Control>());
        var file = TdDisks.IsFile(d);
        if (file) lines.Add("In " + Path.GetDirectoryName(d.ImagePath));
        if (why.Length == 0)
        {
            var (text, wipe) = td.InUseBy(d);
            (wipe ? danger : warn).Add(text);
            if (chosen)
            {
                var (level, said) = td.Health(d);
                if (level != "warn") lines.Add(string.Join(' ', said));
                else
                {
                    warn.AddRange(said);
                    if (td.SmartOk) lines.Add("Searching it anyway, as you chose.");
                    else
                    {
                        warn.Add("This disk shows signs of failing. A deeper search reads the whole disk, which can make it worse. Copy it to a sound disk first and search the copy.");
                        buttons.Add(Button("Copy it first (Effigi)", "copy", !td.Busy, OpenEffigi));
                        buttons.Add(Button("Search anyway", "play", !td.Busy, () => td.SmartOk = true, Theme.Warn));
                    }
                }
            }
        }
        return new(d, width, new()
        {
            Title = file ? $"{d.Name}   {Words.Size(d.Size)}" : "", Badge = file ? "IMG" : "", KindLine = file ? "Image file" : "", IdLine = !file, Lines = lines, Warn = warn, Danger = danger, Why = why, Chosen = chosen,
            Buttons = buttons, Click = why.Length > 0 || td.Busy ? null : () => { td.Choose(d.Number); ShowView(); },
        });
    }

    private CanvasFlow SearchCard()
    {
        var (w, busy, gate) = (CardWidth - 28, td.Busy, td.Gate);
        var c = Card("2  Search", "search", gate.Length > 0 && !busy);
        var kinds = ButtonRow();
        var kind = Make.Label("Table kind:");
        kind.Margin = new(26, 10, 6, 0);
        kinds.Controls.Add(kind);
        foreach (var (name, text) in new[] { ("gpt", "GPT"), ("mbr", "MBR") })
        {
            var b = Button(text, "", null, 30);
            if (td.Table == name) (b.BackColor, b.Edge, b.Font) = (Theme.SlateSel, Theme.Amber, Theme.UiBold);
            b.Enabled = !busy;
            b.Click += (_, _) => Then(() => td.SetTable(name));
            kinds.Controls.Add(b);
        }
        c.Controls.Add(kinds);
        c.Controls.Add(Row("", td.Guess switch
        {
            "gpt" => "The disk shows a GPT table (or a trace of one).",
            "mbr" => "The disk shows an MBR table.",
            _ => "No trace of a table is left. Most PCs since 2012 use GPT. An older PC that starts without UEFI, or a disk from one, may use MBR.",
        }, w, Theme.TextDim));
        if (busy)
        {
            var p = td.Run?.Progress;
            var row = Row("search", td.BusyText(p), w);
            progressText = row.Controls.OfType<Label>().First();
            var bw = Math.Min(560, w - 26);
            var bar = new Panel { Size = new(bw, 12), BackColor = Theme.SlateDark, Margin = new(26, 6, 0, 4) };
            bar.Controls.Add(progressBar = new Panel { BackColor = Theme.Amber, Size = new(bw * Math.Clamp(p?.Percent ?? 0, 0, 100) / 100, 12) });
            c.Controls.AddRange(row, bar);
            if (!td.CanStop) return c;
            var stop = ButtonRow(26);
            stop.Controls.Add(Button(td.Searching ? "Stop and show what was found" : "Stop", "stop", !(td.Searching && td.Run?.StopAsked is not null), td.StopRun, Theme.Bad));
            c.Controls.Add(stop);
            return c;
        }
        if (gate.Length > 0) c.Controls.Add(Row("info", gate, w, Theme.TextDim));
        var buttons = ButtonRow(26);
        buttons.Controls.Add(Button("Search", "play", gate.Length == 0, () => td.Search()));
        buttons.Controls.Add(Button("Search deeper", "deeper", gate.Length == 0, () => td.Search(deeper: true)));
        c.Controls.Add(buttons);
        c.Controls.Add(td.Result is not null ? Row("ok", $"{(td.Kind == "deeper" ? "Deeper search" : "Quick search")} done in {td.Seconds} s.", w, Theme.TextDim, Theme.Good)
            : Row("", "Search takes seconds and finds most lost partitions. Search deeper reads the whole disk; use it when Search finds nothing or not all.", w, Theme.TextDim));
        return c;
    }

    private CanvasFlow FoundCard()
    {
        var w = CardWidth - 28;
        var c = Card("3  What was found", "part", td.Result is null);
        if (td.Result is not { } r)
        {
            c.Controls.Add(Row("", "Press Search first.", w, Theme.TextDim));
            return c;
        }
        var unread = td.Unreadable;
        if (r.Proposed.Count == 0)
            c.Controls.Add(Row("info", unread.Count > 0 ? "TestDisk found no partition that is missing. One in the table cannot be read, because its boot sector is gone:"
                : td.Kind == "deeper" ? "TestDisk found no partitions, also with the deeper search. To get single files back, use PhotoRec in Salvage, or try the full TestDisk."
                : "TestDisk found no partitions. Try \"Search deeper\", or the other table kind above.", w));
        else if (td.MissingParts.Count == 0) c.Controls.Add(Row("ok", "Nothing is missing: every partition TestDisk found is already in the table.", w, Theme.Good));
        var first = true;
        foreach (var p in r.Proposed.Concat(unread))
        {
            ShowPart(c, p, first, w);
            first = false;
        }
        if (r.Found.Where(p => p.CannotRecover).ToList() is { Count: > 0 } never)
            c.Controls.Add(Row("info", $"Also seen, but not usable (it would end past the end of the disk): {string.Join("; ", never.Select(p => p.Text(td.Sector)))}. Often a leftover of an older layout.", w, Theme.TextDim));
        return c;
    }

    /// <summary>One partition: what it is, what is wrong with it, what can be done, and its files.</summary>
    private void ShowPart(CanvasFlow c, TdPart p, bool first, int w)
    {
        void Line(string icon, string text, Color colour, int indent = 26, Color? iconColour = null) => c.Controls.Add(Row(icon, text, w, colour, iconColour, indent: indent));
        var (busy, inTable, has) = (td.Busy, td.NumberOf(p) > 0, td.Exe.Length > 0);
        var tick = td.Ticks.FirstOrDefault(t => t.Part.Key == p.Key);
        if (inTable || tick is null) c.Controls.Add(Row("part", p.Text(td.Sector), w, Theme.WhiteWarm, bold: true));
        else c.Controls.Add(TickRow(p.Text(td.Sector), tick.On, w, new(0, 2, 0, 2), !busy, Theme.WhiteWarm, true, on => tick.On = on));
        if (inTable) Line("ok", "In the partition table.", Theme.Good);
        else if (tick is { On: false }) Line("warn", tick.Why.Length > 0 ? tick.Why : "Left out: it will not be written. Tick it to write it.", Theme.Amber);
        else Line("warn", "Missing from the partition table: step 4 writes it back.", Theme.Amber);

        var boot = p.MaybeNtfs ? td.Boot(p) : null;
        var buttons = ButtonRow(26);
        var canFiles = inTable || first;
        if (boot is { First: "bad", Backup: "ok" })
        {
            Line("bad", $"Its boot sector is broken ({boot.Why}). NTFS's backup copy of it is sound, so it can be mended.", Theme.Bad);
            var can = td.Table == "gpt" || inTable;
            buttons.Controls.Add(Button("Mend the boot sector", "mend", !busy && can, () => td.MendBoot(p)));
            if (!can) Line("info", "On an MBR disk write the table first (step 4); then it can be mended here.", Theme.TextDim);
            // TestDisk cannot read its files until then.
            canFiles = false;
        }
        else if (boot is { First: "bad" })
        {
            Line("bad", "Its boot sector is broken, and its backup copy too. TestDisk can work out a new one by looking for the MFT (the disk's index of every file). You see the files it makes readable before anything is written.", Theme.Bad);
            if (td.Rebuilt(p) is { } plan)
            {
                Line(plan.CanWrite ? "ok" : "bad", plan.Text, plan.CanWrite ? Theme.Good : Theme.Bad);
                foreach (var f in Sorted(plan.Files).Take(8)) Line(f.Folder ? "folder" : "file", f.Name + (f.Folder ? "" : "   " + Words.Size(f.Size)), Theme.Text, 52, f.Folder ? Theme.Amber : Theme.TextDim);
                if (plan.Files.Count > 8) Line("", $"and {plan.Files.Count - 8} more at the top", Theme.TextDim, 52);
                if (plan.CanWrite)
                {
                    buttons.Controls.Add(Button("Write the rebuilt boot sector", "write", !busy && inTable && has, () => td.WriteRebuilt(p)));
                    Line("info", "Nothing has been written yet. Writing puts the new boot sector and its backup copy on the partition; the partition table and the old boot sectors are saved first.", Theme.TextDim);
                }
                buttons.Controls.Add(Button(plan.CanWrite ? "Leave it" : "Close", "stop", !busy, () => td.LeaveRebuilt(p)));
            }
            else
            {
                buttons.Controls.Add(Button("Rebuild the boot sector...", "mend", !busy && inTable && has, () => td.Rebuild(p)));
                if (!inTable) Line("info", "Write the table first (step 4); then the boot sector can be rebuilt here.", Theme.TextDim);
            }
            canFiles = false;
        }
        if (boot is { First: "ok" } && p.Fs == "NTFS" && td.MftDiffers(p))
        {
            Line("bad", "The MFT (the disk's index of every file) and its mirror copy differ. \"Mend the MFT\" checks which one is sound and shows what it would copy before it writes anything.", Theme.Bad);
            buttons.Controls.Add(Button("Mend the MFT", "mend", !busy && inTable && has, () => td.MendMft(p)));
            if (!inTable) Line("info", "Write the table first (step 4); then the MFT can be mended here.", Theme.TextDim);
        }
        if (canFiles)
        {
            buttons.Controls.Add(Button("Show files", "folder", !busy, () => td.ShowFiles(p)));
            if (inTable && has) buttons.Controls.Add(Button("Show deleted files", "folder", !busy, () => td.ShowDeleted(p)));
        }
        if (buttons.Controls.Count > 0) c.Controls.Add(buttons); else buttons.Dispose();

        var files = td.FilesFor == p.Key ? td.Files : null;
        if (files is { Count: 0 }) Line("info", "No files at the top of it (empty, or TestDisk could not read it).", Theme.TextDim);
        else if (files is not null)
        {
            foreach (var f in Sorted(files).Take(40)) c.Controls.Add(FileTick(f, td.FileTicks, w - 26));
            if (files.Count > 40) Line("", $"and {files.Count - 40} more at the top (not shown here; the full TestDisk lists them)", Theme.TextDim);
            CopyButton("Copy the ticked to...", files.Count(f => td.FileTicks.Contains(f.Key)), false);
            Line("info", "Nothing is written to this disk: the copy goes to a folder on another disk or on the stick.", Theme.TextDim);
        }
        var deleted = td.DeletedFor == p.Key ? td.Deleted : null;
        if (deleted is { Count: 0 }) Line("info", "No deleted files were found on it (or TestDisk could not list them).", Theme.TextDim);
        else if (deleted is not null)
        {
            Line("info", $"Deleted files ({deleted.Count}). A file whose space was used again comes back damaged; TestDisk cannot tell beforehand.", Theme.Amber);
            foreach (var f in deleted.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Take(40)) c.Controls.Add(FileTick(f, td.DeletedTicks, w - 26));
            if (deleted.Count > 40) Line("", $"and {deleted.Count - 40} more (not shown here)", Theme.TextDim);
            CopyButton("Copy the ticked deleted files to...", deleted.Count(f => td.DeletedTicks.Contains(f.Key)), true);
        }
        if (files is null && !canFiles && !inTable && !first && boot is not { First: "bad" }) Line("info", "Its files can be shown after the table is written (TestDisk lists only the first find before that).", Theme.TextDim);

        void CopyButton(string text, int ticked, bool del)
        {
            var row = ButtonRow(26);
            row.Controls.Add(Button(ticked > 0 ? $"{text} ({ticked})" : text, "folder", !busy && ticked > 0, () => td.Copy(p, del)));
            c.Controls.Add(row);
        }
        static IEnumerable<TdFile> Sorted(IEnumerable<TdFile> all) => all.OrderBy(f => !f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private CanvasFlow WriteCard()
    {
        var (w, n, done, saved) = (CardWidth - 28, td.ToWrite.Count, td.Done, td.Backup);
        var s = n == 1 ? "" : "s";
        var c = Card("4  Write back", "write", n == 0 && done is null && saved is null);
        if (done is not null) c.Controls.Add(Row(done.Ok ? "ok" : "bad", done.Text, w, done.Ok ? Theme.Good : Theme.Bad));
        if (saved is not null)
        {
            c.Controls.Add(Row("save", $"The table as it was before is saved in {saved.Folder}.", w, Theme.TextDim));
            if (!saved.CanRestore) c.Controls.Add(Row("info", "The disk had no partition table before, so there is no old table to put back.", w, Theme.TextDim));
        }
        if (n > 0 && td.Partial) c.Controls.Add(Row("warn", "The search was stopped early. Search again and let it finish before you write the table.", w, Theme.Amber));
        else if (n > 0)
        {
            c.Controls.Add(Row("", $"{td.BackupLine} TestDisk then writes the table it found: {n} partition{s} back into it. The files are not touched.", w, Theme.TextDim));
            if (td.Dropped.Count is > 0 and var gone) c.Controls.Add(Row("warn", $"The new table would no longer hold {gone} partition(s) that are in it now; the confirm box names them.", w, Theme.Amber));
        }
        else if (done is null && saved is null) c.Controls.Add(Row("", td.MissingParts.Count > 0 ? "Nothing is ticked: tick a partition above to write it." : "Nothing to write yet.", w, Theme.TextDim));
        var buttons = ButtonRow();
        var write = Button($"Write the ticked partition{s} to the disk ({n})", "write", n > 0 && !td.Busy && !td.Partial, td.WriteTable);
        if (write.Enabled) write.Edge = Theme.Amber;
        buttons.Controls.Add(write);
        buttons.Controls.Add(Button("Put the old table back", "undo", saved is { CanRestore: true } && !td.Busy, td.PutBack));
        c.Controls.Add(buttons);
        return c;
    }

    // ---------------------------------------------------------------- pictures

    /// <summary>The states of the window, on pretend disks: 1 is failing, 3 has a broken boot sector, 4 is sound.</summary>
    public async Task Prepare(Launch launch)
    {
        if (!storage.IsTest || launch.State is "" or "handoff") return;
        td.Folded = false;
        async Task Idle()
        {
            await Task.Delay(100);
            while (td.Busy) await Task.Delay(50);
        }
        void Press(string text) => All(list).OfType<RoundButton>().First(b => b.Text == text).PerformClick();
        static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
        var number = launch.State switch { "smartwarn" => 1, "bootbad" => 3, "healthy" => 4, _ => 2 };
        td.Choose(number);
        td.Folded = launch.State != "list";
        ShowView();
        if (launch.State is not ("list" or "smartwarn"))
        {
            Press(launch.State == "searching" ? "Search deeper" : "Search");
            if (launch.State == "searching") await Task.Delay(900);
            else await Idle();
        }
        switch (launch.State)
        {
            case "files":
                Press("Show files");
                await Idle();
                break;
            case "written":
                var after = new TdLog();
                after.Proposed.AddRange(td.Result!.Proposed);
                after.Current.AddRange(after.Proposed.Select(p => new TdPart { No = 1, Start = p.Start, Size = p.Size }));
                td.Sample(after,
                    seconds: td.Seconds, backup: new(Path.Combine(td.Work, @"partbackups\20261204-140211-disk1-lostgpt"), false),
                    done: new(true, "Written and read back: the partition table now holds every partition TestDisk found. Restart the PC from its own disk to check that Windows sees them."));
                break;
            case "nothing":
                td.Sample(new TdLog(), "deeper", td.Seconds);
                break;
            case "confirm":
            {
                using var box = ConfirmBox(td.Cur!.Number.ToString(CultureInfo.InvariantCulture));
                box.Show(this);
                Application.DoEvents();
                box.SavePicture(Path.ChangeExtension(launch.Render, null) + "-ask.png");
                box.Close();
                break;
            }
        }
        ShowView();
        if (launch.State is "files" or "written" or "bootbad") page.Root.AutoScrollPosition = new(0, Math.Max(0, list.Top + list.Controls.OfType<CanvasFlow>().ElementAt(1).Top - 10));
    }
}
