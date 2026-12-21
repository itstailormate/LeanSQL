namespace LeanSQL.Services.Analysis;

public sealed record TreemapItem<T>(T Item, double Weight);

public sealed record TreemapRect<T>(T Item, double X, double Y, double W, double H);

/// <summary>
/// Squarified treemap (Bruls, Huizing, van Wijk): each rect's area is proportional to its weight, and rows are laid along
/// the shorter side, growing while the worst aspect ratio in the row doesn't get worse. Items of weight 0 or less get no rect.
/// Pure; the two-level picture (groups, then tables inside each group) is two calls.
/// </summary>
public static class Treemap
{
    public static IReadOnlyList<TreemapRect<T>> Squarify<T>(IReadOnlyList<TreemapItem<T>> items, double x, double y, double w, double h)
    {
        var result = new List<TreemapRect<T>>();
        if (w <= 0 || h <= 0) return result;
        var list = items.Where(i => i.Weight > 0).OrderByDescending(i => i.Weight).ToList();
        var total = list.Sum(i => i.Weight);
        if (total <= 0) return result;

        // Work in area units: each item's area = its share of the whole rectangle.
        var scale = w * h / total;
        var areas = list.Select(i => i.Weight * scale).ToList();

        var start = 0;
        while (start < list.Count)
        {
            var side = Math.Min(w, h);
            var end = start + 1; // row = [start, end)
            var rowArea = areas[start];
            var best = Worst(areas, start, end, rowArea, side);
            while (end < list.Count)
            {
                var next = Worst(areas, start, end + 1, rowArea + areas[end], side);
                if (next > best) break;
                rowArea += areas[end];
                best = next;
                end++;
            }

            if (end == list.Count)
            {
                // Last row takes what's left exactly, so rounding can't leave a sliver or spill out.
                rowArea = w * h;
            }

            if (w >= h)
            {
                // Column on the left, items stacked top to bottom.
                var colW = rowArea / h;
                var cy = y;
                var rowSum = Sum(areas, start, end);
                for (var i = start; i < end; i++)
                {
                    var ih = i == end - 1 ? y + h - cy : h * areas[i] / rowSum;
                    result.Add(new TreemapRect<T>(list[i].Item, x, cy, colW, ih));
                    cy += ih;
                }
                x += colW; w -= colW;
            }
            else
            {
                // Row along the top, items left to right.
                var rowH = rowArea / w;
                var cx = x;
                var rowSum = Sum(areas, start, end);
                for (var i = start; i < end; i++)
                {
                    var iw = i == end - 1 ? x + w - cx : w * areas[i] / rowSum;
                    result.Add(new TreemapRect<T>(list[i].Item, cx, y, iw, rowH));
                    cx += iw;
                }
                y += rowH; h -= rowH;
            }
            if (w < 0) w = 0;
            if (h < 0) h = 0;
            start = end;
        }
        return result;
    }

    private static double Sum(List<double> areas, int start, int end)
    {
        var s = 0.0;
        for (var i = start; i < end; i++) s += areas[i];
        return s;
    }

    /// <summary>The worst aspect ratio of the row [start, end) laid along a side of length <paramref name="side"/>.</summary>
    private static double Worst(List<double> areas, int start, int end, double sum, double side)
    {
        double max = double.MinValue, min = double.MaxValue;
        for (var i = start; i < end; i++) { max = Math.Max(max, areas[i]); min = Math.Min(min, areas[i]); }
        var s2 = side * side;
        var sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }
}
