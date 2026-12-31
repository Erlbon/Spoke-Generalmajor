using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>TestDisk-I: find lost partitions and write them back, or mend a broken boot sector.</summary>
internal sealed class TestDiskWindow : ToolWindow, IPictures, ITdAsk
{
    private const string Name_ = "TestDisk-I";

    private const string Credit = "Engine: TestDisk by Christophe Grenier (GPL 2), upstream code of 15 Nov 2026 (git 02941e1), built by Ianitor with some additional code patches: a GPT search fix and aids for this window "
        + "(their source is with each release on GitHub). The window is Ianitor's own.";

    private readonly IStorage storage;
    private readonly TdSession td;
    private readonly ScrollPage page;
    private readonly StackPanel list = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Row? progressText;
    private Bar? progressBar;
    private Process? effigi;
    private bool gone;

    public TestDiskWindow(Launch launch) : base(Name_, 820, 760, "testdisk")
    {
        storage = launch.Storage;
        // A picture may name a stand-in; it can only ever be given pretend disks' image files.
        var exe = storage.IsTest && launch.Value("--testdisk") is { Length: > 0 } t ? t : TdRun.Find();
        td = new(storage, this, exe, Path.Combine(Pc.IsPe ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath(), "ianitor-testdisk"), Pc.IsPe);

        page = new(this);
        var mark = Make.Label("i", font: Theme.UiBold with { Size = 11 }, colour: Theme.Amber).At(1, 2, 0, 0);
        page.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Make.Header("TestDisk"), mark } });
        page.Add(Make.Label("Find lost partitions and write them back, or mend a broken boot sector. Nothing is written until you confirm it.", dim: true).At(2, 4, 0, 6));
        page.Add(Make.Flow(Make.Button("Look again", "refresh", () => { if (td.Busy) return; td.Look(); ShowView(); }), Make.Button("Open an image file...", "image", OpenImage)).At(0, 0, 0, 8));
        page.Add(list);
        var full = Make.Button("Open the full TestDisk", "console", OpenFull).At(0, 0, 14, 0);
        full.VerticalAlignment = VerticalAlignment.Center;
        page.AddFoot(Credit, before: full);

        timer.Tick += (_, _) => Look();
        Closed += (_, _) =>
        {
            gone = true;
            timer.Stop();
        };

        td.Look(launch.Disk, launch.Key, launch.From);
        ShowView();
        timer.Start();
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
                progressText.Said = td.BusyText(p);
                if (p is not null) progressBar!.Show(p.Percent / 100.0);
            }
        }
        finally { if (!gone) timer.Start(); }
    }

    protected override bool MayClose(bool windowsEnds)
    {
        if (!td.Busy) return true;
        if (OffScreen) { td.Close(); return true; }
        if (td.Writing)
        {
            MessageBox.Show(this, "TestDisk is writing to the disk. Wait until it has finished, then close.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (MessageBox.Show(this, "A search is running. Stop it and close?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        // The answer took time: it may have gone on to a write.
        if (td.Writing) return false;
        td.Close();
        return true;
    }

    private void OpenImage()
    {
        if (td.Busy) return;
        if (Ask.Open(this, "An image (a sector-by-sector copy) of the disk", "Disk images (*.img;*.dd;*.raw;*.bin;*.001)|*.img;*.dd;*.raw;*.bin;*.001|All files (*.*)|*.*") is not { } file) return;
        td.OpenImage(file);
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

    bool ITdAsk.Go(string question) => !OffScreen && MessageBox.Show(this, question, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    bool ITdAsk.WithoutBackup(string question) => !OffScreen && MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    string ITdAsk.BackupFolder() => Ask.Folder(this, "Where should the partition-table backup go?", "No IanitorPE stick found. Pick a folder on a disk that is not the one being changed.") ?? "";

    string ITdAsk.CopyFolder() => Ask.Folder(this, "Where should the files be copied?", "Pick a folder on another disk or on the stick, not on the disk being read. New folder makes one.") ?? "";

    bool ITdAsk.Write(string want) => !OffScreen && Ask.Show(ConfirmBox(want), this);

    /// <summary>The table now and after, where the backup goes, and Write or Cancel.</summary>
    private ToolWindow ConfirmBox(string want)
    {
        var (disk, found, sector) = (td.Cur!, td.Result!, td.Sector);
        var f = Dialog(Title + " - Write the partition table", 640, "testdisk");
        var all = Ask.Page(f);
        all.Children.Add(new Row("warn", $"Write a new partition table to disk {(TdDisks.IsFile(disk) ? disk.Name : disk.Number)}?", Theme.WhiteWarm, Theme.Amber, bold: true) { Margin = new(0, 0, 0, 12) });
        string Lines(IEnumerable<TdPart> parts) => string.Join("\r\n", parts.Select(p => p.Text(sector)));
        static StackPanel Side(string title, TextBlock what) => new() { Margin = new(0, 0, 14, 0), Children = { Make.Label(title, dim: true).At(0, 0, 0, 4), what } };
        all.Children.Add(new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 2, Margin = new(0, 0, 0, 14),
            Children =
            {
                Side("Now on the disk", Make.Label(found.Current.Count > 0 ? Lines(found.Current) : "no partitions", colour: found.Current.Count > 0 ? null : Theme.Bad)),
                Side("After writing", Make.Label(Lines(td.Planned), colour: Theme.WhiteWarm)),
            },
        });
        if (td.Dropped is { Count: > 0 } lost)
            all.Children.Add(Make.Label($"No longer in the table after writing: {string.Join("; ", lost.Select(p => p.Text(sector)))}. Its data stays on the disk, but Windows will not see it.", colour: Theme.Bad).At(0, 0, 0, 10));
        var text = td.BackupLine + " The files themselves are not touched.";
        if (td.Kind == "deeper") text += " The deeper search runs once more before TestDisk writes (it takes about as long as the first time).";
        all.Children.Add(Make.Label(text, dim: true));
        TextBox? box = null;
        if (want.Length > 0)
        {
            all.Children.Add(Make.Label("To go ahead, type the disk number:  " + want, colour: Theme.Gold).At(0, 14, 0, 6));
            all.Children.Add(box = Make.Input("", 120));
        }
        var (go, no) = Ask.Buttons(f, all, "Write", okIcon: "write", cancelDefault: true);
        if (box is not null)
        {
            go.IsEnabled = false;
            box.TextChanged += (_, _) => go.IsEnabled = box.Text == want;
        }
        FocusManager.SetFocusedElement(f, box ?? (IInputElement)no);
        return f;
    }

    bool ITdAsk.Typed(string question, string want) => !OffScreen && Ask.Confirm(this, Title, question.Split("\r\n\r\n"), want);

    // ---------------------------------------------------------------- building blocks

    /// <summary>What it does is shown at once.</summary>
    private void Then(Action act)
    {
        act();
        ShowView();
    }

    private LookButton Button(string text, string icon, bool enabled, Action click, Brush? iconColour = null) => Make.Button(text, icon, () => Then(click), iconColour, enabled);

    private CheckBox FileTick(TdFile f, HashSet<string> ticks)
    {
        var b = Make.Tick(f.Name + (f.Folder ? "   (folder)" : "   " + Words.Size(f.Size)), ticks.Contains(f.Key), on => Then(() => { if (on) ticks.Add(f.Key); else ticks.Remove(f.Key); }), colour: f.Folder ? Theme.Amber : Theme.WhiteWarm).At(26, 2, 0, 2);
        b.IsEnabled = !td.Busy;
        return b;
    }

    private static WrapPanel ButtonRow(double indent = 26) => new() { Margin = new(indent, 2, 0, 2) };

    // ---------------------------------------------------------------- the page

    private void ShowView()
    {
        if (gone) return;
        (progressText, progressBar) = (null, null);
        list.Children.Clear();
        Fill();
    }

    private void Fill()
    {
        if (td.Note.Length > 0)
            list.Children.Add(new Row(td.NoteBad ? "warn" : "info", td.Note, td.NoteBad ? Theme.Bad : Theme.Text) { Margin = new(0, 0, 0, 8) });
        AddDisks();
        if (td.Cur is not { } disk)
        {
            if (td.Note.Length == 0 && td.Hand is not { Line.Length: > 0 }) list.Children.Add(new Row("info", "Choose the disk to search.", Theme.TextDim));
            return;
        }
        if (td.Why(disk).Length > 0) return;
        if (td.ExactCopy is { } copy)
        {
            var made = copy.MadeText(DateTime.Now);
            list.Children.Add(new Row("ok", copy.SomeUnread ? $"A copy of this disk was made {made} ({copy.Where}), but some areas of it could not be read." : $"An exact copy of this disk was made {made} ({copy.Where}).", Theme.Good));
            var row = ButtonRow();
            row.Children.Add(Button("Search the copy instead", "drive", !td.Busy, () => td.SearchCopy(copy)));
            list.Children.Add(row);
            list.Children.Add(new Row("", "Safer for a failing disk: it is not read again.", Theme.TextDim, indent: 26));
        }
        foreach (var c in new[] { SearchCard(), FoundCard(), WriteCard() }) list.Children.Add(c);
    }

    private void AddDisks()
    {
        list.Children.Add(new Row("drive", "1  Disk", Theme.WhiteWarm, Theme.Amber, bold: true) { Margin = new(0, 0, 0, 6) });
        var (hand, cur) = (td.Hand, td.Cur);
        // Folded on a disk that is not the one the sender meant: greyed, with that reason.
        var changed = td.Folded && hand is { State: "changed" } ? hand.Asked : -1;
        var items = td.Disks.Select(d => (d, d.Number == changed ? hand!.Why : td.Why(d))).ToList();
        var fold = !td.Folded ? -1 : cur is not null ? cur.Number : hand is { Fold: true } ? hand.Asked : -1;
        var (line, bad) = ("", false);
        if (hand is { Line.Length: > 0 } && (cur is null && (fold >= 0 || hand.Bad) || cur?.Number == hand.Asked && fold >= 0)) (line, bad) = (hand.Line, hand.Bad);
        DiskList.Add(list, items, DiskCardOf,
            items.Count > 0 ? "No disk can be searched here." : "No disk found. Connect the disk, wait a few seconds, then press \"Look again\". Or open an image file of it.",
            fold, () => { td.Folded = false; ShowView(); }, line, bad);
    }

    private DiskCard DiskCardOf(Disk d, string why)
    {
        var chosen = td.Cur?.Number == d.Number;
        var (lines, warn, danger, buttons) = (new List<string>(), new List<string>(), new List<string>(), new List<LookButton>());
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
                        buttons.Add(Button("Copy it first (Effigi)", "copyfile", !td.Busy, OpenEffigi));
                        buttons.Add(Button("Search anyway", "play", !td.Busy, () => td.SmartOk = true, Theme.Warn));
                    }
                }
            }
        }
        return new(d, new()
        {
            Title = file ? $"{d.Name}   {Words.Size(d.Size)}" : "", Badge = file ? "IMG" : "", KindLine = file ? "Image file" : "", IdLine = !file, Lines = lines, Warn = warn, Danger = danger, Why = why, Chosen = chosen,
            Buttons = buttons, Click = why.Length > 0 || td.Busy ? null : () => { td.Choose(d.Number); ShowView(); },
        });
    }

    private Card SearchCard()
    {
        var (busy, gate) = (td.Busy, td.Gate);
        var c = new Card("find", "2  Search", gate.Length > 0 && !busy);
        var kinds = ButtonRow();
        var kind = Make.Label("Table kind:").At(0, 0, 10, 0);
        kind.VerticalAlignment = VerticalAlignment.Center;
        kinds.Children.Add(kind);
        foreach (var (name, text) in new[] { ("gpt", "GPT"), ("mbr", "MBR") })
        {
            var b = Button(text, "", !busy, () => td.SetTable(name));
            b.Hot = td.Table == name;
            kinds.Children.Add(b);
        }
        c.Add(kinds);
        c.Add(new Row("", td.Guess switch
        {
            "gpt" => "The disk shows a GPT table (or a trace of one).",
            "mbr" => "The disk shows an MBR table.",
            _ => "No trace of a table is left. Most PCs since 2012 use GPT. An older PC that starts without UEFI, or a disk from one, may use MBR.",
        }, Theme.TextDim));
        if (busy)
        {
            var p = td.Run?.Progress;
            progressText = c.Add(new Row("find", td.BusyText(p)));
            progressBar = c.Add(new Bar((p?.Percent ?? 0) / 100.0));
            if (!td.CanStop) return c;
            var stop = ButtonRow();
            stop.Children.Add(Button(td.Searching ? "Stop and show what was found" : "Stop", "stop", !(td.Searching && td.Run?.StopAsked is not null), td.StopRun, Theme.Bad));
            c.Add(stop);
            return c;
        }
        if (gate.Length > 0) c.Add(new Row("info", gate, Theme.TextDim));
        var buttons = ButtonRow();
        buttons.Children.Add(Button("Search", "play", gate.Length == 0, () => td.Search()));
        buttons.Children.Add(Button("Search deeper", "deeper", gate.Length == 0, () => td.Search(deeper: true)));
        c.Add(buttons);
        c.Add(td.Result is not null ? new Row("ok", $"{(td.Kind == "deeper" ? "Deeper search" : "Quick search")} done in {td.Seconds} s.", Theme.TextDim, Theme.Good)
            : new Row("", "Search takes seconds and finds most lost partitions. Search deeper reads the whole disk; use it when Search finds nothing or not all.", Theme.TextDim));
        return c;
    }

    private Card FoundCard()
    {
        var c = new Card("part", "3  What was found", td.Result is null);
        if (td.Result is not { } r)
        {
            c.Add(new Row("", "Press Search first.", Theme.TextDim));
            return c;
        }
        var unread = td.Unreadable;
        if (r.Proposed.Count == 0)
            c.Add(new Row("info", unread.Count > 0 ? "TestDisk found no partition that is missing. One in the table cannot be read, because its boot sector is gone:"
                : td.Kind == "deeper" ? "TestDisk found no partitions, also with the deeper search. To get single files back, use PhotoRec in Salvage, or try the full TestDisk."
                : "TestDisk found no partitions. Try \"Search deeper\", or the other table kind above."));
        else if (td.MissingParts.Count == 0) c.Add(new Row("ok", "Nothing is missing: every partition TestDisk found is already in the table.", Theme.Good));
        var first = true;
        foreach (var p in r.Proposed.Concat(unread))
        {
            ShowPart(c, p, first);
            first = false;
        }
        if (r.Found.Where(p => p.CannotRecover).ToList() is { Count: > 0 } never)
            c.Add(new Row("info", $"Also seen, but not usable (it would end past the end of the disk): {string.Join("; ", never.Select(p => p.Text(td.Sector)))}. Often a leftover of an older layout.", Theme.TextDim));
        return c;
    }

    /// <summary>One partition: what it is, what is wrong with it, what can be done, and its files.</summary>
    private void ShowPart(Card c, TdPart p, bool first)
    {
        void Line(string icon, string text, Brush colour, int indent = 26, Brush? iconColour = null) => c.Add(new Row(icon, text, colour, iconColour, indent: indent));
        var (busy, inTable, has) = (td.Busy, td.NumberOf(p) > 0, td.Exe.Length > 0);
        var tick = td.Ticks.FirstOrDefault(t => t.Part.Key == p.Key);
        if (inTable || tick is null) c.Add(new Row("part", p.Text(td.Sector), Theme.WhiteWarm, bold: true));
        else
        {
            var b = c.Add(Make.Tick(p.Text(td.Sector), tick.On, on => Then(() => tick.On = on), bold: true, colour: Theme.WhiteWarm).At(0, 3, 0, 3));
            b.IsEnabled = !busy;
        }
        if (inTable) Line("ok", "In the partition table.", Theme.Good);
        else if (tick is { On: false }) Line("warn", tick.Why.Length > 0 ? tick.Why : "Left out: it will not be written. Tick it to write it.", Theme.Amber);
        else Line("warn", "Missing from the partition table: step 4 writes it back.", Theme.Amber);

        var boot = p.MaybeNtfs ? td.Boot(p) : null;
        var buttons = ButtonRow();
        var canFiles = inTable || first;
        if (boot is { First: "bad", Backup: "ok" })
        {
            Line("bad", $"Its boot sector is broken ({boot.Why}). NTFS's backup copy of it is sound, so it can be mended.", Theme.Bad);
            var can = td.Table == "gpt" || inTable;
            buttons.Children.Add(Button("Mend the boot sector", "wrench", !busy && can, () => td.MendBoot(p)));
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
                    buttons.Children.Add(Button("Write the rebuilt boot sector", "write", !busy && inTable && has, () => td.WriteRebuilt(p)));
                    Line("info", "Nothing has been written yet. Writing puts the new boot sector and its backup copy on the partition; the partition table and the old boot sectors are saved first.", Theme.TextDim);
                }
                buttons.Children.Add(Button(plan.CanWrite ? "Leave it" : "Close", "stop", !busy, () => td.LeaveRebuilt(p)));
            }
            else
            {
                buttons.Children.Add(Button("Rebuild the boot sector...", "wrench", !busy && inTable && has, () => td.Rebuild(p)));
                if (!inTable) Line("info", "Write the table first (step 4); then the boot sector can be rebuilt here.", Theme.TextDim);
            }
            canFiles = false;
        }
        if (boot is { First: "ok" } && p.Fs == "NTFS" && td.MftDiffers(p))
        {
            Line("bad", "The MFT (the disk's index of every file) and its mirror copy differ. \"Mend the MFT\" checks which one is sound and shows what it would copy before it writes anything.", Theme.Bad);
            buttons.Children.Add(Button("Mend the MFT", "wrench", !busy && inTable && has, () => td.MendMft(p)));
            if (!inTable) Line("info", "Write the table first (step 4); then the MFT can be mended here.", Theme.TextDim);
        }
        if (canFiles)
        {
            buttons.Children.Add(Button("Show files", "folder", !busy, () => td.ShowFiles(p)));
            if (inTable && has) buttons.Children.Add(Button("Show deleted files", "folder", !busy, () => td.ShowDeleted(p)));
        }
        if (buttons.Children.Count > 0) c.Add(buttons);

        var files = td.FilesFor == p.Key ? td.Files : null;
        if (files is { Count: 0 }) Line("info", "No files at the top of it (empty, or TestDisk could not read it).", Theme.TextDim);
        else if (files is not null)
        {
            foreach (var f in Sorted(files).Take(40)) c.Add(FileTick(f, td.FileTicks));
            if (files.Count > 40) Line("", $"and {files.Count - 40} more at the top (not shown here; the full TestDisk lists them)", Theme.TextDim);
            CopyButton("Copy the ticked to...", files.Count(f => td.FileTicks.Contains(f.Key)), false);
            Line("info", "Nothing is written to this disk: the copy goes to a folder on another disk or on the stick.", Theme.TextDim);
        }
        var deleted = td.DeletedFor == p.Key ? td.Deleted : null;
        if (deleted is { Count: 0 }) Line("info", "No deleted files were found on it (or TestDisk could not list them).", Theme.TextDim);
        else if (deleted is not null)
        {
            Line("info", $"Deleted files ({deleted.Count}). A file whose space was used again comes back damaged; TestDisk cannot tell beforehand.", Theme.Amber);
            foreach (var f in deleted.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Take(40)) c.Add(FileTick(f, td.DeletedTicks));
            if (deleted.Count > 40) Line("", $"and {deleted.Count - 40} more (not shown here)", Theme.TextDim);
            CopyButton("Copy the ticked deleted files to...", deleted.Count(f => td.DeletedTicks.Contains(f.Key)), true);
        }
        if (files is null && !canFiles && !inTable && !first && boot is not { First: "bad" }) Line("info", "Its files can be shown after the table is written (TestDisk lists only the first find before that).", Theme.TextDim);

        void CopyButton(string text, int ticked, bool del)
        {
            var row = ButtonRow();
            row.Children.Add(Button(ticked > 0 ? $"{text} ({ticked})" : text, "folder", !busy && ticked > 0, () => td.Copy(p, del)));
            c.Add(row);
        }
        static IEnumerable<TdFile> Sorted(IEnumerable<TdFile> all) => all.OrderBy(f => !f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private Card WriteCard()
    {
        var (n, done, saved) = (td.ToWrite.Count, td.Done, td.Backup);
        var s = n == 1 ? "" : "s";
        var c = new Card("write", "4  Write back", n == 0 && done is null && saved is null);
        if (done is not null) c.Add(new Row(done.Ok ? "ok" : "bad", done.Text, done.Ok ? Theme.Good : Theme.Bad));
        if (saved is not null)
        {
            c.Add(new Row("save", $"The table as it was before is saved in {saved.Folder}.", Theme.TextDim));
            if (!saved.CanRestore) c.Add(new Row("info", "The disk had no partition table before, so there is no old table to put back.", Theme.TextDim));
        }
        if (n > 0 && td.Partial) c.Add(new Row("warn", "The search was stopped early. Search again and let it finish before you write the table.", Theme.Amber));
        else if (n > 0)
        {
            c.Add(new Row("", $"{td.BackupLine} TestDisk then writes the table it found: {n} partition{s} back into it. The files are not touched.", Theme.TextDim));
            if (td.Dropped.Count is > 0 and var gone) c.Add(new Row("warn", $"The new table would no longer hold {gone} partition(s) that are in it now; the confirm box names them.", Theme.Amber));
        }
        else if (done is null && saved is null) c.Add(new Row("", td.MissingParts.Count > 0 ? "Nothing is ticked: tick a partition above to write it." : "Nothing to write yet.", Theme.TextDim));
        var buttons = ButtonRow();
        var write = Button($"Write the ticked partition{s} to the disk ({n})", "write", n > 0 && !td.Busy && !td.Partial, td.WriteTable);
        write.Hot = write.IsEnabled;
        buttons.Children.Add(write);
        buttons.Children.Add(Button("Put the old table back", "undo", saved is { CanRestore: true } && !td.Busy, td.PutBack));
        c.Add(buttons);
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
        void Press(string text) => list.All<LookButton>().First(b => b.Text == text).Press();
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
                Ask.Show(ConfirmBox(td.Cur!.Number.ToString(CultureInfo.InvariantCulture)), this);
                break;
        }
        ShowView();
        if (launch.State is "files" or "written" or "bootbad")
        {
            Settle();
            page.Root.ScrollToVerticalOffset(list.Children.OfType<Card>().ElementAt(1).TranslatePoint(new(), page.Items).Y);
        }
    }
}
