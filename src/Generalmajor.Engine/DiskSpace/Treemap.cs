using System.Drawing;

namespace Generalmajor.Engine;

/// <summary>The map's layout: squarified (Bruls, Huizing, van Wijk 2000).</summary>
public static class Treemap
{
    /// <summary>One block for each size, in the same order; biggest first gives the best shapes.</summary>
    public static RectangleF[] Layout(IReadOnlyList<long> sizes, double x, double y, double w, double h)
    {
        var all = new RectangleF[sizes.Count];
        var total = sizes.Sum(s => (double)Math.Max(0, s));
        if (total <= 0 || w <= 0 || h <= 0)
        {
            Array.Fill(all, new((float)x, (float)y, 0, 0));
            return all;
        }
        var scale = w * h / total;
        var areas = sizes.Select(s => Math.Max(0, s) * scale).ToArray();
        for (var i = 0; i < areas.Length;)
        {
            // The row grows while its worst block gets no thinner.
            var side = Math.Min(w, h);
            double sum = areas[i], big = sum, small = sum;
            var worst = Worst(sum, big, small, side);
            var end = i + 1;
            for (; end < areas.Length; end++)
            {
                var (s, b, l) = (sum + areas[end], Math.Max(big, areas[end]), Math.Min(small, areas[end]));
                var next = Worst(s, b, l, side);
                if (next > worst) break;
                (sum, big, small, worst) = (s, b, l, next);
            }
            if (w >= h)
            {
                var wide = h > 0 ? sum / h : 0;
                for (var cy = y; i < end; i++)
                {
                    var high = wide > 0 ? areas[i] / wide : 0;
                    all[i] = new((float)x, (float)cy, (float)wide, (float)high);
                    cy += high;
                }
                (x, w) = (x + wide, w - wide);
            }
            else
            {
                var high = w > 0 ? sum / w : 0;
                for (var cx = x; i < end; i++)
                {
                    var wide = high > 0 ? areas[i] / high : 0;
                    all[i] = new((float)cx, (float)y, (float)wide, (float)high);
                    cx += wide;
                }
                (y, h) = (y + high, h - high);
            }
        }
        return all;
    }

    private static double Worst(double sum, double big, double small, double side) => sum <= 0 || small <= 0 ? double.MaxValue : Math.Max(side * side * big / (sum * sum), sum * sum / (side * side * small));
}
