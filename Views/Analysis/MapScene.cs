using System.Globalization;
using System.Net;
using System.Text;
using System.Windows;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

public enum MapColumns { NamesOnly, Keys, All }

public enum MapLineKind { Real, Dashed, Guessed }

/// <summary>One table box: the header, then the visible rows (key and FK marks), at its position on the map.</summary>
public sealed record MapBox(int Id, Rect Rect, string Title, IReadOnlyList<MapRow> Rows);

public sealed record MapRow(int ColumnId, string Name, string Marks);

/// <summary>A cubic line from the child (Start, where the crow's foot is) to the parent (End). <see cref="Guess"/> is set
/// for a guessed link (it also gives the link its label).</summary>
public sealed record MapLine(int ChildId, int ParentId, Point Start, Point C1, Point C2, Point End, MapLineKind Kind, bool Self,
    GuessedLink? Guess)
{
    public string? Label => Guess is { } g ? $"guessed · {g.Score}%" : null;

    /// <summary>+1 if the line goes out of the child box to the right, −1 if it goes to the left.</summary>
    public double StartDirection => C1.X >= Start.X ? 1 : -1;
    public double EndDirection => C2.X >= End.X ? 1 : -1;

    public Point Middle => new(0.125 * Start.X + 0.375 * C1.X + 0.375 * C2.X + 0.125 * End.X,
                               0.125 * Start.Y + 0.375 * C1.Y + 0.375 * C2.Y + 0.125 * End.Y);
}

public sealed record MapCaption(string Text, Point At);

/// <summary>All items that the schema map draws, in map coordinates (zoom 1). The screen and the SVG export both draw this.</summary>
public sealed record MapScene(Size Size, IReadOnlyList<MapBox> Boxes, IReadOnlyList<MapLine> Lines, IReadOnlyList<MapCaption> Captions)
{
    public const double BoxWidth = 210, HeaderHeight = 26, RowHeight = 18, BoxPadding = 6;
    private const double Margin = 24, LayerGap = 110, BoxGap = 22, GroupGap = 56, CaptionHeight = 24, NoLinksPerRow = 6;

    public static MapScene Empty { get; } = new(new Size(0, 0), [], [], []);

    /// <summary>
    /// Puts the groups of the layout (from top to bottom, with layers from left to right) and, if requested, the No
    /// links tables below them.
    /// </summary>
    public static MapScene Build(DatabasePicture p, SchemaLayout layout, MapColumns columns, IReadOnlyList<GuessedLink> guessed, bool showNoLinks)
    {
        var keys = new BoxKeys(
            p.Indexes.Where(i => i.IsPrimaryKey).SelectMany(i => i.KeyColumnIds.Select(c => (i.ObjectId, c))).ToHashSet(),
            p.ForeignKeys.SelectMany(f => f.Columns.Select(c => (f.ChildId, c.Child))).ToHashSet());
        var boxes = new Dictionary<int, MapBox>();
        var captions = new List<MapCaption>();
        double y = Margin, right = Margin;

        foreach (var group in layout.Groups)
        {
            captions.Add(new MapCaption($"{group.Name} · {group.Count} tables", new Point(Margin, y)));
            y += CaptionHeight;
            var height = 0.0;
            for (var li = 0; li < group.Layers.Count; li++)
            {
                var x = Margin + li * (BoxWidth + LayerGap);
                var by = y;
                foreach (var id in group.Layers[li])
                {
                    var box = MakeBox(p, id, columns, keys, new Point(x, by));
                    boxes[id] = box;
                    by += box.Rect.Height + BoxGap;
                }
                height = Math.Max(height, by - y);
                right = Math.Max(right, x + BoxWidth);
            }
            y += height + GroupGap - BoxGap;
        }

        if (showNoLinks && layout.NoLinks.Count > 0)
        {
            captions.Add(new MapCaption($"No links · {layout.NoLinks.Count} tables", new Point(Margin, y)));
            y += CaptionHeight;
            var rowTop = y;
            var rowHeight = 0.0;
            for (var i = 0; i < layout.NoLinks.Count; i++)
            {
                var col = i % (int)NoLinksPerRow;
                if (col == 0 && i > 0) { rowTop += rowHeight + BoxGap; rowHeight = 0; }
                var x = Margin + col * (BoxWidth + BoxGap);
                var box = MakeBox(p, layout.NoLinks[i], columns, keys, new Point(x, rowTop));
                boxes[box.Id] = box;
                rowHeight = Math.Max(rowHeight, box.Rect.Height);
                right = Math.Max(right, x + BoxWidth);
            }
            y = rowTop + rowHeight + GroupGap;
        }

        var lines = new List<MapLine>();
        foreach (var fk in p.ForeignKeys)
        {
            if (!boxes.TryGetValue(fk.ChildId, out var child) || !boxes.TryGetValue(fk.ParentId, out var parent)) continue;
            var kind = fk.NotTrusted || fk.Disabled ? MapLineKind.Dashed : MapLineKind.Real;
            lines.Add(Line(child, fk.Columns[0].Child, parent, fk.Columns[0].Parent, kind, null));
        }
        foreach (var g in guessed)
        {
            if (!boxes.TryGetValue(g.ChildId, out var child) || !boxes.TryGetValue(g.ParentId, out var parent)) continue;
            lines.Add(Line(child, g.ChildColumn, parent, g.ParentColumn, MapLineKind.Guessed, g));
        }

        return new MapScene(new Size(right + Margin + 60, Math.Max(y, Margin)), boxes.Values.ToList(), lines, captions);
    }

