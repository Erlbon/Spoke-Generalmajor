using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>The questions.</summary>
internal static class Ask
{
    /// <summary>Tests and pictures: draws each question here and answers it with "no", so that nothing runs.</summary>
    public static Action<ToolWindow>? Picture { get; set; }

    public static bool Show(ToolWindow d, Window? owner)
    {
        d.Owner = owner;
        if (Picture is null) return d.ShowDialog() == true;
        d.Show();
        d.Settle();
        Picture(d);
        d.Close();
        return false;
    }

    /// <summary>The two buttons at the foot of a question. The first answers yes; Esc is the second.</summary>
    public static (LookButton Ok, LookButton Cancel) Buttons(ToolWindow d, StackPanel page, string ok, string cancel = "Cancel", string okIcon = "", string cancelIcon = "", bool cancelDefault = false)
    {
        var o = new LookButton(ok, okIcon) { MinWidth = 100, IsDefault = !cancelDefault, HorizontalContentAlignment = HorizontalAlignment.Center };
        // Pictures show the window without ShowDialog, and then it has no answer to give.
        o.Click += (_, _) => d.DialogResult = true;
        var c = new LookButton(cancel, cancelIcon) { MinWidth = 100, IsCancel = true, IsDefault = cancelDefault, Margin = new(0, 4, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Center };
        page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0), Children = { o, c } });
        return (o, c);
    }

    public static StackPanel Page(ToolWindow d)
    {
        var page = new StackPanel { Margin = new(18, 14, 18, 14) };
        d.Body = page;
        return page;
    }

    /// <param name="type">What must be typed first, exactly.</param>
    public static bool Confirm(Window? owner, string title, IEnumerable<string> lines, string type = "", string ok = "Proceed", bool cancelDefault = false)
    {
        var d = ToolWindow.Dialog(title, 480);
        var page = Page(d);
        page.Children.Add(Make.Label(title, font: Theme.UiBold, colour: Theme.Amber).At(0, 0, 0, 8));
        foreach (var line in lines)
        {
            var l = Make.Label(line).At(0, 0, 0, 7);
            if (line.StartsWith("WARNING:", StringComparison.Ordinal) || line.StartsWith("To look first:", StringComparison.Ordinal) || line.StartsWith("Partition ", StringComparison.Ordinal) && line.Contains(": WARNING:")) l.Foreground = Theme.Amber;
            else if (line.StartsWith("The partition table is saved first", StringComparison.Ordinal) || line.StartsWith("The table as it is now is saved first", StringComparison.Ordinal)) l.Foreground = Theme.TextDim;
            page.Children.Add(l);
        }
        TextBox? box = null;
        if (type.Length > 0)
        {
            page.Children.Add(Make.Label("To go ahead, type:  " + type, colour: Theme.Gold).At(0, 6, 0, 4));
            page.Children.Add(box = Make.Input("", 220));
        }
        var (o, c) = Buttons(d, page, ok, cancelDefault: cancelDefault);
        if (box is not null)
        {
            o.IsEnabled = false;
            box.TextChanged += (_, _) => o.IsEnabled = box.Text == type;
        }
        FocusManager.SetFocusedElement(d, cancelDefault ? c : box ?? (IInputElement)o);
        return Show(d, owner);
    }

    /// <summary>Null: cancelled.</summary>
    public static string? Text(Window? owner, string title, string prompt, string text = "")
    {
        if (Picture is not null) return text;
        var d = ToolWindow.Dialog(title, 400);
        var page = Page(d);
        page.Children.Add(Make.Label(prompt).At(0, 0, 0, 10));
        var box = Make.Input(text, 200);
        page.Children.Add(box);
        Buttons(d, page, "OK");
        box.SelectAll();
        FocusManager.SetFocusedElement(d, box);
        return Show(d, owner) ? box.Text : null;
    }

    /// <summary>One of a list, the first ticked. -1: cancelled.</summary>
    public static int Choose(Window? owner, string title, string heading, string note, IReadOnlyList<string> items, string ok = "Next")
    {
        var d = ToolWindow.Dialog(title, 540);
        var page = Page(d);
        page.Children.Add(Make.Label(heading, font: Theme.UiBold, colour: Theme.Amber).At(0, 0, 0, 8));
        page.Children.Add(Make.Label(note, dim: true).At(0, 0, 0, 10));
        var radios = new List<RadioButton>();
        foreach (var t in items.Take(12))
        {
            var r = new RadioButton { Content = Make.Label(t), IsChecked = radios.Count == 0, Margin = new(0, 3, 0, 3) };
            page.Children.Add(r);
            radios.Add(r);
        }
        if (items.Count > 12) page.Children.Add(Make.Label($"({items.Count - 12} older ones not shown)", dim: true));
        Buttons(d, page, ok);
        FocusManager.SetFocusedElement(d, radios.FirstOrDefault());
        if (Picture is not null) { Show(d, owner); return 0; }
        return Show(d, owner) ? radios.FindIndex(r => r.IsChecked == true) : -1;
    }

    /// <summary>Ianitor's own folder picker. Null: cancelled.</summary>
    public static string? Folder(Window? owner, string title, string note = "", string start = "")
    {
        if (Picture is not null) return null;
        var f = new ToolWindow(title, 600, 560) { ShowInTaskbar = false, Owner = owner, WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
        var page = new DockPanel { Margin = new(16, 12, 16, 12) };
        f.Body = page;
        void Put(FrameworkElement e, Dock side)
        {
            DockPanel.SetDock(e, side);
            page.Children.Add(e);
        }
        Put(Make.Heading(title), Dock.Top);
        Put(Make.Label(note.Length > 0 ? note : "Choose a drive and a folder, or type the path. Press New folder to make a folder inside the one you chose.", dim: true).At(0, 4, 0, 8), Dock.Top);
        var ok = new LookButton("Use this folder", "ok") { IsDefault = true };
        var make = new LookButton("New folder", "new");
        Put(Make.Beside(make, new StackPanel { Orientation = Orientation.Horizontal, Children = { ok, new LookButton("Cancel", "close") { IsCancel = true, Margin = new(0, 4, 0, 4) } } }), Dock.Bottom);
        make.HorizontalAlignment = HorizontalAlignment.Left;
        var msg = Make.Label("", colour: Theme.Bad).At(0, 6, 0, 4);
        Put(msg, Dock.Bottom);
        var box = new TextBox();
        Put(new DockPanel { Margin = new(0, 8, 0, 0), Children = { Make.Label("Folder:").At(0, 3, 8, 0), box } }, Dock.Bottom);
        var tree = new TreeView();
        // The folder it opens on may be far down.
        VirtualizingPanel.SetIsVirtualizing(tree, false);
        page.Children.Add(tree);

        static StackPanel Named(string icon, UIElement name) => new() { Orientation = Orientation.Horizontal, Margin = new(0, 2, 4, 2), Children = { Icons.Picture(icon, size: 16), name } };
        static TreeViewItem Node(string text, string path, string icon)
        {
            var name = Make.Label(text).At(6, 0, 0, 0);
            RodaLanguage.SetKeep(name, icon == "folder");
            var t = new TreeViewItem { Header = Named(icon, name), Tag = path };
            // Read when it is opened.
            t.Items.Add("...");
            return t;
        }
        static void Kids(TreeViewItem t)
        {
            t.Items.Clear();
            try
            {
                foreach (var d in Directory.GetDirectories((string)t.Tag).Order(StringComparer.OrdinalIgnoreCase))
                    if (Path.GetFileName(d) is var leaf && !leaf.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) && leaf != "System Volume Information") t.Items.Add(Node(leaf, d, "folder"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        static void Open(TreeViewItem t)
        {
            if (t.Items is [string]) Kids(t);
            t.IsExpanded = true;
        }

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                tree.Items.Add(Node($"{d.Name[..1]}:{(d.VolumeLabel.Length > 0 ? "  " + d.VolumeLabel : "")}  ({Math.Round(d.AvailableFreeSpace / (double)(1 << 30), 1).ToString(CultureInfo.InvariantCulture)} GB free)", d.Name, "drive"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        TreeViewItem? made = null;
        string? picked = null;
        tree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, e) => Open((TreeViewItem)e.OriginalSource)));
        tree.SelectedItemChanged += (_, _) => { if (tree.SelectedItem is TreeViewItem t) (box.Text, msg.Text) = ((string)t.Tag, ""); };

        void Rename(TreeViewItem item)
        {
            var old = (string)item.Tag;
            var name = new TextBox { Text = Path.GetFileName(old), MinWidth = 160, MinHeight = 0, Margin = new(6, 0, 0, 0), Padding = new(2, 0, 2, 0) };
            item.Header = Named("folder", name);
            var open = true;
            void Done(bool keep)
            {
                if (!open) return;
                open = false;
                var to = name.Text.Trim();
                if (keep && to != Path.GetFileName(old))
                {
                    if (to.Length == 0 || to.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) msg.Text = @"A folder name cannot hold \ / : * ? "" < > |";
                    else
                    {
                        var now = Path.Combine(Path.GetDirectoryName(old)!, to);
                        try { Directory.Move(old, now); (item.Tag, box.Text, msg.Text) = (now, now, ""); }
                        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { msg.Text = "Could not rename it: " + x.Message; }
                    }
                }
                var kept = Make.Label(Path.GetFileName((string)item.Tag)).At(6, 0, 0, 0);
                RodaLanguage.SetKeep(kept, true);
                item.Header = Named("folder", kept);
            }
            name.LostKeyboardFocus += (_, _) => Done(true);
            name.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                Done(e.Key == Key.Enter);
                item.Focus();
            };
            name.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        }
        // Only the folder just made may be renamed here.
        tree.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (made is { IsSelected: true, Header: StackPanel { Children: [_, TextBlock name] } } && name.IsMouseOver) { e.Handled = true; Rename(made); }
        };
        make.Click += (_, _) =>
        {
            if (tree.SelectedItem is not TreeViewItem { Tag: string at } t) { msg.Text = "Choose the drive or folder where the new folder should go."; return; }
            var fresh = Path.Combine(at, RodaLanguage.Text("New folder"));
            var p = fresh;
            for (var i = 2; Directory.Exists(p); i++) p = $"{fresh} ({i})";
            try { Directory.CreateDirectory(p); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { msg.Text = "Could not make a folder there: " + x.Message; return; }
            Kids(t);
            t.IsExpanded = true;
            made = t.Items.OfType<TreeViewItem>().FirstOrDefault(k => (string)k.Tag == p);
            if (made is not null) { made.IsSelected = true; Rename(made); made.IntoView(); }
            msg.Text = "";
        };
        ok.Click += (_, _) =>
        {
            var p = box.Text.Trim().Trim('"');
            if (p.Length == 0) { msg.Text = "Choose a folder, or type its path."; return; }
            if (p is [_, ':']) p += '\\';
            if (p is not [var l, ':', '\\', ..] || !char.IsAsciiLetter(l)) { msg.Text = @"Type the whole path, with the drive letter (for example E:\Recovered)."; return; }
            if (!Directory.Exists(p))
            {
                if (!Confirm(f, title, [$"The folder {p} does not exist. Create it?"], ok: "Create")) return;
                try { Directory.CreateDirectory(p); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { msg.Text = "Could not make it: " + x.Message; return; }
            }
            picked = Path.GetFullPath(p);
            f.Close();
        };
        f.Loaded += (_, _) =>
        {
            if (start.Length == 0 || !Directory.Exists(start) || tree.Items.OfType<TreeViewItem>().FirstOrDefault(t => start.StartsWith((string)t.Tag, StringComparison.OrdinalIgnoreCase)) is not { } at) return;
            foreach (var part in start[((string)at.Tag).Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                Open(at);
                if (at.Items.OfType<TreeViewItem>().FirstOrDefault(k => Path.GetFileName((string)k.Tag).Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next) break;
                at = next;
            }
            at.IsSelected = true;
            at.IntoView();
            box.Text = start;
        };
        f.ShowDialog();
        return picked;
    }

    /// <summary>Windows' own "open". Null: cancelled.</summary>
    public static string? Open(Window? owner, string title, string filter)
    {
        var d = new OpenFileDialog { Title = RodaLanguage.Text(title), Filter = RodaLanguage.Text(filter) };
        return d.ShowDialog(owner) == true ? d.FileName : null;
    }

    /// <summary>Windows' own "save as". Null: cancelled.</summary>
    public static string? SaveAs(Window? owner, string title, string name, string filter = "Text file (*.txt)|*.txt", string folder = "")
    {
        var d = new SaveFileDialog { Title = RodaLanguage.Text(title), Filter = RodaLanguage.Text(filter), FileName = name, RestoreDirectory = true, InitialDirectory = folder };
        return d.ShowDialog(owner) == true ? d.FileName : null;
    }
}
