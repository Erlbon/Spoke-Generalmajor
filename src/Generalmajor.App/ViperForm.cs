using System.Diagnostics;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Viper, the disk wiper. Nothing is ever chosen for the user: one card and one Wipe button per disk, a typed code, a countdown with STOP. Whether a disk may be written to is decided in the engine (WipeTarget), not here.</summary>
internal sealed class ViperForm : ToolForm, IPictures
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
        public FlowLayoutPanel Inner = new();
        public TextBox? Code;
        public Label? Phase, Info, Count;
        public Panel? Bar;
        public RoundButton? Stop;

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
    private readonly Panel root;
    private readonly Canvas head = new() { BackColor = Theme.Slate, Size = new(600, 52) };
    private readonly Label intro = Make.Label(PlainIntro);
    private readonly FlowLayoutPanel top;
    private readonly ViperRow status = new("info", "", 600) { BackColor = Theme.Slate, Visible = false }, section = new("disk", "Disks", 300, font: Theme.UiBold) { BackColor = Theme.Slate };
    private readonly Canvas list = new() { BackColor = Theme.Slate, Location = new(18, 200) };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private readonly List<Control> trash = [];
    private SortedDictionary<int, State> cards = [];
    private int listWidth;

    // Opened with --disk N. Chosen only means "shown on its own". A refused or changed disk is never chosen, but its greyed card is the one shown.
    private bool firstRead = true;
    private bool making;
    private int chosen = -1, fold = -1;
    private string foldKey = "", changedWhy = "";

    private static int Measure(Launch l, string name, int normal) => int.TryParse(l.Value(name), out var n) ? n : normal;

    public ViperForm(Launch launch) : base("Viper (disk wiper)", Measure(launch, "--width", 900), Measure(launch, "--height", 760), "footgun")
    {
        (this.launch, storage) = (launch, launch.Storage);
        MinimumSize = new(560, 420);
        var page = new ScrollPage(this);
        root = page.Root;
        page.AddFoot("Viper erases a whole disk so nobody can read it again. It either writes over every part of the disk itself, or tells the drive to erase itself. One pass is enough. Every wipe is checked, and a certificate is saved in " + WipeDisks.CertDir(storage) + ".");
        head.Controls.Add(new PictureBox { Size = new(48, 48), Image = ViperIcons.Get("wipe", size: 48), Location = new(0, 2) });
        var (name, what) = (Make.Header("Viper"), Make.Label("Wipe a disk, so nothing on it can be read back.", dim: true));
        (name.Location, what.Location) = (new(58, 2), new(60, 30));
        head.Controls.AddRange(name, what);
        top = ViperMake.Buttons(ViperMake.Button("Look again", "refresh", () => { LookAgain(); Place(); Say("Looked again."); }));
        top.BackColor = Theme.Slate;
        section.Words.ForeColor = Theme.WhiteWarm;
        root.Controls.AddRange(head, intro, top, status, section, list);
        timer.Tick += (_, _) => Tick();
        FormClosed += (_, _) => timer.Dispose();
        root.Resize += (_, _) => Place();
        LookAgain();
        Place();
        if (!storage.IsTest && !Pc.IsAdmin) Say("Viper has no administrator rights, so you can look at the disks but not wipe them. Close Viper, press Restart as administrator in Disk Generalmajor, and open Viper again.", Theme.Bad);
    }

    // ---------------------------------------------------------------- the page

    private void Say(string text, Color? colour = null)
    {
        (status.Words.Text, status.Words.ForeColor, status.Visible) = (text, colour ?? Theme.TextDim, text.Length > 0);
        Place();
    }

    private int CardWidth => Math.Max(408, root.ClientSize.Width - 40);

    private int InnerWidth => CardWidth - 28;

    private void Place()
    {
        var w = Math.Max(400, root.ClientSize.Width - 40);
        var y = 14 + root.AutoScrollPosition.Y;
        head.Location = new(18, y);
        y += head.Height + 6;
        (intro.MaximumSize, intro.Location) = (new(w, 0), new(20, y));
        y += intro.PreferredSize.Height + 8;
        top.Location = new(18, y);
        y += top.PreferredSize.Height + 4;
        if (status.Words.Text.Length > 0)
        {
            status.Words.MaximumSize = new(w - 26, 0);
            status.Size = new(w, Math.Max(22, status.Words.PreferredSize.Height + 2));
            status.Location = new(20, y);
            y += status.Height + 6;
        }
        section.Location = new(20, y);
        y += section.Height + 4;
        list.Location = new(18, y);
        if (CardWidth != listWidth) Build();
    }

    private static string Why(State s) => WipeDisks.Why(s.Disk, s.Mode is not (Mode.Idle or Mode.Confirm));

    /// <summary>Reads every disk again. One that counts down or is being wiped keeps its card.</summary>
    private void LookAgain()
    {
        var cursor = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            var now = new SortedDictionary<int, State>(WipeDisks.Read(storage).ToDictionary(d => d.Number, d => new State(d)));
            foreach (var (n, s) in cards) if (s.Busy) now[n] = s;
            cards = now;
        }
        finally { Cursor.Current = cursor; }
        var (say, colour) = Resolve();
        Intro();
        Build();
        if (say.Length > 0) Say(say, colour);
    }

    private void Intro() => intro.Text = chosen >= 0 ? $"Disk {chosen} was chosen{(launch.From.Length > 0 ? " in " + Words.Tool(launch.From) : "")}. Compare the model, serial, size and partitions on its card with the real drive. {Safe}" : PlainIntro;

    private void Unfold() => (chosen, fold, foldKey, changedWhy) = (-1, -1, "", "");

    /// <summary>At the first look, the disk the sender asked for; at each later one, whether it is still that disk and may still be wiped. If not, nothing is chosen any more.</summary>
    private (string Text, Color Colour) Resolve()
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
        var focus = cards.Values.FirstOrDefault(s => s.Code is { Focused: true });
        list.SuspendLayout();
        // Thrown away after the click that caused this: its button may be among them.
        trash.AddRange(list.Controls.Cast<Control>());
        list.Controls.Clear();
        foreach (var s in cards.Values) (s.Card, s.Code, s.Phase, s.Info, s.Count, s.Bar, s.Stop) = (null, null, null, null, null, null, null);
        var items = cards.Values.Select(s => (s.Disk.Disk, Why(s) is { Length: > 0 } no ? no : s.Number == fold ? changedWhy : "")).ToList();
        var w = listWidth = CardWidth;
        var y = DiskList.Add(list, w, items, (d, why) => why.Length > 0 ? OffCard(cards[d.Number], why) : Card(cards[d.Number]), empty: items.Count > 0 ? "No disk can be wiped here (see why below)." : "No disks found.", fold: fold, unfold: () =>
        {
            Unfold();
            Intro();
            Build();
            Say("Every disk is shown. Nothing is chosen: pick the disk yourself and compare its card with the real drive.");
        });
        list.Size = new(w, Math.Max(1, y));
        list.ResumeLayout();
        if (focus?.Code is { } box)
        {
            box.Focus();
            box.SelectionStart = box.Text.Length;
        }
        if (trash.Count == 0 || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            foreach (var c in trash) c.Dispose();
            trash.Clear();
        });
    }

    private void Show(State s, Mode mode)
    {
        s.Mode = mode;
        Build();
        Place();
    }

    // ---------------------------------------------------------------- the cards

    private static CardOptions Options(State s) => new() { IdLine = false, Lines = [s.Disk.IdLine, s.Disk.PartsLine], WindowsLine = s.Disk.WindowsLine, PartText = StripText };

    private static string StripText(Partition p) => $"{string.Join(' ', new[] { p.Letter.Length > 0 ? p.Letter + ":" : "", p.FsText }.Where(x => x.Length > 0))}  {Words.Size(p.Size)}{(p.FreeText.Length > 0 ? ", " + p.FreeText : "")}";

    /// <summary>A disk that can be wiped. While it is confirmed, counted down or wiped, its frame is red.</summary>
    private DiskCard Card(State s)
    {
        var busy = s.Busy || s.Mode == Mode.Confirm;
        var marked = busy || s.Number == chosen;
        s.Inner = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.SlateRise, Margin = Padding.Empty };
        switch (s.Mode)
        {
            case Mode.Idle: IdleRows(s); break;
            case Mode.Confirm: ConfirmRows(s); break;
            case Mode.Countdown: CountdownRows(s); break;
            case Mode.Running: RunningRows(s); break;
            case Mode.Finished: FinishedRows(s); break;
        }
        ViperMake.Back(s.Inner, marked ? Theme.SlateSel : Theme.SlateRise);
        var o = Options(s);
        (o.Chosen, o.Accent, o.Buttons) = (marked, busy ? Theme.Bad : null, [s.Inner]);
        s.Card = new(s.Disk.Disk, CardWidth, o);
        // Ianitor's card measures the tick box before it has the window's font.
        if (s.Inner.Controls.OfType<CheckBox>().Any()) s.Card.Height -= 4;
        return s.Card;
    }

    private DiskCard OffCard(State s, string why)
    {
        var o = Options(s);
        o.Why = why;
        return s.Card = new(s.Disk.Disk, CardWidth, o);
    }

    private ViperRow Row(State s, string icon, string text, Color? colour = null, Font? font = null)
    {
        var r = new ViperRow(icon, text, InnerWidth, colour, font);
        s.Inner.Controls.Add(r);
        return r;
    }

    private static void Buttons(State s, params Control[] all) => s.Inner.Controls.Add(ViperMake.Buttons(all));

    private void IdleRows(State s)
    {
        var d = s.Disk;
        var (hpa, dco) = d.Hidden;
        if (hpa > 0 && !s.HpaUnhidden)
        {
            Row(s, "hidden", $"Hidden space: {Words.Size(hpa)} at the end of this disk (HPA). It will be wiped only if you press \"Unhide it first\". The unhide lasts until you switch the PC off.", Theme.Warn);
            Buttons(s, ViperMake.Button("Unhide it first", "hidden", () => Unhide(s)));
        }
        if (dco > 0) Row(s, "hidden", $"Hidden space: {Words.Size(dco)} more (DCO). Viper cannot unhide this part, so it will NOT be wiped. This is written in the certificate.", Theme.Warn);
        if (d.Ata is { SecurityFrozen: true } && s.Method.Length == 0)
        {
            Row(s, "warn", "This drive is \"frozen\": the PC locked its own erase command at start-up. You can: (1) wipe it in another PC; (2) on a desktop PC, unplug the drive's power cable and plug it in again while the PC is running, then press Check again (some motherboards cannot do this safely); or (3) overwrite it, below.", Theme.Warn);
            Buttons(s, ViperMake.Button("Check again", "refresh", LookAgain));
        }
        if (d.IsFlash && s.Method.Length == 0)
        {
            var why = s.Methods.Note switch { "usb" => "The drive's own erase does not work through this USB case.", "all-blocked" => "This drive's own erase is blocked (see above).", _ => "This drive did not offer its own erase." };
            Row(s, "warn", why + " You can still overwrite it, but part of an SSD (its hidden spare space) is not reached, so some old data may survive. For a full erase, remove the drive from the case or try another PC.", Theme.Bad);
            Buttons(s, ViperMake.Button("Overwrite anyway", "warn", () => { s.Method = "random-ssd"; Build(); }, iconColour: Theme.Bad));
            return;
        }
        Row(s, "method", "Wipe method:  " + WipeMethods.Name(s.Method));
        if (s.Method == "random-ssd") Row(s, "warn", "Overwrite only: the hidden spare space inside the drive is not reached. The certificate says so.", Theme.Bad);
        if (WipeMethods.IsFirmware(s.Method)) Row(s, "check", "Checked: Viper reads a sample of the disk before and after the erase; none of it may come back unchanged.", Theme.TextDim);
        else
        {
            var box = new CheckBox { Text = "Check every sector afterwards (doubles the time). A sample is always checked.", AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.SlateRise, Checked = s.FullCheck, Margin = new(22, 2, 0, 2) };
            box.CheckedChanged += (_, _) => s.FullCheck = box.Checked;
            s.Inner.Controls.Add(box);
        }
        // One countdown on the screen at a time. A running wipe greys nothing: two disks can be wiped at once.
        var other = Counting;
        if (other >= 0) Row(s, "clock", $"Disk {other} is counting down. Wipe is off here until that countdown ends or you press STOP.", Theme.TextDim);
        var wipe = ViperMake.Button("Wipe this disk...", "wipe", () => Confirm(s), 34);
        if (other >= 0) (wipe.Enabled, wipe.ForeColor) = (false, Theme.TextDim);
        RoundButton change = null!;
        change = ViperMake.Button("Change method", "method", () => MethodMenu(change, s));
        Buttons(s, wipe, change);
    }

    /// <summary>The disk that counts down, or -1.</summary>
    private int Counting => cards.Values.FirstOrDefault(s => s.Mode == Mode.Countdown)?.Number ?? -1;

    private void MethodMenu(Control under, State s)
    {
        var menu = new ContextMenuStrip { BackColor = Theme.SlateRise, ForeColor = Theme.Text, Font = Theme.Ui };
        foreach (var id in s.Methods.Firmware.Concat(s.Methods.Overwrite))
        {
            var blocked = s.Methods.Blocked.GetValueOrDefault(id, "");
            var item = menu.Items.Add(WipeMethods.Name(id) + (blocked.Length > 0 ? $"   (blocked: the drive is {blocked})" : "") + (id == s.Method ? "   (chosen)" : ""), ViperIcons.Get(WipeMethods.IsFirmware(id) ? "method" : id == "random-ssd" ? "warn" : "wipe"));
            item.Enabled = blocked.Length == 0;
            item.Click += (_, _) => { s.Method = id; Build(); Place(); };
        }
        menu.Show(under, new Point(0, under.Height));
    }

    private void Confirm(State s)
    {
        if (!storage.IsTest && !Pc.IsAdmin) { Say("Viper needs administrator rights to wipe a disk. Close Viper, press Restart as administrator in Disk Generalmajor, and open Viper again.", Theme.Bad); return; }
        if (InUse.Writing(s.Disk.Disk) is { Length: > 0 } busy) { Build(); Say(Words.Refusal(s.Number, "wipe", busy), Theme.Bad); return; }
        if (Counting is >= 0 and var n && n != s.Number) { Say($"Disk {n} is counting down. Wait until it ends or press STOP there.", Theme.Bad); return; }
        s.Typed = "";
        s.Consent.Stop();
        Show(s, Mode.Confirm);
        root.ScrollControlIntoView(s.Card);
        s.Code?.Focus();
    }

    private void ConfirmRows(State s)
    {
        var d = s.Disk;
        Row(s, "warn", $"Wipe {d.Line}? Every file on it will be erased. This cannot be undone. Method: {WipeMethods.Name(s.Method)}.{(WipeMethods.IsFirmware(s.Method) ? " Once the drive has started to erase itself, you cannot stop it." : "")}", Theme.Bad, Theme.UiBold);
        foreach (var (role, text) in d.Foreign) Row(s, "role-" + role, text, Theme.Amber);
        if (d.IdWeak) Row(s, "warn", "This disk reports no serial number. Viper knows it by its model, size and partitions. Do not plug disks in or out until the wipe has started.", Theme.Warn);
        if (!WipeDisks.CertKept(storage, WipeDisks.CertDir(storage))) Row(s, "log", NoStick, Theme.Warn);
        Row(s, "serial", $"{(s.Consent.FromSerial ? "To go ahead, type the last 6 characters of its serial (also on the drive's label):" : "This disk has no usable serial. To go ahead, type this code:")}   {s.Consent.Code}", Theme.Gold);
        var box = s.Code = new() { Size = new(160, 26), Font = Theme.Mono, CharacterCasing = CharacterCasing.Upper, BackColor = Theme.SlateDark, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new(24, 4, 0, 4) };
        s.Inner.Controls.Add(box);
        var go = ViperMake.Button("Wipe this disk", "wipe", () => Count(s), 34);
        (go.Enabled, go.ForeColor) = (false, Theme.TextDim);
        Buttons(s, go, ViperMake.Button("Cancel", "close", () => { s.Consent.Stop(); Show(s, Mode.Idle); }));
        box.TextChanged += (_, _) =>
        {
            s.Typed = box.Text;
            var ok = go.Enabled = s.Consent.Type(box.Text);
            (go.ForeColor, go.Edge) = ok ? (Theme.Bad, Theme.Bad) : (Theme.TextDim, Theme.Line);
        };
        // Kept when the list is drawn again, and checked again.
        if (s.Typed.Length > 0) box.Text = s.Typed;
    }

    private void Count(State s)
    {
        if (!s.Consent.StartCountdown()) return;
        Show(s, Mode.Countdown);
        root.ScrollControlIntoView(s.Card);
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
        s.Count = Row(s, "clock", CountText(s, s.Consent.Left), Theme.Amber, Theme.Head).Words;
        var stop = ViperMake.Button("STOP", "stop", () => Stopped(s), 48, Theme.Bad, 200);
        (stop.Font, stop.ForeColor, stop.Edge) = (Theme.Head, Theme.Bad, Theme.Bad);
        (stop.FlatAppearance.BorderColor, stop.FlatAppearance.BorderSize) = (Theme.Bad, 2);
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
        Row(s, "wipe", "Wiping: " + WipeMethods.Name(s.Method), Theme.Amber, Theme.UiBold);
        s.Phase = Row(s, "clock", "Starting...").Words;
        var bar = s.Bar = new Canvas { Size = new(InnerWidth - 24, 12), BackColor = Theme.SlateDark, Margin = new(24, 4, 0, 4) };
        bar.Paint += (_, e) => Make.Fill(e.Graphics, Theme.Amber, 0, 0, bar.Width * Math.Clamp(s.Status?.Pct ?? 0, 0, 100) / 100, bar.Height);
        s.Inner.Controls.Add(bar);
        s.Info = Row(s, "info", "", Theme.TextDim).Words;
        s.Stop = ViperMake.Button($"Stop disk {s.Number}", "stop", () => StopWipe(s), iconColour: Theme.Bad);
        Buttons(s, s.Stop);
        Progress(s);
    }

    private static void Progress(State s)
    {
        if (s is not { Status: { } now, Phase: { } phase, Bar: { } bar, Info: { } info, Stop: { } stop }) return;
        phase.Text = now.Phase;
        bar.Invalidate();
        var bits = new List<string> { now.Pct + "%" };
        if (s.Wipe is { } w) bits.Add("running " + Wipe.Duration((DateTime.Now - w.Started).TotalSeconds));
        if (now.Eta >= 0) bits.Add($"about {Wipe.Duration(now.Eta)} left");
        if (now.Speed > 0) bits.Add(now.Speed + " MB/s");
        info.Text = string.Join(",  ", bits) + (now.CanStop ? "" : ".  The drive is erasing itself: this cannot be stopped. Do not switch the PC off.");
        stop.Visible = now.CanStop;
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
        return ViperMake.Question(this, title, lines, ok, cancel);
    }

    private void StopWipe(State s)
    {
        if (s.Mode != Mode.Running) return;
        if (!Question("Stop the wipe", [$"Stop wiping disk {s.Number} ({s.Disk.Disk.Model}, {Words.Size(s.Disk.Disk.Size)})?", "What is already overwritten is lost. What is not yet overwritten can still be read, so the disk is NOT wiped. To wipe it, start again from the beginning. The certificate says that it is not wiped."], "Stop the wipe", "Keep wiping")) return;
        s.Wipe?.Stop();
        if (s.Phase is { } p) p.Text = "Stopping at the next block...";
    }

    private void FinishedRows(State s)
    {
        var now = s.Status ?? new(State: "", Message: "The wipe ended without a report.");
        var (icon, colour) = now.State switch { "done" => ("ok", Theme.Good), "stopped" => ("warn", Theme.Warn), _ => ("bad", Theme.Bad) };
        Row(s, icon, $"{now.Result}:  {now.Message}", colour, Theme.UiBold);
        if (s.CertPath.Length > 0)
        {
            Row(s, "log", "Certificate: " + s.CertPath, Theme.TextDim);
            if (!WipeDisks.CertKept(storage, s.CertPath)) Row(s, "warn", NoStick, Theme.Warn);
        }
        if (s.Note.Length > 0) Row(s, "info", s.Note, Theme.TextDim);
        var all = new List<Control> { ViperMake.Button("Open the certificate", "log", () => OpenCertificate(s)) };
        if (now.State == "done") all.Add(ViperMake.Button("Make it usable", "usable", () => Usable(s)));
        if (now.Refused && s.Disk.IsFlash) all.Add(ViperMake.Button("Overwrite anyway", "warn", () => { s.Method = "random-ssd"; Show(s, Mode.Idle); }, iconColour: Theme.Bad));
        all.Add(ViperMake.Button("Back to the disk list", "back", () => { Unfold(); LookAgain(); Place(); }));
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
        (root.Enabled, making) = (false, true);
        Say($"Making disk {s.Number} usable...");
        try { made = await Task.Run(s.Wipe.MakeUsable); }
        finally { (root.Enabled, making) = (true, false); }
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
                else if (s.Count is { } l) l.Text = CountText(s, s.Consent.Left);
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

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (making) { e.Cancel = true; return; }
        // Closing during a countdown never starts that wipe.
        foreach (var s in cards.Values.Where(s => s.Mode == Mode.Countdown && !OffScreen).ToList())
        {
            s.Consent.Stop();
            Show(s, Mode.Idle);
        }
        var n = cards.Values.Count(s => s.Mode == Mode.Running);
        if (n > 0 && !OffScreen && !ViperMake.Question(this, "Wipes are running",
            [$"{n}{(n == 1 ? " wipe is still running." : " wipes are still running.")}", "They carry on in the background and still write their certificates, but you will not see them finish. Do not switch the PC off."], "Close anyway")) e.Cancel = true;
        base.OnFormClosing(e);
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
                s.Count!.Text = CountText(s, 7);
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
        Place();
        await Task.Delay(100);
        if ((l.State is not ("" or "list") || l.Select.Length > 0) && s.Card is { } c) root.ScrollControlIntoView(c);
        if (l.State == "ask-stop") StopWipe(s);
        if (l.State == "ask-usable") Usable(s);
        await Task.Delay(100);
    }
}