    /// <summary>(table, column) pairs in a primary key, and in a foreign key as the child.</summary>
    private sealed record BoxKeys(HashSet<(int, int)> Primary, HashSet<(int, int)> Foreign)
    {
        /// <summary>"PK" for primary key columns, "UQ" for other unique key columns, then "FK".</summary>
        public string Marks(int table, AnalysedColumn c) => string.Join(" ", new[]
        {
            Primary.Contains((table, c.Ordinal)) ? "PK" : c.InKey ? "UQ" : null,
            Foreign.Contains((table, c.Ordinal)) ? "FK" : null,
        }.Where(m => m != null));
    }

    private static MapBox MakeBox(DatabasePicture p, int id, MapColumns columns, BoxKeys keys, Point at)
    {
        var t = p.Table(id)!;
        var rows = columns == MapColumns.NamesOnly ? new List<MapRow>()
            : t.Columns.Where(c => columns == MapColumns.All || c.InKey || keys.Foreign.Contains((id, c.Ordinal)))
                .Select(c => new MapRow(c.Ordinal, c.Name, keys.Marks(id, c)))
                .ToList();
        var height = HeaderHeight + rows.Count * RowHeight + (rows.Count > 0 ? BoxPadding : 0);
        return new MapBox(id, new Rect(at.X, at.Y, BoxWidth, height), t.FullName, rows);
    }

    /// <summary>The y position of the row of a column in a box, or the middle of the header if the row is not visible.</summary>
    public static double RowY(MapBox box, int columnId)
    {
        for (var i = 0; i < box.Rows.Count; i++)
            if (box.Rows[i].ColumnId == columnId) return box.Rect.Y + HeaderHeight + i * RowHeight + RowHeight / 2;
        return box.Rect.Y + HeaderHeight / 2;
    }

    private static MapLine Line(MapBox child, int childColumn, MapBox parent, int parentColumn, MapLineKind kind, GuessedLink? guess)
    {
        var sy = RowY(child, childColumn);
        var ey = RowY(parent, parentColumn);
        if (child.Id == parent.Id)
        {
            // Self-reference: a loop on the right side, from the column back to the header.
            var x = child.Rect.Right;
            var top = child.Rect.Y + HeaderHeight / 2;
            return new MapLine(child.Id, parent.Id, new Point(x, sy), new Point(x + 44, sy + 10), new Point(x + 44, top - 10), new Point(x, top),
                kind, true, guess);
        }

        Point start, end;
        double d1, d2;
        if (parent.Rect.X > child.Rect.X + 1) { start = new Point(child.Rect.Right, sy); end = new Point(parent.Rect.Left, ey); d1 = 1; d2 = -1; }
        else if (parent.Rect.X < child.Rect.X - 1) { start = new Point(child.Rect.Left, sy); end = new Point(parent.Rect.Right, ey); d1 = -1; d2 = 1; }
        else { start = new Point(child.Rect.Right, sy); end = new Point(parent.Rect.Right, ey); d1 = 1; d2 = 1; }

        var reach = Math.Max(40, Math.Abs(end.X - start.X) / 2);
        if (d1 == d2) reach = 50 + Math.Abs(end.Y - start.Y) / 8;
        return new MapLine(child.Id, parent.Id, start, new Point(start.X + d1 * reach, start.Y), new Point(end.X + d2 * reach, end.Y), end,
            kind, false, guess);
    }

    public const double MaxPngPixels = 40_000_000, MaxPngSide = 16_000;

