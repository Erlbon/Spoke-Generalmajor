using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>Effigi's own drawings and building blocks.</summary>
internal static class EffigiLook
{
    /// <summary>The logo's teal, for the To disk; a darker one that reads on white.</summary>
    private static readonly SolidColorBrush teal = Palette.Plain(Color.FromRgb(0x31, 0xD0, 0xC6)), tealOnLight = Palette.Plain(Color.FromRgb(0x12, 0x7A, 0x75));

    public static SolidColorBrush Accent(bool isOld) => isOld ? Theme.Amber : Theme.IsLight ? tealOnLight : teal;

    public static LookButton Button(string text, string icon, Brush? colour = null, bool primary = false) => new(text, icon, null, colour) { Hot = primary };

    /// <summary>One of a set: which kind of thing a column holds, and which kind of file is made.</summary>
    public static LookButton Choice(string text, bool view = false) => new(text) { View = view, MinHeight = 28, Margin = new(0, 0, 6, 6) };

    public static TextBlock Dim(string text) => Make.Label(text, dim: true);

    public static string Duration(TimeSpan t)
    {
        var s = (int)Math.Max(0, t.TotalSeconds);
        return s < 60 ? s + " s" : s < 3600 ? $"{s / 60} min {s % 60} s" : $"{s / 3600} h {s % 3600 / 60} min";
    }

    /// <summary>The copy drawn along the foot of the From disk's bar: copied green, unreadable red, still to copy grey.</summary>
    public static void CopyStrip(DrawingContext g, FrameworkElement on, long size, IReadOnlyList<EffigiRun> domain, IReadOnlyList<EffigiRun> good, IReadOnlyList<EffigiRun> bad)
    {
        if (size <= 0) return;
        var (scale, y) = (on.ActualWidth / size, on.ActualHeight - 7);
        void Draw(IReadOnlyList<EffigiRun> runs, Brush colour)
        {
            var done = -1;
            foreach (var r in runs)
            {
                var (x, w) = ((int)(r.Start * scale), Math.Max(1, (int)(r.Length * scale)));
                if (x + w <= done) continue;
                g.Fill(colour, new(x, y, w, 6));
                done = x + w;
            }
        }
        Draw(domain, Theme.TextFaint);
        Draw(EffigiRun.Common(good, domain), Theme.Good);
        Draw(EffigiRun.Common(bad, domain), Theme.Bad);
    }
}
