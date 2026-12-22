using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Builder;
using Path = System.Windows.Shapes.Path;

namespace LeanSQL.Views.Builder;

/// <summary>
/// The lines on the Visual Query canvas. Each line is a curve between two boxes, with a chip at the middle and a hover outline
/// that also gives a highlight to the two boxes. A click on a line or its chip asks to edit that item.
/// <list type="bullet">
/// <item>A join: solid accent for INNER, dashed for outer joins, with dots at the ends.</item>
/// <item>An APPLY: from each column that it reads to its box, with an arrow. Solid for CROSS, dashed for OUTER.</item>
/// </list>
/// </summary>
public sealed class JoinLines
{
    private readonly Canvas _surface;
    private readonly Action<Join> _editJoin;
    private readonly Action<BuilderTable> _editApply;
    private readonly List<UIElement> _visuals = new();

    public JoinLines(Canvas surface, Action<Join> editJoin, Action<BuilderTable> editApply)
    {
        _surface = surface;
        _editJoin = editJoin;
        _editApply = editApply;
    }

    /// <summary>One end of a line: a box, and the column to attach the line to (null: the header of the box).</summary>
    private sealed record End(TableBox Box, string? Column);

    /// <param name="Label">The text of the chip. Null if there is no chip.</param>
    /// <param name="Solid">Solid accent (INNER, CROSS), or dashed (all others).</param>
    /// <param name="Arrow">An arrow head at the second end, in place of a dot.</param>
    private sealed record Look(string? Label, bool Solid, bool Arrow, string ToolTip);

    /// <summary>Removes all drawn lines.</summary>
    public void Clear()
    {
        foreach (var visual in _visuals) _surface.Children.Remove(visual);
        _visuals.Clear();
    }

    /// <summary>Replaces the drawn lines with the lines of the joins and the APPLYs whose sources have a box.</summary>
    public void Draw(QueryBlock block, IReadOnlyDictionary<BuilderTable, TableBox> boxes)
    {
        Clear();
        foreach (var join in block.Joins) DrawJoin(join, boxes);
        foreach (var table in block.Tables.Where(t => t.Apply != ApplyKind.None)) DrawApply(block, table, boxes);
    }

    private void DrawJoin(Join join, IReadOnlyDictionary<BuilderTable, TableBox> boxes)
    {
        if (!boxes.TryGetValue(join.First, out var firstBox) || !boxes.TryGetValue(join.Second, out var secondBox)) return;

        // Attach the line to the first column-to-column condition, if there is one.
        var link = join.Conditions.OfType<ColumnCondition>().FirstOrDefault(c => c.ComparesColumns);
        string? ColumnOf(BuilderTable t) =>
            link == null ? null : link.Left.Table == t ? link.Left.Column : link.RightColumn!.Table == t ? link.RightColumn.Column : null;

        var label = join.Kind.ToString().ToUpperInvariant() + (join.Conditions.Count > 1 ? $" · {join.Conditions.Count} conditions" : "");
        DrawLine(new End(firstBox, ColumnOf(join.First)), new End(secondBox, ColumnOf(join.Second)),
            new Look(label, join.Kind == JoinKind.Inner, Arrow: false, "Edit join"), () => _editJoin(join));
    }

    /// <summary>One line for each column that the APPLY reads. Only the first line has a chip.</summary>
    private void DrawApply(QueryBlock block, BuilderTable table, IReadOnlyDictionary<BuilderTable, TableBox> boxes)
    {
        if (!boxes.TryGetValue(table, out var box)) return;

        var reads = new List<End>();
        foreach (var column in table.Call?.Parts.Select(p => p.Column).OfType<ColumnRef>().Distinct() ?? Array.Empty<ColumnRef>())
            if (boxes.TryGetValue(column.Table, out var source)) reads.Add(new End(source, column.Column));

        // A subselect (or a call that reads no column) gets a line from the source before it.
        if (reads.Count == 0 && block.Tables.TakeWhile(t => t != table).LastOrDefault() is { } before && boxes.TryGetValue(before, out var beforeBox))
            reads.Add(new End(beforeBox, null));

        for (var i = 0; i < reads.Count; i++)
            DrawLine(reads[i], new End(box, null),
                new Look(i == 0 ? SqlGenerator.ApplyText(table.Apply) : null, table.Apply == ApplyKind.Cross, Arrow: true, "Edit APPLY"),
                () => _editApply(table));
    }