    /// <summary>
    /// The scale of the PNG export: 1 if the map fits. If not, the scale that keeps it in <see cref="MaxPngPixels"/> (approximately 160 MB
    /// of bitmap) and <see cref="MaxPngSide"/> on each side. Thus, a very large map cannot use all the memory.
    /// </summary>
    public static double PngScale(Size size) =>
        Math.Min(1, Math.Min(MaxPngSide / Math.Max(1, Math.Max(size.Width, size.Height)),
                             Math.Sqrt(MaxPngPixels / Math.Max(1, size.Width * size.Height))));

    // ───────────────────────────── SVG ─────────────────────────────

    /// <summary>The map as a standalone SVG (light colours, for documents and for printing).</summary>
    public string ToSvg()
    {
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.#", inv);
        string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(Size.Width)}\" height=\"{F(Size.Height)}\" viewBox=\"0 0 {F(Size.Width)} {F(Size.Height)}\" font-family=\"Segoe UI, Arial, sans-serif\">\n");
        sb.Append($"<rect width=\"{F(Size.Width)}\" height=\"{F(Size.Height)}\" fill=\"#ffffff\"/>\n");
        foreach (var c in Captions)
            sb.Append($"<text x=\"{F(c.At.X)}\" y=\"{F(c.At.Y + 14)}\" font-size=\"13\" font-weight=\"600\" fill=\"#555555\">{E(c.Text)}</text>\n");
        foreach (var l in Lines)
        {
            var dash = l.Kind == MapLineKind.Real ? "" : " stroke-dasharray=\"5 4\"";
            var colour = l.Kind == MapLineKind.Guessed ? "#9a9a9a" : "#5a6b80";
            sb.Append($"<path d=\"M {F(l.Start.X)} {F(l.Start.Y)} C {F(l.C1.X)} {F(l.C1.Y)}, {F(l.C2.X)} {F(l.C2.Y)}, {F(l.End.X)} {F(l.End.Y)}\" fill=\"none\" stroke=\"{colour}\" stroke-width=\"1.3\"{dash}/>\n");
            foreach (var (a, b) in CrowsFoot(l))
                sb.Append($"<line x1=\"{F(a.X)}\" y1=\"{F(a.Y)}\" x2=\"{F(b.X)}\" y2=\"{F(b.Y)}\" stroke=\"{colour}\" stroke-width=\"1.3\"/>\n");
            if (l.Label != null)
                sb.Append($"<text x=\"{F(l.Middle.X)}\" y=\"{F(l.Middle.Y - 4)}\" font-size=\"10\" text-anchor=\"middle\" fill=\"#808080\">{E(l.Label)}</text>\n");
        }
        foreach (var b in Boxes)
        {
            var r = b.Rect;
            sb.Append($"<rect x=\"{F(r.X)}\" y=\"{F(r.Y)}\" width=\"{F(r.Width)}\" height=\"{F(r.Height)}\" rx=\"5\" fill=\"#f6f8fa\" stroke=\"#b8c2cc\"/>\n");
            sb.Append($"<rect x=\"{F(r.X)}\" y=\"{F(r.Y)}\" width=\"{F(r.Width)}\" height=\"{F(HeaderHeight)}\" rx=\"5\" fill=\"#dde6f0\"/>\n");
            sb.Append($"<text x=\"{F(r.X + 8)}\" y=\"{F(r.Y + 17)}\" font-size=\"12\" font-weight=\"600\" fill=\"#1f2328\">{E(b.Title)}</text>\n");
            for (var i = 0; i < b.Rows.Count; i++)
            {
                var ry = r.Y + HeaderHeight + i * RowHeight + 13;
                sb.Append($"<text x=\"{F(r.X + 8)}\" y=\"{F(ry)}\" font-size=\"11\" fill=\"#1f2328\">{E(b.Rows[i].Name)}</text>\n");
                if (b.Rows[i].Marks.Length > 0)
                    sb.Append($"<text x=\"{F(r.Right - 8)}\" y=\"{F(ry)}\" font-size=\"10\" text-anchor=\"end\" fill=\"#6e7781\">{E(b.Rows[i].Marks)}</text>\n");
            }
        }
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    /// <summary>The "many" end at the child: three short strokes that spread out to the box edge.</summary>
    public static IEnumerable<(Point A, Point B)> CrowsFoot(MapLine l)
    {
        var d = l.StartDirection;
        var tip = new Point(l.Start.X + d * 10, l.Start.Y);
        yield return (tip, new Point(l.Start.X, l.Start.Y - 5));
        yield return (tip, l.Start);
        yield return (tip, new Point(l.Start.X, l.Start.Y + 5));
    }
}
