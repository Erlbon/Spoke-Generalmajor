using System.Drawing.Drawing2D;

namespace Generalmajor.App;

/// <summary>TestDisk-I's own line drawings, on a 16 by 16 field.</summary>
internal static class TestDiskIcons
{
    private static readonly Dictionary<(string, int, int), Image> made = [];

    public static Image Get(string kind, Color? colour = null, int size = 16)
    {
        var c = colour ?? Theme.Amber;
        return made.TryGetValue((kind, size, c.ToArgb()), out var i) ? i : made[(kind, size, c.ToArgb())] = Draw(kind, size, c);
    }

    private static Bitmap Draw(string kind, int size, Color colour)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 16f, size / 16f);
        using var pen = new Pen(colour, 1.4f) { LineJoin = LineJoin.Round };
        using var br = new SolidBrush(colour);
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        void R(float x, float y, float w, float h) => g.DrawRectangle(pen, x, y, w, h);
        void O(float x, float y, float w, float h) => g.DrawEllipse(pen, x, y, w, h);
        void Dot(float x, float y, float d) => g.FillEllipse(br, x, y, d, d);
        static PointF[] P(params float[] xy) => xy.Chunk(2).Select(p => new PointF(p[0], p[1])).ToArray();
        switch (kind)
        {
            case "disk": R(1.5f, 3.5f, 13, 9); L(1.5f, 9.5f, 14.5f, 9.5f); Dot(11, 10.4f, 1.8f); break;
            case "image": g.DrawPolygon(pen, P(3, 1.5f, 10, 1.5f, 13, 4.5f, 13, 14.5f, 3, 14.5f)); O(5.5f, 7, 5, 5); break;
            case "part": R(1.5f, 4.5f, 13, 7); L(6, 4.5f, 6, 11.5f); g.FillRectangle(br, 1.5f, 4.5f, 4.5f, 7); break;
            case "search": O(2, 2, 8.5f, 8.5f); L(9.5f, 9.5f, 14, 14); break;
            case "deeper": O(2, 2, 8.5f, 8.5f); L(9.5f, 9.5f, 14, 14); L(6.25f, 4, 6.25f, 8.5f); L(4, 6.25f, 8.5f, 6.25f); break;
            case "folder": g.DrawPolygon(pen, P(1.5f, 3.5f, 6, 3.5f, 7.5f, 5, 14.5f, 5, 14.5f, 13.5f, 1.5f, 13.5f)); break;
            case "file": g.DrawPolygon(pen, P(3.5f, 1.5f, 9.5f, 1.5f, 12.5f, 4.5f, 12.5f, 14.5f, 3.5f, 14.5f)); L(5.5f, 8, 10.5f, 8); L(5.5f, 11, 10.5f, 11); break;
            case "write": L(3, 13, 12, 4); L(10.5f, 2.5f, 13.5f, 5.5f); L(2, 14, 5, 13.5f); break;
            case "undo": g.DrawArc(pen, 3, 4, 11, 9, 180, 220); L(3, 8.5f, 3, 4); L(3, 8.5f, 7, 8.5f); break;
            case "mend": L(3, 13, 9, 7); O(8, 2, 6, 6); L(11, 2, 11, 5); break;
            case "copy": R(1.5f, 4.5f, 9, 10); g.DrawLines(pen, P(5, 4.5f, 5, 1.5f, 14.5f, 1.5f, 14.5f, 11.5f, 10.5f, 11.5f)); break;
            case "console": R(1.5f, 2.5f, 13, 11); g.DrawLines(pen, P(4, 6, 6.5f, 8, 4, 10)); L(8, 10.5f, 12, 10.5f); break;
            case "ok": O(1.5f, 1.5f, 13, 13); L(4.5f, 8.5f, 7, 11); L(7, 11, 11.5f, 5); break;
            case "bad": O(1.5f, 1.5f, 13, 13); L(5, 5, 11, 11); L(11, 5, 5, 11); break;
            case "warn": g.DrawPolygon(pen, P(8, 1.5f, 15, 14.5f, 1, 14.5f)); L(8, 6, 8, 10); Dot(7.2f, 11.4f, 1.6f); break;
            case "info": O(1.5f, 1.5f, 13, 13); L(8, 7, 8, 12); Dot(7.2f, 3.8f, 1.6f); break;
            case "refresh": g.DrawArc(pen, 2.5f, 2.5f, 11, 11, 30, 290); L(13.5f, 2.5f, 13.5f, 6.5f); L(13.5f, 6.5f, 9.5f, 6.5f); break;
            case "stop": g.FillRectangle(br, 3, 3, 10, 10); break;
            case "play": g.FillPolygon(br, P(4, 2.5f, 13, 8, 4, 13.5f)); break;
            case "save": R(2, 2, 12, 12); R(5, 2, 6, 4); R(4.5f, 9, 7, 5); break;
        }
        return bmp;
    }
}
