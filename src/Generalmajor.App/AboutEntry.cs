using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>
/// The top of About, as an entry in a dictionary: the word, where it comes from, what it means, and what the program is.
/// Every Spoke's About is made this way: Spoke-Sincere's docs\SPOKE-TEMPLATE.md.
/// </summary>
internal sealed class AboutEntry : DockPanel
{
    private const double IconSize = 48;

    private static readonly FontFamily georgia = new("Georgia");
    private static readonly Face wordFont = new(georgia, 37, FontWeights.Bold), originFont = new(georgia, 15, FontWeights.Normal),
        meaningFont = new(georgia, 17, FontWeights.Normal), numberFont = new(georgia, 17, FontWeights.Bold);

    /// <param name="word">With a raised dot between its syllables.</param>
    public AboutEntry(string word, string origin, params string[] meanings)
    {
        var icon = new Image { Source = WindowIcon.Picture(Theme.IsLight, IconSize), Width = IconSize, Height = IconSize, VerticalAlignment = VerticalAlignment.Top, Margin = new(16, 8, 0, 0) };
        SetDock(icon, Dock.Right);
        Children.Add(icon);

        var text = new StackPanel();
        Children.Add(text);
        var name = Make.Label(word, font: wordFont);
        (name.Foreground, name.Margin) = (Theme.WhiteWarm, new(0, 8, 0, 2));
        var from = Make.Label(origin, dim: true, font: originFont);
        (from.FontStyle, from.Margin) = (FontStyles.Italic, new(0, 0, 0, 22));
        text.Children.Add(name);
        text.Children.Add(from);
        for (var i = 0; i < meanings.Length; i++)
        {
            var number = Make.Label($"{i + 1}", font: numberFont);
            (number.Foreground, number.Width) = (Theme.WhiteWarm, 30);
            var meaning = Make.Label(meanings[i], font: meaningFont);
            (meaning.MaxWidth, meaning.HorizontalAlignment) = (600, HorizontalAlignment.Left);
            text.Children.Add(new DockPanel { Margin = new(0, 0, 0, 10), Children = { number, meaning } });
        }
    }
}

/// <summary>Quiet text with links in it: what stands between [ and ] opens the page of that name.</summary>
internal sealed class LinkText : TextBlock
{
    public LinkText(string text, Action<string> open, params (string Name, string Page)[] pages)
    {
        (TextWrapping, Foreground) = (TextWrapping.Wrap, Theme.TextDim);
        Theme.Ui.On(this);
        foreach (var part in RodaLanguage.Text(text).Split('['))
        {
            var end = part.IndexOf(']');
            if (end >= 0)
            {
                var (name, page) = pages.First(p => RodaLanguage.Text(p.Name) == part[..end]);
                var link = new Hyperlink(new Run(name)) { Foreground = Theme.Amber, TextDecorations = null };
                link.Click += (_, _) => open(page);
                link.MouseEnter += (_, _) => link.TextDecorations = System.Windows.TextDecorations.Underline;
                link.MouseLeave += (_, _) => link.TextDecorations = null;
                Inlines.Add(link);
            }
            Inlines.Add(new Run(part[(end + 1)..]));
        }
    }
}
