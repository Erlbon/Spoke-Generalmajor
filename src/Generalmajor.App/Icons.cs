using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>The line drawings of every tool, on a 16 by 16 field.</summary>
internal static class Icons
{
    private static readonly Dictionary<(string, Brush), ImageSource> made = [];

    public static ImageSource Get(string kind, Brush? brush = null)
    {
        var b = brush ?? Theme.Amber;
        return made.TryGetValue((kind, b), out var i) ? i : made[(kind, b)] = Draw(kind, b);
    }

    /// <summary>The picture as an element of a page.</summary>
    public static Image Picture(string kind, Brush? brush = null, double size = 18) => new() { Source = Get(kind, brush), Width = size, Height = size };

    private static DrawingImage Draw(string kind, Brush brush)
    {
        var all = new DrawingGroup();
        using (var g = all.Open())
        {
            g.DrawRectangle(Brushes.Transparent, null, new(0, 0, 16, 16));
            if (kind == "viper") Viper(g);
            else Lines(g, kind, brush, new(brush, 1.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
        }
        var image = new DrawingImage(all);
        image.Freeze();
        return image;
    }

    private static void Lines(DrawingContext g, string kind, Brush brush, Pen pen)
    {
        void L(double a, double b, double c, double d) => g.DrawLine(pen, new(a, b), new(c, d));
        void R(double x, double y, double w, double h) => g.DrawRectangle(null, pen, new(x, y, w, h));
        void E(double x, double y, double w, double h) => g.DrawEllipse(null, pen, new(x + w / 2, y + h / 2), w / 2, h / 2);
        void Ring() => E(1.5, 1.5, 13, 13);
        void Dot(double x, double y, double d) => g.DrawEllipse(brush, null, new(x + d / 2, y + d / 2), d / 2, d / 2);
        void Solid(double x, double y, double w, double h) => g.DrawRectangle(brush, null, new(x, y, w, h));
        void Path(string data) => g.DrawGeometry(null, pen, Geometry.Parse(data));
        void Filled(string data) => g.DrawGeometry(brush, null, Geometry.Parse(data));
        // from is where it starts, clockwise from three o'clock; sweep is how far it goes, in degrees.
        void Arc(double x, double y, double w, double h, double from, double sweep)
        {
            Point At(double a) => new(x + w / 2 + w / 2 * Math.Cos(a * Math.PI / 180), y + h / 2 + h / 2 * Math.Sin(a * Math.PI / 180));
            var line = new StreamGeometry();
            using (var c = line.Open())
            {
                c.BeginFigure(At(from), false, false);
                c.ArcTo(At(from + sweep), new(w / 2, h / 2), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }
            g.DrawGeometry(null, pen, line);
        }
        const string folder = "M1.5,3.5 L6,3.5 7.5,5 14.5,5 14.5,13.5 1.5,13.5 Z", page = "M3,1.5 L10,1.5 13,4.5 13,14.5 3,14.5 Z";
        switch (kind)
        {
            // disks, partitions and files
            case "disk": R(1.5, 4, 13, 8); Dot(11, 7, 2); L(3.5, 8, 8, 8); break;
            case "drive": R(1.5, 3.5, 13, 9); L(1.5, 9.5, 14.5, 9.5); Dot(11, 10.2, 1.8); break;
            case "part": R(1.5, 4.5, 13, 7); Solid(1.5, 4.5, 4.5, 7); break;
            case "image": Path(page); E(5.5, 7, 5, 5); break;
            case "file": Path(page); L(5.5, 8, 10.5, 8); L(5.5, 11, 10.5, 11); break;
            case "folder": Path(folder); break;
            case "new": Path(folder); L(8, 7, 8, 12); L(5.5, 9.5, 10.5, 9.5); break;
            case "lost": Path(folder); Arc(6, 6.5, 4, 3.5, 180, 220); Dot(7.4, 11.2, 1.4); break;
            case "picture": R(1.5, 2.5, 13, 11); Path("M2,12.5 L6,7.5 9,10.5 11,8.5 14,12"); Dot(10, 4.5, 2.2); break;
            case "video": R(1.5, 4, 9.5, 8); Path("M11,7 L14.5,5 14.5,11 11,9 Z"); break;
            case "other": R(2, 5, 12, 9); Path("M2,5 L5,2 11,2 14,5"); L(8, 2, 8, 5); break;
            case "all": foreach (var y in new[] { 3, 7.5, 12 }) { Dot(1.5, y - 1.1, 2.2); L(5.5, y, 14.5, y); } break;

            // what a partition holds: a file system, something encrypted, swap, or a part of a set
            case "role-crypt": R(3, 7, 10, 7.5); Path("M5,7 L5,5.5 A3,4 0 0 1 11,5.5 L11,7"); break;
            case "role-swap": L(2, 5, 13, 5); L(13, 5, 10, 2); L(14, 11, 3, 11); L(3, 11, 6, 14); break;
            case "role-member": foreach (var y in new[] { 1.5, 6.5, 11.5 }) R(1.5, y, 13, 3); break;
            case not null when kind.StartsWith("role-", StringComparison.Ordinal): E(2, 1.5, 12, 4); L(2, 3.5, 2, 12.5); L(14, 3.5, 14, 12.5); Arc(2, 10.5, 12, 4, 0, 180); break;

            // what is done
            case "copy": R(1.5, 2.5, 9, 6); R(5.5, 7.5, 9, 6); Dot(11, 9.6, 2); break;
            case "copyfile": R(1.5, 4.5, 9, 10); Path("M5,4.5 L5,1.5 14.5,1.5 14.5,11.5 10.5,11.5"); break;
            case "check": R(1.5, 1.5, 13, 13); Path("M4,8.5 L7,11.5 12,4.5"); break;
            case "untick": R(1.5, 1.5, 13, 13); break;
            case "find": E(2, 2, 8.5, 8.5); L(9.3, 9.3, 14, 14); break;
            case "deeper": E(2, 2, 8.5, 8.5); L(9.3, 9.3, 14, 14); L(6.25, 4, 6.25, 8.5); L(4, 6.25, 8.5, 6.25); break;
            case "recover": Arc(2.5, 2.5, 11, 11, 200, 290); Filled("M0.5,4 L5.5,4.5 2.5,9 Z"); break;
            case "refresh": Arc(2.5, 2.5, 11, 11, 30, 290); L(13.5, 2.5, 13.5, 6.5); L(13.5, 6.5, 9.5, 6.5); break;
            case "undo": Arc(3, 4, 11, 9, 180, 220); L(3, 8.5, 3, 4); L(3, 8.5, 7, 8.5); break;
            case "wipe": R(1.5, 4.5, 13, 8); L(3, 14.5, 13, 2.5); break;
            case "space": R(1.5, 1.5, 13, 13); L(8.5, 1.5, 8.5, 14.5); L(8.5, 7.5, 14.5, 7.5); L(11.5, 7.5, 11.5, 14.5); break;
            case "power": Arc(2.5, 3, 11, 11, -50, 280); L(8, 1.5, 8, 7.5); break;
            case "lock": R(3.5, 7.5, 9, 6.5); Arc(5, 2, 6, 11, 180, 180); break;
            case "unlock": R(3.5, 7.5, 9, 6.5); Arc(5, 2, 6, 11, 180, 130); break;
            case "plus": R(1.5, 1.5, 13, 13); L(8, 4.5, 8, 11.5); L(4.5, 8, 11.5, 8); break;
            case "fresh": R(2.5, 1.5, 11, 13); L(8, 5, 8, 11); L(5, 8, 11, 8); break;
            case "table": R(1.5, 2.5, 13, 11); L(1.5, 6.5, 14.5, 6.5); L(6, 6.5, 6, 13.5); break;
            case "wrench": L(3, 13, 9, 7); E(8, 2, 6, 6); break;
            case "letter": R(1.5, 3.5, 13, 9); Path("M7.5,6.4 A2.2,2.2 0 1 0 7.5,9.6"); Dot(10, 6, 1.5); Dot(10, 9, 1.5); break;
            case "format": R(1.5, 3.5, 13, 9); L(4, 6, 12, 6); L(4, 9, 9, 9); break;
            case "resize": L(1.5, 8, 14.5, 8); L(1.5, 4.5, 1.5, 11.5); L(14.5, 4.5, 14.5, 11.5); Path("M4.5,5.5 L1.5,8 4.5,10.5 M11.5,5.5 L14.5,8 11.5,10.5"); break;
            case "flag": L(3.5, 1.5, 3.5, 14.5); Filled("M3.5,2 L13,5 3.5,8.5 Z"); break;
            case "delete": R(3.5, 5, 9, 9.5); L(2, 4, 14, 4); L(6, 2, 10, 2); L(6.5, 7.5, 6.5, 12); L(9.5, 7.5, 9.5, 12); break;
            case "write": L(3, 13, 12, 4); L(10.5, 2.5, 13.5, 5.5); L(2, 14, 5, 13.5); break;
            case "carve": L(3, 13, 10, 6); Arc(6, 1.5, 9, 9, 200, 140); break;
            case "save": R(2, 2, 12, 12); R(5, 2, 6, 4); R(4.5, 9, 7, 5); break;
            case "send": R(1.5, 3.5, 13, 9); Path("M1.5,4 L8,9 14.5,4"); break;
            case "console": R(1.5, 2.5, 13, 11); Path("M4,6 L6.5,8 4,10"); L(8, 10.5, 12, 10.5); break;
            case "colour": Solid(1, 1, 6, 6); R(9.5, 1.5, 5, 5); R(1.5, 9.5, 5, 5); Solid(9, 9, 6, 6); break;
            case "shield": Path("M8,1.5 L14,3.5 13,9.5 8,14.5 3,9.5 2,3.5 Z"); Path("M5.5,8 L7.5,10 10.5,6"); break;

            // going and stopping
            case "play": Filled("M4,2.5 L13,8 4,13.5 Z"); break;
            case "stop": Solid(3, 3, 10, 10); break;
            case "close": L(3.5, 3.5, 12.5, 12.5); L(12.5, 3.5, 3.5, 12.5); break;
            case "back": L(14, 8, 3, 8); Path("M7,4 L3,8 7,12"); break;
            case "next": L(2, 8, 13, 8); Path("M9,4 L13,8 9,12"); break;
            case "up": L(8, 14, 8, 3); Path("M4,7 L8,3 12,7"); break;
            case "change": L(2, 5, 13, 5); Path("M10,2 L13,5 10,8"); L(14, 11, 3, 11); Path("M6,8 L3,11 6,14"); break;

            // what is said
            case "ok": Ring(); Path("M4.5,8.5 L7,11 11.5,5"); break;
            case "bad": Ring(); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "warn": Path("M8,1.5 L15,14.5 1,14.5 Z"); L(8, 6, 8, 10); Dot(7.2, 11.4, 1.6); break;
            case "info": Ring(); L(8, 7, 8, 12); Dot(7.2, 3.8, 1.6); break;
            case "clock": Ring(); L(8, 4, 8, 8); L(8, 8, 11, 10); break;
            case "log": R(3, 1.5, 10, 13); foreach (var y in new[] { 5, 8, 11 }) L(5.5, y, 10.5, y); break;
            case "key": E(1.5, 5, 6, 6); L(7.5, 8, 14.5, 8); L(12, 8, 12, 11); break;
            case "size": R(1, 5, 14, 6); foreach (var x in new[] { 4, 7, 10, 13 }) L(x, 5, x, 8); break;
            case "probe": Filled("M9,1 L3,9 7.5,9 6,15 13,6.5 8.5,6.5 10,1 Z"); break;
            case "fill": R(2, 2, 12, 3); R(2, 6.5, 12, 3); R(2, 11, 12, 3); Solid(2, 11, 12, 3); break;
            case "speed": Arc(1.5, 3, 13, 13, 180, 180); L(8, 9.5, 12, 5); Dot(6.8, 8.3, 2.4); break;
            case "serial": foreach (var x in new[] { 2, 4, 5.5, 8, 9.5, 12, 14 }) L(x, 3, x, 13); break;
            case "hidden": foreach (var x in new[] { 1.5, 5, 8.5, 12 }) { L(x, 3, x + 1.5, 3); L(x, 13, x + 1.5, 13); } L(1.5, 5.5, 1.5, 7); L(1.5, 9, 1.5, 10.5); Solid(10, 3, 4.5, 10); break;
            case "method":
                E(4.5, 4.5, 7, 7);
                for (var a = 0; a < 8; a++)
                {
                    var (x, y) = (Math.Cos(a * Math.PI / 4), Math.Sin(a * Math.PI / 4));
                    L(8 + 4.2 * x, 8 + 4.2 * y, 8 + 7 * x, 8 + 7 * y);
                }
                break;
            case "snow":
                for (var a = 0; a < 3; a++)
                {
                    var (x, y) = (6.5 * Math.Cos(a * Math.PI / 3), 6.5 * Math.Sin(a * Math.PI / 3));
                    L(8 - x, 8 - y, 8 + x, 8 + y);
                }
                break;
            default: throw new ArgumentException("No drawing named " + kind);
        }
    }

    /// <summary>Viper's logo: the amber disc with the snake's head on it. Its own colours in every theme.</summary>
    private static void Viper(DrawingContext g)
    {
        static SolidColorBrush C(int rgb) => Palette.Plain(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        static LinearGradientBrush Down(int from, int to) => new(C(from).Color, C(to).Color, 90);
        var (dark, amber) = (C(0x171C27), C(0xF6C76A));
        g.PushTransform(new ScaleTransform(0.16, 0.16));
        g.DrawRectangle(dark, null, new(0, 0, 100, 100));
        g.DrawEllipse(Down(0xF6C76A, 0xE8A33D), null, new(50, 69), 30, 30);
        g.DrawEllipse(dark, null, new(50, 69), 7, 7);
        g.DrawEllipse(amber, null, new(50, 69), 4.8, 4.8);
        g.DrawEllipse(dark, null, new(50, 69), 2.4, 2.4);
        // The head from the front, set at the top of the disc.
        g.PushTransform(new MatrixTransform(1.35, 0, 0, 1.35, 50, 10));
        g.DrawGeometry(dark, null, Geometry.Parse("M-22,8 L-12,-4 12,-4 22,8 16,27 7,37 -7,37 -16,27 Z"));
        g.DrawGeometry(Down(0x48F0D4, 0x1AAEB8), null, Geometry.Parse("M-18,8 L-10,0 10,0 18,8 13,24 5,33 -5,33 -13,24 Z"));
        foreach (var side in new[] { -8.5, 8.5 })
        {
            g.DrawEllipse(dark, null, new(side, 12.25), 3.2, 4.25);
            g.DrawEllipse(amber, null, new(side, 12.7), 1.4, 2.2);
        }
        g.DrawEllipse(dark, null, new(-3.1, 27.3), 1.1, 1.3);
        g.DrawEllipse(dark, null, new(3.1, 27.3), 1.1, 1.3);
        g.Pop();
        g.Pop();
    }

    /// <summary>A disk's kind in a cut box ("NVMe", "USB").</summary>
    public static FrameworkElement Badge(string text, Brush brush)
    {
        var words = new TextBlock { Text = text, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        (Theme.Small with { Weight = FontWeights.Bold }).On(words);
        return new DecoBorder { Child = words, Width = 52, Height = 22, CornerRadius = new(4), BorderBrush = brush, BorderThickness = new(1.3), VerticalAlignment = VerticalAlignment.Top };
    }
}
