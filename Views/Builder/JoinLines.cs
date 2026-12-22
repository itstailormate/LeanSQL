using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Builder;
using Path = System.Windows.Shapes.Path;

namespace LeanSQL.Views.Builder;

/// <summary>
/// The join lines on the Visual Query canvas: a curve for each join between the boxes of its two tables (solid accent
/// for INNER, dashed for outer joins), a type chip at the middle, dots at the ends, and a hover outline that
/// also gives a highlight to the two boxes. A click on a line or its chip asks to edit that join.
/// </summary>
public sealed class JoinLines
{
    private readonly Canvas _surface;
    private readonly Action<Join> _edit;
    private readonly List<UIElement> _visuals = new();

    public JoinLines(Canvas surface, Action<Join> edit)
    {
        _surface = surface;
        _edit = edit;
    }

    /// <summary>Removes all drawn lines.</summary>
    public void Clear()
    {
        foreach (var visual in _visuals) _surface.Children.Remove(visual);
        _visuals.Clear();
    }

    /// <summary>Replaces the drawn lines with one line for each join whose two tables have a box.</summary>
    public void Draw(IEnumerable<Join> joins, IReadOnlyDictionary<BuilderTable, TableBox> boxes)
    {
        Clear();

        foreach (var join in joins)
        {
            if (!boxes.TryGetValue(join.First, out var firstBox) || !boxes.TryGetValue(join.Second, out var secondBox)) continue;

            // Attach the line to the first column-to-column condition, if there is one.
            var link = join.Conditions.OfType<ColumnCondition>().FirstOrDefault(c => c.ComparesColumns);
            string? ColumnOf(BuilderTable t) =>
                link == null ? null : link.Left.Table == t ? link.Left.Column : link.RightColumn!.Table == t ? link.RightColumn.Column : null;

            var leftToRight = join.First.X <= join.Second.X;
            var p1 = firstBox.Anchor(ColumnOf(join.First), rightEdge: leftToRight);
            var p2 = secondBox.Anchor(ColumnOf(join.Second), rightEdge: !leftToRight);
            var dx = Math.Max(40, Math.Abs(p2.X - p1.X) / 2) * (leftToRight ? 1 : -1);
            var c1 = new Point(p1.X + dx, p1.Y);
            var c2 = new Point(p2.X - dx, p2.Y);
            var geometry = new PathGeometry(new[] { new PathFigure(p1, new[] { new BezierSegment(c1, c2, p2, true) }, false) });

            var inner = join.Kind == JoinKind.Inner;
            var line = new Path { Data = geometry, StrokeThickness = 2, IsHitTestVisible = false };
            line.SetResourceReference(Shape.StrokeProperty, inner ? "Lean.AccentBrush" : "Lean.SubtleTextBrush");
            if (!inner) line.StrokeDashArray = new DoubleCollection { 4, 3 };

            // Hover outline: a thin accent border around the line with approximately 4 px of space on each side
            // (an accent band with a band in the background colour in it). Thus, the line itself does not change.
            var outline = new Path { Data = geometry, StrokeThickness = 12, IsHitTestVisible = false, Visibility = Visibility.Hidden };
            outline.SetResourceReference(Shape.StrokeProperty, "Lean.AccentBrush");
            var gap = new Path { Data = geometry, StrokeThickness = 10, IsHitTestVisible = false, Visibility = Visibility.Hidden };
            gap.SetResourceReference(Shape.StrokeProperty, "Lean.AppBg");
            void Hover(bool on)
            {
                outline.Visibility = gap.Visibility = on ? Visibility.Visible : Visibility.Hidden;
                firstBox.SetHighlight(on);
                secondBox.SetHighlight(on);
            }

            // A wide invisible copy of the line. Thus, it is easy to click.
            var hit = new Path { Data = geometry, StrokeThickness = 12, Stroke = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Edit join" };
            hit.MouseLeftButtonUp += (_, _) => _edit(join);
            hit.MouseEnter += (_, _) => Hover(true);
            hit.MouseLeave += (_, _) => Hover(false);

            var label = join.Kind.ToString().ToUpperInvariant() + (join.Conditions.Count > 1 ? $" · {join.Conditions.Count} conditions" : "");
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 3),
                Cursor = Cursors.Hand,
                ToolTip = "Edit join",
                Child = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold }
            };
            chip.SetResourceReference(Border.BackgroundProperty, "Lean.RaisedBg");
            chip.SetResourceReference(Border.BorderBrushProperty, inner ? "Lean.AccentBrush" : "Lean.LineStrongBrush");
            chip.MouseLeftButtonUp += (_, _) => _edit(join);
            chip.MouseEnter += (_, _) => Hover(true);
            chip.MouseLeave += (_, _) => Hover(false);

            // The middle point of the curve: B(0.5) = (p1 + 3·c1 + 3·c2 + p2) / 8
            var mid = new Point((p1.X + 3 * c1.X + 3 * c2.X + p2.X) / 8, (p1.Y + 3 * c1.Y + 3 * c2.Y + p2.Y) / 8);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(chip, mid.X - chip.DesiredSize.Width / 2);
            Canvas.SetTop(chip, mid.Y - chip.DesiredSize.Height / 2);

            foreach (var visual in new UIElement[] { outline, gap, line, hit }) Panel.SetZIndex(visual, 0); // drawn in this sequence
            Panel.SetZIndex(chip, 2);
            foreach (var visual in new UIElement[] { outline, gap, line, hit, chip })
            {
                _surface.Children.Add(visual);
                _visuals.Add(visual);
            }
            foreach (var end in new[] { p1, p2 })
            {
                var dot = new Ellipse { Width = 8, Height = 8, IsHitTestVisible = false };
                dot.SetResourceReference(Shape.FillProperty, inner ? "Lean.AccentBrush" : "Lean.SubtleTextBrush");
                Canvas.SetLeft(dot, end.X - 4);
                Canvas.SetTop(dot, end.Y - 4);
                Panel.SetZIndex(dot, 0);
                _surface.Children.Add(dot);
                _visuals.Add(dot);
            }
        }
    }
}