    private void DrawLine(End first, End second, Look look, Action edit)
    {
        var leftToRight = first.Box.Table.X <= second.Box.Table.X;
        var p1 = first.Box.Anchor(first.Column, rightEdge: leftToRight);
        var p2 = second.Box.Anchor(second.Column, rightEdge: !leftToRight);
        var direction = leftToRight ? 1 : -1;
        var dx = Math.Max(40, Math.Abs(p2.X - p1.X) / 2) * direction;
        var c1 = new Point(p1.X + dx, p1.Y);
        var c2 = new Point(p2.X - dx, p2.Y);
        var geometry = new PathGeometry(new[] { new PathFigure(p1, new[] { new BezierSegment(c1, c2, p2, true) }, false) });
        var brush = look.Solid ? "Lean.AccentBrush" : "Lean.SubtleTextBrush";

        var line = new Path { Data = geometry, StrokeThickness = 2, IsHitTestVisible = false };
        line.SetResourceReference(Shape.StrokeProperty, brush);
        if (!look.Solid) line.StrokeDashArray = new DoubleCollection { 4, 3 };

        // Hover outline: a thin accent border around the line with approximately 4 px of space on each side
        // (an accent band with a band in the background colour in it). Thus, the line itself does not change.
        var outline = new Path { Data = geometry, StrokeThickness = 12, IsHitTestVisible = false, Visibility = Visibility.Hidden };
        outline.SetResourceReference(Shape.StrokeProperty, "Lean.AccentBrush");
        var gap = new Path { Data = geometry, StrokeThickness = 10, IsHitTestVisible = false, Visibility = Visibility.Hidden };
        gap.SetResourceReference(Shape.StrokeProperty, "Lean.AppBg");
        void Hover(bool on)
        {
            outline.Visibility = gap.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            first.Box.SetHighlight(on);
            second.Box.SetHighlight(on);
        }

        void Clickable(FrameworkElement element)
        {
            element.Cursor = Cursors.Hand;
            element.ToolTip = look.ToolTip;
            element.MouseLeftButtonUp += (_, _) => edit();
            element.MouseEnter += (_, _) => Hover(true);
            element.MouseLeave += (_, _) => Hover(false);
        }

        // A wide invisible copy of the line. Thus, it is easy to click.
        var hit = new Path { Data = geometry, StrokeThickness = 12, Stroke = Brushes.Transparent };
        Clickable(hit);

        foreach (var visual in new UIElement[] { outline, gap, line, hit }) Add(visual, zIndex: 0); // drawn in this sequence
        Add(Dot(p1, brush), zIndex: 0);
        Add(look.Arrow ? ArrowHead(p2, direction, brush) : Dot(p2, brush), zIndex: 0);
        if (look.Label == null) return;

        var chip = Chip(look.Label, look.Solid);
        Clickable(chip);
        // The middle point of the curve: B(0.5) = (p1 + 3·c1 + 3·c2 + p2) / 8
        var mid = new Point((p1.X + 3 * c1.X + 3 * c2.X + p2.X) / 8, (p1.Y + 3 * c1.Y + 3 * c2.Y + p2.Y) / 8);
        chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(chip, mid.X - chip.DesiredSize.Width / 2);
        Canvas.SetTop(chip, mid.Y - chip.DesiredSize.Height / 2);
        Add(chip, zIndex: 2);
    }

    private void Add(UIElement visual, int zIndex)
    {
        Panel.SetZIndex(visual, zIndex);
        _surface.Children.Add(visual);
        _visuals.Add(visual);
    }

    private static Border Chip(string label, bool solid)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2, 8, 3),
            Child = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold }
        };
        chip.SetResourceReference(Border.BackgroundProperty, "Lean.RaisedBg");
        chip.SetResourceReference(Border.BorderBrushProperty, solid ? "Lean.AccentBrush" : "Lean.LineStrongBrush");
        return chip;
    }

    private static Ellipse Dot(Point at, string brush)
    {
        var dot = new Ellipse { Width = 8, Height = 8, IsHitTestVisible = false };
        dot.SetResourceReference(Shape.FillProperty, brush);
        Canvas.SetLeft(dot, at.X - 4);
        Canvas.SetTop(dot, at.Y - 4);
        return dot;
    }

    /// <summary>The curve is horizontal at its ends. Thus, the arrow points to the right (1) or to the left (-1).</summary>
    private static Polygon ArrowHead(Point tip, int direction, string brush)
    {
        var back = tip.X - 10 * direction;
        var points = new PointCollection { tip, new Point(back, tip.Y - 5), new Point(back, tip.Y + 5) };
        var head = new Polygon { Points = points, IsHitTestVisible = false };
        head.SetResourceReference(Shape.FillProperty, brush);
        return head;
    }
}
