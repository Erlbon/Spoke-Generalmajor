using System.Windows;
using System.Windows.Controls;
using Generalmajor.Engine;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>A folder or a file in the list of what was found: its tick, its name, its size and its time.</summary>
internal sealed class SalvageItem : TreeViewItem
{
    private readonly SalvageTree tree;
    private readonly CheckBox tick = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Center };

    public SalvageNode Node { get; }

    public SalvageItem(SalvageTree tree, SalvageNode node, Action<SalvageNode, bool> ticked)
    {
        (this.tree, Node) = (tree, node);
        RodaLanguage.SetKeep(this, true);
        SetResourceReference(StyleProperty, typeof(TreeViewItem));
        System.Windows.Automation.AutomationProperties.SetName(this, Named);
        Tick();
        void Changed(object sender, RoutedEventArgs e)
        {
            // Not when Tick() shows what the tree has.
            if (tick.IsChecked != tree.Checked(node)) ticked(node, tick.IsChecked == true);
        }
        tick.Checked += Changed;
        tick.Unchecked += Changed;
        // Read when it is opened.
        if (node.IsDir) Items.Add("...");
    }

    /// <summary>A name that was found stays as it is; a partition's and a lost one's come with the program's own words.</summary>
    private string Named => Node.Flags == "P" || Node.IsLost ? RodaLanguage.Text(tree.Text(Node)) : tree.Text(Node);

    public void Tick() => tick.IsChecked = tree.Checked(Node);

    /// <summary>Only the lines that come into view are made: a disk holds many files.</summary>
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Header is not null) return;
        var n = Node;
        var icon = n.Flags == "P" ? "drive" : n.IsLost ? "lost" : n.IsDir ? "folder" : n.Kind switch { FileKind.Pictures => "picture", FileKind.Documents => "file", FileKind.Video => "video", _ => "other" };
        var picture = Icons.Picture(icon, n.NameOnly ? Theme.Bad : n.IsDir ? Theme.Amber : Theme.TextDim, 16).At(0, 0, 6, 0);
        static TextBlock Column(string text, double width, TextAlignment align) => new() { Text = text, Width = width, TextAlignment = align, Foreground = Theme.TextDim };
        var (size, time) = (Column(Words.Size(tree.Bytes(n)), 85, TextAlignment.Right), Column(n.Time, 146, TextAlignment.Left).At(10, 0, 0, 0));
        foreach (var right in new[] { time, size }) DockPanel.SetDock(right, Dock.Right);
        Header = new DockPanel
        {
            Margin = new(0, 1, 0, 1),
            Children = { tick, picture, time, size, new TextBlock { Text = Named, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = n.NameOnly ? Theme.Bad : n.IsLost ? Theme.Gold : Theme.Text } },
        };
    }
}
