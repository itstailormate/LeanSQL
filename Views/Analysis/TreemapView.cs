using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// The data volume picture of the Overview: groups (schema or app prefix), then the tables in each group. The area is the used size.
/// The app draws it in one OnRender (no control for each table). A tooltip shows on hover. A click on a group or table raises an event.
/// </summary>
internal sealed class TreemapView : FrameworkElement
{
    private const double Inset = 2;

    // One colour for each group, in the sequence of size. The colours agree with the theme (white text on dark, dark text on light).
    // The app makes them one time and freezes them. Thus, the render never parses colours again.
    private static readonly Brush[] DarkPalette = Palette(
        "#3B6EA8", "#4E8A5B", "#9A6B2F", "#7D5A9E", "#2F8A8A", "#A0524F", "#6B7D2E", "#8A4F7D", "#4F6E8A", "#7A6A4F");
    private static readonly Brush[] LightPalette = Palette(
        "#9CC3EE", "#A8D8B0", "#F0C98E", "#CDB6E8", "#9ED9D6", "#F0AFA8", "#CFE09A", "#E6B0D6", "#B3C9DE", "#D9C9A8");
    private static readonly Brush DarkLabelBg = Frozen(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)));
    private static readonly Brush LightLabelBg = Frozen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)));

    private static Brush[] Palette(params string[] hex) =>
        hex.Select(h => Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)))).ToArray();

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    /// <summary>A group (Table is null; <see cref="Label"/> is its clickable name strip if there is space) or one of its tables.</summary>
    internal sealed record Cell(string Group, AnalysedTable? Table, Rect Rect, int Colour, Rect? Label = null);

    private const double LabelHeight = 20;

    private readonly ToolTip _tip = new();
    // The hover outline is a separate visual. Thus, a mouse movement draws only this again, not all tables.
    private readonly DrawingVisual _hoverLayer = new();
    private DatabasePicture? _picture;
    private GroupBy _groupBy;
    private List<Cell> _cells = new();
    private Size _laidOutFor;
    private Cell? _hover;

    public TreemapView()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 250);
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        MinHeight = 160;
        AddVisualChild(_hoverLayer);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _hoverLayer;

    public event EventHandler<string>? GroupClicked;
    public event EventHandler<int>? TableClicked;

    public void Show(DatabasePicture picture, GroupBy groupBy)
    {
        _picture = picture;
        _groupBy = groupBy;
        _laidOutFor = default;
        _hover = null;
        DrawHover();
        InvalidateVisual();
    }

    public void ThemeChanged()
    {
        InvalidateVisual();
        DrawHover();
    }

    private void Layout(Size size)
    {
        _cells = new List<Cell>();
        _laidOutFor = size;
        _hover = null; // its rectangle was part of the old layout
        DrawHover();
        if (_picture == null || size.Width < 4 || size.Height < 4) return;

        _cells = Cells(_picture, _groupBy, size);
    }

    /// <summary>
    /// The cells of the picture: groups squarified by used size. A group with sufficient space gets a name strip along
    /// its top (a click on it
    /// filters to the group), and its tables are squarified below the strip. Thus, no table hides the strip. Pure.
    /// </summary>
    internal static List<Cell> Cells(DatabasePicture picture, GroupBy groupBy, Size size)
    {
        var cells = new List<Cell>();
        // Each squarify item holds its group (name, tables, colour). Thus, a rectangle does not need a lookup back.
        var groups = picture.Tables.GroupBy(t => OverviewStats.GroupOf(t, groupBy), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Tables: g.ToList(), Used: g.Sum(t => t.UsedKb)))
            .Where(g => g.Used > 0)
            .OrderByDescending(g => g.Used)
            .Select((g, i) => new TreemapItem<(string Name, List<AnalysedTable> Tables, int Colour)>((g.Name, g.Tables, i % DarkPalette.Length), g.Used))
            .ToList();
        foreach (var gr in Treemap.Squarify(groups, 0, 0, size.Width, size.Height))
        {
            var (name, tables, colour) = gr.Item;
            Rect? label = gr.W > 60 && gr.H > 40 ? new Rect(gr.X, gr.Y, gr.W, LabelHeight) : null;
            cells.Add(new Cell(name, null, new Rect(gr.X, gr.Y, gr.W, gr.H), colour, label));
            var top = gr.Y + Inset + (label?.Height ?? 0);
            double ix = gr.X + Inset, iw = Math.Max(0, gr.W - 2 * Inset), ih = Math.Max(0, gr.Y + gr.H - Inset - top);
            foreach (var tr in Treemap.Squarify(tables.Select(t => new TreemapItem<AnalysedTable>(t, t.UsedKb)).ToList(), ix, top, iw, ih))
                cells.Add(new Cell(name, tr.Item, new Rect(tr.X, tr.Y, tr.W, tr.H), colour));
        }
        return cells;
    }

    /// <summary>The item at a point: the name strip of a group, if not, a table, if not, a group (its 2 px border).</summary>
    internal static Cell? Hit(IReadOnlyList<Cell> cells, Point p) =>
        cells.FirstOrDefault(c => c.Label is { } l && l.Contains(p))
        ?? cells.FirstOrDefault(c => c.Table != null && c.Rect.Contains(p))
        ?? cells.FirstOrDefault(c => c.Table == null && c.Rect.Contains(p));

    protected override void OnRender(DrawingContext dc)
    {
        var size = new Size(ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(size)); // hit-testable at all positions
        if (size != _laidOutFor) Layout(size);

        var dark = Theme.Current == ThemeKind.Dark;
        var palette = dark ? DarkPalette : LightPalette;
        var line = Theme.Brush("Lean.AppBg");
        var pen = new Pen(line, 1);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        if (_cells.Count == 0)
        {
            var empty = new FormattedText(_picture == null ? "" : "No table has any data.", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, 12, Theme.Brush("Lean.MutedBrush"), dpi);
            dc.DrawText(empty, new Point((size.Width - empty.Width) / 2, (size.Height - empty.Height) / 2));
            return;
        }

        foreach (var cell in _cells.Where(c => c.Table != null))
        {
            dc.DrawRectangle(palette[cell.Colour], pen, cell.Rect);
            DrawLabel(dc, cell.Table!.Name, cell.Rect, typeface, dark ? Brushes.White : Brushes.Black, dpi, 11);
        }
        foreach (var group in _cells.Where(c => c.Table == null))
        {
            dc.DrawRectangle(null, new Pen(line, 2), group.Rect);
            if (group.Label is { } strip)
            {
                // The name strip of the group (click it to filter): along the top, above the tables of the group.
                var label = new FormattedText(group.Group.Length == 0 ? "(none)" : group.Group, CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface(typeface.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    12, dark ? Brushes.White : Brushes.Black, dpi) { MaxTextWidth = Math.Max(1, strip.Width - 10), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                dc.DrawRectangle(dark ? DarkLabelBg : LightLabelBg, null, strip);
                dc.DrawText(label, new Point(strip.X + 5, strip.Y + (strip.Height - label.Height) / 2));
            }
        }
    }

    private static Rect Deflate(Rect r, double by) => r.Width > 2 * by && r.Height > 2 * by ? new Rect(r.X + by, r.Y + by, r.Width - 2 * by, r.Height - 2 * by) : r;

    private static void DrawLabel(DrawingContext dc, string text, Rect r, Typeface typeface, Brush brush, double dpi, double size)
    {
        if (r.Width < 40 || r.Height < 18) return;
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush, dpi)
        {
            MaxTextWidth = r.Width - 8, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        // Group labels use the top-left corner of the first table. Keep table labels at the bottom-left.
        dc.DrawText(ft, new Point(r.X + 4, r.Bottom - ft.Height - 3));
    }

    private Cell? Hit(Point p) => Hit(_cells, p);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cell = Hit(e.GetPosition(this));
        if (ReferenceEquals(cell, _hover)) return;
        _hover = cell;
        DrawHover();
        _tip.Content = cell == null ? null : TipFor(cell);
        _tip.Visibility = cell == null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        DrawHover();
    }

    private void DrawHover()
    {
        using var dc = _hoverLayer.RenderOpen();
        if (_hover is { } cell) dc.DrawRectangle(null, new Pen(Theme.Brush("Lean.TextBrush"), 2), Deflate(cell.Table != null ? cell.Rect : cell.Label ?? cell.Rect, 1));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var cell = Hit(e.GetPosition(this));
        if (cell?.Table is { } t) TableClicked?.Invoke(this, t.ObjectId);
        else if (cell != null) GroupClicked?.Invoke(this, cell.Group);
    }

    private string TipFor(Cell cell)
    {
        if (cell.Table is { } t)
            return $"{t.FullName}\n{AnalysisUi.Count(t.Rows)} rows · {AnalysisUi.Size(t.UsedKb)} used · {AnalysisUi.Size(t.ReservedKb)} reserved\n" +
                   $"Group: {(cell.Group.Length == 0 ? "(none)" : cell.Group)} — click to select the table";
        var tables = _picture!.Tables.Where(x => string.Equals(OverviewStats.GroupOf(x, _groupBy), cell.Group, StringComparison.OrdinalIgnoreCase)).ToList();
        var empty = tables.Where(x => x.UsedKb == 0).Select(x => x.Name).ToList();
        var tip = $"{(cell.Group.Length == 0 ? "(none)" : cell.Group)}: {tables.Count} tables · {AnalysisUi.Size(tables.Sum(x => x.UsedKb))} used — click to filter";
        if (empty.Count > 0)
            tip += $"\nNo data (no area): {string.Join(", ", empty.Take(12))}{(empty.Count > 12 ? $" and {empty.Count - 12} more" : "")}";
        return tip;
    }
}
