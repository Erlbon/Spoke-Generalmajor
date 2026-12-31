using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Viper, the disk wiper. Nothing is ever chosen for the user: one card and one Wipe button per disk, a typed code, a countdown with STOP. Whether a disk may be written to is decided in the engine (WipeTarget), not here.</summary>
internal sealed class ViperWindow : ToolWindow, IPictures
{
    private enum Mode { Idle, Confirm, Countdown, Running, Finished }

    /// <summary>One disk and its card.</summary>
    private sealed class State
    {
        public readonly WipeDisk Disk;
        public readonly WipeMethods Methods;
        public readonly WipeConsent Consent;
        public string Method, Typed = "", Note = "", CertPath = "";
        public bool FullCheck, HpaUnhidden;
        public Mode Mode;
        public Wipe? Wipe;
        public WipeStatus? Status;
        public DiskCard? Card;
        public StackPanel Inner = new();
        public TextBox? Code;
        public Row? Phase, Info, Count;
        public Bar? Bar;
        public LookButton? Stop;

        public State(WipeDisk disk)
        {
            (Disk, Methods, Consent) = (disk, WipeMethods.For(disk), new(disk));
            Method = Methods.Default;
        }

        public int Number => Disk.Number;
        public bool Busy => Mode is Mode.Countdown or Mode.Running;
    }

    private const string Safe = "Your IanitorPE stick never appears here. After you press Wipe you type a code and see a 10-second countdown with a STOP button.";
    private const string PlainIntro = "Pick the disk yourself. Compare the model, serial, size and partitions on its card with the real drive. " + Safe;
    private const string NoStick = "No stick found: the certificate is written to X:, which is lost when the PC restarts. Copy the certificate off before restarting.";

    private readonly Launch launch;
    private readonly IStorage storage;
    private readonly ScrollPage page;
    private readonly TextBlock intro = Make.Label(PlainIntro).At(2, 0, 0, 6);
    private readonly Border status = new() { Margin = new(2, 0, 0, 6) };
    private readonly StackPanel list = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private SortedDictionary<int, State> cards = [];

    // Opened with --disk N. Chosen only means "shown on its own". A refused or changed disk is never chosen, but its greyed card is the one shown.
    private bool firstRead = true;
    private bool making;
    private int chosen = -1, fold = -1;
    private string foldKey = "", changedWhy = "";

    private static int Measure(Launch l, string name, int normal) => int.TryParse(l.Value(name), out var n) ? n : normal;

    public ViperWindow(Launch launch) : base("Viper (disk wiper)", Measure(launch, "--width", 900), Measure(launch, "--height", 760), "footgun")
    {
        (this.launch, storage) = (launch, launch.Storage);
        (MinWidth, MinHeight) = (560, 420);
        page = new(this);
        page.AddFoot("Viper erases a whole disk so nobody can read it again. It either writes over every part of the disk itself, or tells the drive to erase itself. One pass is enough. Every wipe is checked, and a certificate is saved in " + WipeDisks.CertDir(storage) + ".");
        page.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 10),
            Children =
            {
                Icons.Picture("viper", size: 48),
                new StackPanel { Margin = new(12, 0, 0, 0), Children = { Make.Header("Viper"), Make.Label("Wipe a disk, so nothing on it can be read back.", dim: true).At(2, 0, 0, 0) } },
            },
        });
        page.Add(intro);
        page.Add(Make.Flow(Make.Button("Look again", "refresh", () => { LookAgain(); Say("Looked again."); })));
        page.Add(status);
        page.Add(new Row("drive", "Disks", Theme.WhiteWarm, Theme.Amber, bold: true).At(2, 2, 0, 6));
        page.Add(list);
        timer.Tick += (_, _) => Tick();
        Closed += (_, _) => timer.Stop();
        LookAgain();
        if (!storage.IsTest && !Pc.IsAdmin) Say("Viper has no administrator rights, so you can look at the disks but not wipe them. Close Viper, press Restart as administrator in Disk Generalmajor, and open Viper again.", Theme.Bad);
    }

    // ---------------------------------------------------------------- the page

    private void Say(string text, Brush? colour = null) => status.Child = text.Length > 0 ? new Row("info", text, colour ?? Theme.TextDim, Theme.Amber) : null;

    private static string Why(State s) => WipeDisks.Why(s.Disk, s.Mode is not (Mode.Idle or Mode.Confirm));

    /// <summary>Reads every disk again. One that counts down or is being wiped keeps its card.</summary>
    private void LookAgain()
    {
        Mouse.OverrideCursor = OffScreen ? null : Cursors.Wait;
        try
        {
            var now = new SortedDictionary<int, State>(WipeDisks.Read(storage).ToDictionary(d => d.Number, d => new State(d)));
            foreach (var (n, s) in cards) if (s.Busy) now[n] = s;
            cards = now;
        }
        finally { Mouse.OverrideCursor = null; }
        var (say, colour) = Resolve();
        Intro();
        Build();
        if (say.Length > 0) Say(say, colour);
    }

    private void Intro() => intro.Text = chosen >= 0 ? $"Disk {chosen} was chosen{(launch.From.Length > 0 ? " in " + Words.Tool(launch.From) : "")}. Compare the model, serial, size and partitions on its card with the real drive. {Safe}" : PlainIntro;

    private void Unfold() => (chosen, fold, foldKey, changedWhy) = (-1, -1, "", "");

    /// <summary>At the first look, the disk the sender asked for; at each later one, whether it is still that disk and may still be wiped. If not, nothing is chosen any more.</summary>
    private (string Text, Brush Colour) Resolve()
    {
        if (firstRead)
        {
            firstRead = false;
            var h = HandOff.Resolve(cards.Values.Select(s => s.Disk.Disk).ToList(), launch.Disk, launch.Key, launch.From, "wipe", d => Why(cards[d.Number]));
            if (h.Fold) (fold, foldKey) = (h.Asked, cards[h.Asked].Disk.Disk.Key);
            if (h.State == "changed") changedWhy = h.Why;
            if (h.State != "chosen") return (h.Line, h.Bad ? Theme.Bad : Theme.TextDim);
            chosen = h.Asked;
            return ("\"Change disk...\" shows the other disks.", Theme.TextDim);
        }
        if (fold < 0) return ("", Theme.Bad);
        var (n, why) = (fold, "");
        if (!cards.TryGetValue(n, out var s)) why = $"Disk {n} was not found.";
        else if (s.Disk.Disk.Key != foldKey) why = chosen >= 0 ? $"Disk {n} is not the disk you came with any more (a disk was plugged in or out)." : $"Disk {n} is another disk now (a disk was plugged in or out).";
        else if (chosen >= 0) why = Why(s) is { Length: > 0 } no ? Words.Refusal(n, "wipe", no) : "";
        else if (changedWhy.Length == 0 && Why(s).Length == 0) why = $"Disk {n} can be used now.";
        if (why.Length == 0) return ("", Theme.Bad);
        Unfold();
        return (why + " Pick the disk yourself.", Theme.Bad);
    }

    /// <summary>The whole list anew, at every change of a card.</summary>
    private void Build()
    {
        var focus = cards.Values.FirstOrDefault(s => s.Code is { IsKeyboardFocused: true });
        list.Children.Clear();
        foreach (var s in cards.Values) (s.Card, s.Code, s.Phase, s.Info, s.Count, s.Bar, s.Stop) = (null, null, null, null, null, null, null);
        var items = cards.Values.Select(s => (s.Disk.Disk, Why(s) is { Length: > 0 } no ? no : s.Number == fold ? changedWhy : "")).ToList();
        DiskList.Add(list, items, (d, why) => why.Length > 0 ? OffCard(cards[d.Number], why) : Card(cards[d.Number]), empty: items.Count > 0 ? "No disk can be wiped here (see why below)." : "No disks found.", fold: fold, unfold: () =>
        {
            Unfold();
            Intro();
            Build();
            Say("Every disk is shown. Nothing is chosen: pick the disk yourself and compare its card with the real drive.");
        });
        if (focus?.Code is not { } box) return;
        box.UpdateLayout();
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void Show(State s, Mode mode)
    {
        s.Mode = mode;
        Build();
    }

    // ---------------------------------------------------------------- the cards

    private static CardOptions Options(State s) => new() { IdLine = false, Lines = [s.Disk.IdLine, s.Disk.PartsLine], WindowsLine = s.Disk.WindowsLine, PartText = StripText };

    private static string StripText(Partition p) => $"{string.Join(' ', new[] { p.Letter.Length > 0 ? p.Letter + ":" : "", p.FsText }.Where(x => x.Length > 0))}  {Words.Size(p.Size)}{(p.FreeText.Length > 0 ? ", " + p.FreeText : "")}";

    /// <summary>A disk that can be wiped. While it is confirmed, counted down or wiped, its frame is red.</summary>
    private DiskCard Card(State s)
    {
        var busy = s.Busy || s.Mode == Mode.Confirm;
        var marked = busy || s.Number == chosen;
        s.Inner = new();
        switch (s.Mode)
        {
            case Mode.Idle: IdleRows(s); break;
            case Mode.Confirm: ConfirmRows(s); break;
            case Mode.Countdown: CountdownRows(s); break;
            case Mode.Running: RunningRows(s); break;
            case Mode.Finished: FinishedRows(s); break;
        }
        var o = Options(s);
        (o.Chosen, o.Accent) = (marked, busy ? Theme.Bad : null);
        s.Card = new(s.Disk.Disk, o);
        s.Card.Add(s.Inner);
        return s.Card;
    }

    private DiskCard OffCard(State s, string why)
    {
        var o = Options(s);
        o.Why = why;
        return s.Card = new(s.Disk.Disk, o);
    }

    private static Row Row(State s, string icon, string text, Brush? colour = null, bool bold = false)
    {
        var r = new Row(icon, text, colour, bold: bold);
        s.Inner.Children.Add(r);
        return r;
    }

    private static void Buttons(State s, params UIElement[] all) => s.Inner.Children.Add(Make.Flow(all));

    private void IdleRows(State s)
    {
        var d = s.Disk;
        var (hpa, dco) = d.Hidden;
        if (hpa > 0 && !s.HpaUnhidden)
        {
            Row(s, "hidden", $"Hidden space: {Words.Size(hpa)} at the end of this disk (HPA). It will be wiped only if you press \"Unhide it first\". The unhide lasts until you switch the PC off.", Theme.Warn);
            Buttons(s, Make.Button("Unhide it first", "hidden", () => Unhide(s)));
        }
        if (dco > 0) Row(s, "hidden", $"Hidden space: {Words.Size(dco)} more (DCO). Viper cannot unhide this part, so it will NOT be wiped. This is written in the certificate.", Theme.Warn);
        if (d.Ata is { SecurityFrozen: true } && s.Method.Length == 0)
        {
            Row(s, "warn", "This drive is \"frozen\": the PC locked its own erase command at start-up. You can: (1) wipe it in another PC; (2) on a desktop PC, unplug the drive's power cable and plug it in again while the PC is running, then press Check again (some motherboards cannot do this safely); or (3) overwrite it, below.", Theme.Warn);
            Buttons(s, Make.Button("Check again", "refresh", LookAgain));
        }
        if (d.IsFlash && s.Method.Length == 0)
        {
            var why = s.Methods.Note switch { "usb" => "The drive's own erase does not work through this USB case.", "all-blocked" => "This drive's own erase is blocked (see above).", _ => "This drive did not offer its own erase." };
            Row(s, "warn", why + " You can still overwrite it, but part of an SSD (its hidden spare space) is not reached, so some old data may survive. For a full erase, remove the drive from the case or try another PC.", Theme.Bad);
            Buttons(s, Make.Button("Overwrite anyway", "warn", () => { s.Method = "random-ssd"; Build(); }, iconColour: Theme.Bad));
            return;
        }
        Row(s, "method", "Wipe method:  " + WipeMethods.Name(s.Method));
        if (s.Method == "random-ssd") Row(s, "warn", "Overwrite only: the hidden spare space inside the drive is not reached. The certificate says so.", Theme.Bad);
        if (WipeMethods.IsFirmware(s.Method)) Row(s, "find", "Checked: Viper reads a sample of the disk before and after the erase; none of it may come back unchanged.", Theme.TextDim);
        else
        {
            s.Inner.Children.Add(Make.Tick("Check every sector afterwards (doubles the time). A sample is always checked.", s.FullCheck, on => s.FullCheck = on).At(26, 3, 0, 3));
        }
        // One countdown on the screen at a time. A running wipe greys nothing: two disks can be wiped at once.
        var other = Counting;
        if (other >= 0) Row(s, "clock", $"Disk {other} is counting down. Wipe is off here until that countdown ends or you press STOP.", Theme.TextDim);
        var wipe = Make.Button("Wipe this disk...", "viper", () => Confirm(s), on: other < 0);
        LookButton change = null!;
        change = Make.Button("Change method", "method", () => MethodMenu(change, s));
        Buttons(s, wipe, change);
    }

    /// <summary>The disk that counts down, or -1.</summary>
    private int Counting => cards.Values.FirstOrDefault(s => s.Mode == Mode.Countdown)?.Number ?? -1;

    private void MethodMenu(UIElement under, State s)
    {
        var menu = new ContextMenu { PlacementTarget = under, Placement = PlacementMode.Bottom };
        foreach (var id in s.Methods.Firmware.Concat(s.Methods.Overwrite))
        {
            var blocked = s.Methods.Blocked.GetValueOrDefault(id, "");
            var name = WipeMethods.Name(id) + (blocked.Length > 0 ? $"   (blocked: the drive is {blocked})" : "") + (id == s.Method ? "   (chosen)" : "");
            var item = new MenuItem { Header = new Row(WipeMethods.IsFirmware(id) ? "method" : id == "random-ssd" ? "warn" : "viper", name) { Margin = new(0) }, IsEnabled = blocked.Length == 0 };
            item.Click += (_, _) => { s.Method = id; Build(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void Confirm(State s)
    {
        if (!storage.IsTest && !Pc.IsAdmin) { Say("Viper needs administrator rights to wipe a disk. Close Viper, press Restart as administrator in Disk Generalmajor, and open Viper again.", Theme.Bad); return; }
        if (InUse.Writing(s.Disk.Disk) is { Length: > 0 } busy) { Build(); Say(Words.Refusal(s.Number, "wipe", busy), Theme.Bad); return; }
        if (Counting is >= 0 and var n && n != s.Number) { Say($"Disk {n} is counting down. Wait until it ends or press STOP there.", Theme.Bad); return; }
        s.Typed = "";
        s.Consent.Stop();
        Show(s, Mode.Confirm);
        s.Card!.IntoView();
        s.Code?.Focus();
    }

    private void ConfirmRows(State s)
    {
        var d = s.Disk;
        Row(s, "warn", $"Wipe {d.Line}? Every file on it will be erased. This cannot be undone. Method: {WipeMethods.Name(s.Method)}.{(WipeMethods.IsFirmware(s.Method) ? " Once the drive has started to erase itself, you cannot stop it." : "")}", Theme.Bad, bold: true);
        foreach (var (role, text) in d.Foreign) Row(s, "role-" + role, text, Theme.Amber);
        if (d.IdWeak) Row(s, "warn", "This disk reports no serial number. Viper knows it by its model, size and partitions. Do not plug disks in or out until the wipe has started.", Theme.Warn);
        if (!WipeDisks.CertKept(storage, WipeDisks.CertDir(storage))) Row(s, "log", NoStick, Theme.Warn);
        Row(s, "serial", $"{(s.Consent.FromSerial ? "To go ahead, type the last 6 characters of its serial (also on the drive's label):" : "This disk has no usable serial. To go ahead, type this code:")}   {s.Consent.Code}", Theme.Gold);
        var box = s.Code = Make.Input("", 160).At(26, 4, 0, 4);
        Theme.Mono.On(box);
        box.CharacterCasing = CharacterCasing.Upper;
        s.Inner.Children.Add(box);
        var go = Make.Button("Wipe this disk", "viper", () => Count(s), on: false);
        Buttons(s, go, Make.Button("Cancel", "close", () => { s.Consent.Stop(); Show(s, Mode.Idle); }));
        box.TextChanged += (_, _) =>
        {
            s.Typed = box.Text;
            go.Danger = go.IsEnabled = s.Consent.Type(box.Text);
        };
        // Kept when the list is drawn again, and checked again.
        if (s.Typed.Length > 0) box.Text = s.Typed;
    }

    private void Count(State s)
    {
        if (!s.Consent.StartCountdown()) return;
        Show(s, Mode.Countdown);
        s.Card!.IntoView();
        timer.Start();
    }

    private static string CountText(State s, int left)
    {
        var computer = s.Disk.Windows.Select(w => w.ComputerName.Trim()).FirstOrDefault(n => n.Length > 0);
        var who = string.Join(", ", new[] { s.Disk.Disk.Model.Trim(), computer is null ? "" : "Windows " + computer }.Where(x => x.Length > 0));
        return $"Wiping disk {s.Number}{(who.Length > 0 ? $" ({who})" : "")} in {left} second{(left != 1 ? "s" : "")}...";
    }

    private void CountdownRows(State s)
    {
        s.Count = Row(s, "clock", CountText(s, s.Consent.Left), Theme.Amber);
        Theme.Head.On(s.Count.Words);
        var stop = new LookButton("STOP", "stop", () => Stopped(s), Theme.IsLight ? Brushes.White : Theme.SlateDark, Theme.Head) { Loud = true, Width = 200, Height = 48 };
        Buttons(s, stop);
        Row(s, "info", "Press STOP to stop. Nothing is written until the count reaches zero.", Theme.TextDim);
    }

    private void Stopped(State s)
    {
        if (s.Mode != Mode.Countdown) return;
        s.Consent.Stop();
        Show(s, Mode.Idle);
        Say($"Disk {s.Number}: stopped in the countdown. Nothing was written.", Theme.Good);
    }

    /// <summary>The count has reached zero. The engine runs every check again before it opens the disk.</summary>
    private void Start(State s)
    {
        s.Note = "";
        if (InUse.Writing(s.Disk.Disk) is { Length: > 0 } busy)
        {
            s.Consent.Stop();
            Show(s, Mode.Idle);
            Say($"Disk {s.Number}: NOT wiped, nothing was written. {busy}", Theme.Bad);
            return;
        }
        s.CertPath = WipeDisks.CertPath(storage, s.Disk);
        (s.Status, s.Wipe) = (null, new(new(s.Disk, s.Method, s.Consent, s.CertPath) { FullCheck = s.FullCheck, HpaUnhidden = s.HpaUnhidden }));
        s.Wipe.Start();
        Show(s, Mode.Running);
    }

    private void RunningRows(State s)
    {
        Row(s, "viper", "Wiping: " + WipeMethods.Name(s.Method), Theme.Amber, bold: true);
        s.Phase = Row(s, "clock", "Starting...");
        s.Inner.Children.Add(s.Bar = new Bar());
        s.Info = Row(s, "info", "", Theme.TextDim);
        s.Stop = Make.Button($"Stop disk {s.Number}", "stop", () => StopWipe(s), iconColour: Theme.Bad);
        Buttons(s, s.Stop);
        Progress(s);
    }

    private static void Progress(State s)
    {
        if (s is not { Status: { } now, Phase: { } phase, Bar: { } bar, Info: { } info, Stop: { } stop }) return;
        phase.Said = now.Phase;
        bar.Show(now.Pct / 100.0);
        var bits = new List<string> { now.Pct + "%" };
        if (s.Wipe is { } w) bits.Add("running " + Wipe.Duration((DateTime.Now - w.Started).TotalSeconds));
        if (now.Eta >= 0) bits.Add($"about {Wipe.Duration(now.Eta)} left");
        if (now.Speed > 0) bits.Add(now.Speed + " MB/s");
        info.Said = string.Join(",  ", bits) + (now.CanStop ? "" : ".  The drive is erasing itself: this cannot be stopped. Do not switch the PC off.");
        stop.Show(now.CanStop);
    }

    /// <summary>While a question is open no STOP button can be pressed, so nothing may count down behind it.</summary>
    private bool Question(string title, string[] lines, string ok, string cancel = "Cancel")
    {
        foreach (var s in cards.Values.Where(s => s.Mode == Mode.Countdown).ToList())
        {
            s.Consent.Stop();
            lines = [.. lines, $"The countdown of disk {s.Number} was stopped, because its STOP button cannot be pressed while this question is open. Nothing was written to it."];
            Show(s, Mode.Idle);
        }
        return Asked(title, lines, ok, cancel);
    }

    /// <summary>A question with the words on its buttons.</summary>
    private bool Asked(string title, string[] lines, string ok, string cancel = "Cancel")
    {
        var d = Dialog(title, 480, "footgun");
        var page = Ask.Page(d);
        foreach (var line in lines) page.Children.Add(Make.Label(line).At(0, 0, 0, 7));
        var (o, _) = Ask.Buttons(d, page, ok, cancel, "ok", "close");
        FocusManager.SetFocusedElement(d, o);
        return Ask.Show(d, this);
    }

    private void StopWipe(State s)
    {
        if (s.Mode != Mode.Running) return;
        if (!Question("Stop the wipe", [$"Stop wiping disk {s.Number} ({s.Disk.Disk.Model}, {Words.Size(s.Disk.Disk.Size)})?", "What is already overwritten is lost. What is not yet overwritten can still be read, so the disk is NOT wiped. To wipe it, start again from the beginning. The certificate says that it is not wiped."], "Stop the wipe", "Keep wiping")) return;
        s.Wipe?.Stop();
        if (s.Phase is { } p) p.Said = "Stopping at the next block...";
    }

    private void FinishedRows(State s)
    {
        var now = s.Status ?? new(State: "", Message: "The wipe ended without a report.");
        var (icon, colour) = now.State switch { "done" => ("ok", Theme.Good), "stopped" => ("warn", Theme.Warn), _ => ("bad", Theme.Bad) };
        Row(s, icon, $"{now.Result}:  {now.Message}", colour, bold: true);
        if (s.CertPath.Length > 0)
        {
            Row(s, "log", "Certificate: " + s.CertPath, Theme.TextDim);
            if (!WipeDisks.CertKept(storage, s.CertPath)) Row(s, "warn", NoStick, Theme.Warn);
        }
        if (s.Note.Length > 0) Row(s, "info", s.Note, Theme.TextDim);
        var all = new List<LookButton> { Make.Button("Open the certificate", "log", () => OpenCertificate(s)) };
        if (now.State == "done") all.Add(Make.Button("Make it usable", "plus", () => Usable(s)));
        if (now.Refused && s.Disk.IsFlash) all.Add(Make.Button("Overwrite anyway", "warn", () => { s.Method = "random-ssd"; Show(s, Mode.Idle); }, iconColour: Theme.Bad));
        all.Add(Make.Button("Back to the disk list", "back", () => { Unfold(); LookAgain(); }));
        Buttons(s, [.. all]);
    }

    private void OpenCertificate(State s)
    {
        if (!File.Exists(s.CertPath)) { Say("The certificate is not there.", Theme.Bad); return; }
        const string dossier = @"X:\Program Files\Dossier\dossier.exe";
        try { Process.Start(File.Exists(dossier) ? new ProcessStartInfo(dossier, ["edit", s.CertPath]) : new ProcessStartInfo("notepad.exe", [s.CertPath]))?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { Say("Could not open the certificate: " + e.Message, Theme.Bad); }
    }

    private async void Usable(State s)
    {
        if (!Question("Make it usable", [$"Disk {s.Number} ({s.Disk.Disk.Model}, {Words.Size(s.Disk.Disk.Size)}) will be set up as one empty NTFS partition named \"Wiped {DateTime.Now:yyyy-MM-dd}\" (GPT partition table).", "The disk is already wiped, so nothing more is lost."], "Make it usable")) return;
        if (s.Wipe is null) return;
        (bool Ok, string Text) made;
        (page.Root.IsEnabled, making) = (false, true);
        Say($"Making disk {s.Number} usable...");
        try { made = await Task.Run(s.Wipe.MakeUsable); }
        finally { (page.Root.IsEnabled, making) = (true, false); }
        var (ok, text) = made;
        if (!ok) { Say(text, Theme.Bad); return; }
        s.Note = text;
        Show(s, Mode.Finished);
        Say("");
    }

    private void Unhide(State s)
    {
        var (ok, text) = HiddenArea.Unhide(s.Disk);
        if (!ok) { Say(text, Theme.Bad); return; }
        if (s.Disk.Fake)
        {
            (s.HpaUnhidden, s.Note) = (true, "Test disk: the HPA would now be unhidden.");
            Show(s, Mode.Idle);
            return;
        }
        LookAgain();
        if (cards.TryGetValue(s.Number, out var now)) now.HpaUnhidden = true;
        Build();
        Say(text, Theme.Good);
    }

    // ---------------------------------------------------------------- countdowns and running wipes

    private void Tick()
    {
        foreach (var s in cards.Values.ToList())
        {
            if (s.Mode == Mode.Countdown)
            {
                if (s.Consent.Left <= 0) Start(s);
                else if (s.Count is { } l) l.Said = CountText(s, s.Consent.Left);
            }
            else if (s is { Mode: Mode.Running, Wipe: { } w })
            {
                var ended = w.Ended;
                s.Status = w.Status;
                if (!ended) { Progress(s); continue; }
                Show(s, Mode.Finished);
                Say($"Disk {s.Number}: {(s.Status.Result.Length > 0 ? s.Status.Result : "ended")}.", s.Status.State == "done" ? Theme.Good : Theme.Bad);
            }
        }
        if (!cards.Values.Any(s => s.Busy)) timer.Stop();
    }

    protected override bool MayClose(bool windowsEnds)
    {
        if (making) return false;
        // Closing during a countdown never starts that wipe.
        foreach (var s in cards.Values.Where(s => s.Mode == Mode.Countdown && !OffScreen).ToList())
        {
            s.Consent.Stop();
            Show(s, Mode.Idle);
        }
        var n = cards.Values.Count(s => s.Mode == Mode.Running);
        return n == 0 || OffScreen || Asked("Wipes are running",
            [$"{n}{(n == 1 ? " wipe is still running." : " wipes are still running.")}", "They carry on in the background and still write their certificates, but you will not see them finish. Do not switch the PC off."], "Close anyway");
    }

    // ---------------------------------------------------------------- pictures

    /// <summary>One card in a made-up state. Nothing is started.</summary>
    public async Task Prepare(Launch l)
    {
        if (!storage.IsTest) return;
        var asked = int.TryParse(l.Select, out var n) ? n : chosen;
        if ((cards.GetValueOrDefault(asked) ?? cards.Values.FirstOrDefault(x => x.Disk.Refuse.Count == 0)) is not { } s) return;
        switch (l.State)
        {
            case "confirm":
                s.Typed = s.Consent.Code[..4];
                Show(s, Mode.Confirm);
                break;
            case "countdown":
                Show(s, Mode.Countdown);
                s.Count!.Said = CountText(s, 7);
                break;
            case "running" or "ask-stop":
                s.Status = new("writing", "Writing random data", 41, 182, 4500);
                Show(s, Mode.Running);
                break;
            case "done" or "ask-usable":
                (s.CertPath, s.Status) = ($@"D:\ianitorpe\logs\footgun-disk{s.Number}-example.txt", new("done", Result: "WIPED", Message: "Wiped in 0:42. Sample: 256 of 256 places held data before the erase; none of them came back unchanged. PASSED."));
                Show(s, Mode.Finished);
                break;
            case "refused":
                (s.CertPath, s.Status) = ($@"D:\ianitorpe\logs\footgun-disk{s.Number}-example.txt", new("failed", Result: "NOT WIPED (the drive refused its own erase)", Message: "The drive refused Sanitize (The request is not supported, status 255).", Refused: true));
                Show(s, Mode.Finished);
                break;
        }
        Settle();
        if ((l.State is not ("" or "list") || l.Select.Length > 0) && s.Card is { } c) c.IntoView();
        if (l.State == "ask-stop") StopWipe(s);
        if (l.State == "ask-usable") Usable(s);
        await Task.Delay(100);
    }
}
