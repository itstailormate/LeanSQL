using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Builder;
using Path = System.Windows.Shapes.Path;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views.Builder;

/// <summary>A card in the flow view: a step of one block, or of the whole result (Block null).</summary>
public sealed record FlowStep(FlowStage Stage, QueryBlock? Block);

/// <summary>
/// Draws a <see cref="Query"/> as a flow, left to right in the order SQL Server evaluates it:
/// CTEs, then for each UNION part a lane of sources → filter → grouping → columns, then
/// combine, sort and the result. Click a card to select it, double-click to edit its block.
/// </summary>
public sealed class FlowDiagram
{
    private const double CardWidth = 240;
    private const double ColumnGap = 64;
    private const double LineHeight = 18;
    private const double TitleHeight = 22;
    private const double PadX = 10;
    private const double PadY = 8;
    private const double LeftMargin = 30;
    private const double FirstRow = 52;
    private const double ArrowRow = 19; // arrows between cards of a lane leave and arrive at this height

    private enum Look { Plain, Cte, Subquery, Result }

    private readonly Canvas _surface;
    private readonly Dictionary<FlowStep, (Border Card, Look Look)> _cards = new();

    public FlowDiagram(Canvas surface) => _surface = surface;

    public FlowStep Selected { get; private set; } = new(FlowStage.Result, null);

    public event EventHandler<FlowStep>? StepSelected;
    public event EventHandler<QueryBlock>? OpenRequested;

    public void Render(Query q)
    {
        _surface.Children.Clear();
        _cards.Clear();

        var parts = q.Parts;
        var stages = new List<FlowStage>();
        if (q.Ctes.Count > 0) stages.Add(FlowStage.Cte);
        stages.Add(FlowStage.Sources);
        if (parts.Any(p => p.Filters.Count > 0)) stages.Add(FlowStage.Filter);
        if (parts.Any(p => p.IsGrouped)) stages.Add(FlowStage.Group);
        stages.Add(FlowStage.Columns);
        if (parts.Count > 1) stages.Add(FlowStage.Combine);
        var sorted = q.OrderBy.Count > 0 || q.Suffix.Trim().Length > 0;
        if (sorted) stages.Add(FlowStage.Sort);
        stages.Add(FlowStage.Result);
        double X(FlowStage s) => LeftMargin + stages.IndexOf(s) * (CardWidth + ColumnGap);

        for (var i = 0; i < stages.Count; i++) StepHeader(i + 1, StageTitle(stages[i]), X(stages[i]));

        // 1: CTEs, stacked in their own column.
        var cteCards = new Dictionary<QueryBlock, Rect>();
        var bottom = FirstRow;
        foreach (var cte in q.Ctes)
        {
            var rect = AddCard(new FlowStep(FlowStage.Cte, cte), X(FlowStage.Cte), bottom, cte.Name ?? "CTE", CteLines(q, cte), Look.Cte);
            cteCards[cte] = rect;
            bottom = rect.Bottom + 20;
        }

        // One lane per part of the result.
        var laneTop = FirstRow;
        var columnCards = new List<Rect>();
        var laneLeft = X(FlowStage.Sources) - 16;
        var laneRight = X(FlowStage.Columns) + CardWidth + 16;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var top = laneTop + 30;
            var laneBottom = top;
            var chain = new List<Rect>();

            var sources = AddCard(new FlowStep(FlowStage.Sources, part), X(FlowStage.Sources), top, "SOURCES & JOINS", SourceLines(part), Look.Plain);
            chain.Add(sources);
            laneBottom = Math.Max(laneBottom, Below(q, part.Tables.Where(t => t.Kind == SourceKind.Subquery).Select(t => t.Block!), sources));

            foreach (var cte in part.Tables.Where(t => t.Kind == SourceKind.Cte).Select(t => t.Block!).Distinct())
                if (cteCards.TryGetValue(cte, out var from))
                    Arrow(new Point(from.Right, from.Top + ArrowRow), new Point(sources.Left, sources.Top + ArrowRow), "Lean.CteBrush");

            if (part.Filters.Count > 0)
            {
                var filter = AddCard(new FlowStep(FlowStage.Filter, part), X(FlowStage.Filter), top, "WHERE", FilterLines(q, part), Look.Plain);
                chain.Add(filter);
                laneBottom = Math.Max(laneBottom, Below(q, part.Filters.Where(f => f.UsesSubquery && f.Subquery != null).Select(f => f.Subquery!), filter));
            }

            if (part.IsGrouped)
            {
                var group = AddCard(new FlowStep(FlowStage.Group, part), X(FlowStage.Group), top, "GROUP BY / HAVING", GroupLines(q, part), Look.Plain);
                chain.Add(group);
                laneBottom = Math.Max(laneBottom, group.Bottom);
            }

            var columns = AddCard(new FlowStep(FlowStage.Columns, part), X(FlowStage.Columns), top,
                $"SELECT · {part.ColumnCount} COLUMNS", ColumnLines(q, part), Look.Plain);
            chain.Add(columns);
            columnCards.Add(columns);

            for (var c = 1; c < chain.Count; c++)
                Arrow(new Point(chain[c - 1].Right, chain[c - 1].Top + ArrowRow), new Point(chain[c].Left, chain[c].Top + ArrowRow));
            laneBottom = Math.Max(laneBottom, chain.Max(r => r.Bottom));

            Lane(parts.Count > 1 ? $"PART {i + 1}" : "MAIN QUERY", laneLeft, laneTop, laneRight - laneLeft, laneBottom + 16 - laneTop);
            laneTop = laneBottom + 36;
        }
        var lanesBottom = laneTop - 20;
        bottom = Math.Max(bottom, lanesBottom);

        // Combine, sort, result.
        var mergeTop = parts.Count == 1 ? columnCards[0].Top : Math.Max(FirstRow, (FirstRow + lanesBottom) / 2 - 50);
        var previous = columnCards[0];
        if (parts.Count > 1)
        {
            var combine = AddCard(new FlowStep(FlowStage.Combine, null), X(FlowStage.Combine), mergeTop, "COMBINE", CombineLines(q), Look.Plain);
            foreach (var lane in columnCards)
                Arrow(new Point(lane.Right, lane.Top + ArrowRow), new Point(combine.Left, combine.Top + ArrowRow));
            previous = combine;
        }
        if (sorted)
        {
            var sort = AddCard(new FlowStep(FlowStage.Sort, null), X(FlowStage.Sort), mergeTop, "ORDER BY", SortLines(q), Look.Plain);
            Arrow(new Point(previous.Right, previous.Top + ArrowRow), new Point(sort.Left, sort.Top + ArrowRow));
            previous = sort;
        }
        var result = AddCard(new FlowStep(FlowStage.Result, null), X(FlowStage.Result), mergeTop, "RESULT",
            new[] { $"{parts[0].ColumnCount} columns" }, Look.Result);
        Arrow(new Point(previous.Right, previous.Top + ArrowRow), new Point(result.Left, result.Top + ArrowRow));
        bottom = Math.Max(bottom, result.Bottom);

        _surface.Width = X(stages[^1]) + CardWidth + 40;
        _surface.Height = bottom + 40;

        if (!_cards.ContainsKey(Selected)) Selected = new FlowStep(FlowStage.Result, null);
        Highlight();
    }

    /// <summary>Subquery cards hung under <paramref name="owner"/>; returns the lowest edge.</summary>
    private double Below(Query q, IEnumerable<QueryBlock> subqueries, Rect owner)
    {
        var y = owner.Bottom + 26;
        var lowest = owner.Bottom;
        foreach (var sub in subqueries)
        {
            var rect = AddCard(new FlowStep(FlowStage.Subquery, sub), owner.Left + 16, y, sub.Name ?? "Subselect",
                SubqueryLines(q, sub), Look.Subquery, CardWidth - 32);
            Arrow(new Point(rect.Left + rect.Width / 2, rect.Top), new Point(rect.Left + rect.Width / 2, owner.Bottom), dashed: true);
            y = rect.Bottom + 26;
            lowest = rect.Bottom;
        }
        return lowest;
    }

    // ───────────────────────────── selection ─────────────────────────────

    public void Select(FlowStep step)
    {
        Selected = step;
        Highlight();
        StepSelected?.Invoke(this, step);
    }

    private void Highlight()
    {
        foreach (var (step, (card, look)) in _cards)
        {
            var selected = step == Selected;
            card.BorderThickness = new Thickness(selected ? 2 : look == Look.Subquery ? 1.5 : 1);
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "Lean.AccentBrush" : look switch
            {
                Look.Cte => "Lean.CteBrush",
                Look.Subquery => "Lean.MutedBrush",
                Look.Result => "Lean.GoodBrush",
                _ => "Lean.LineStrongBrush"
            });
        }
    }

    // ───────────────────────────── card text ─────────────────────────────

    private static string StageTitle(FlowStage stage) => stage switch
    {
        FlowStage.Cte => "Build CTEs",
        FlowStage.Sources => "Sources & joins",
        FlowStage.Filter => "Filter (WHERE)",
        FlowStage.Group => "Group",
        FlowStage.Columns => "Columns",
        FlowStage.Combine => "Combine",
        FlowStage.Sort => "Sort",
        _ => "Result"
    };

    private static List<string> SourceLines(QueryBlock b)
    {
        if (b.IsRaw) return new List<string> { "≡ SQL kept as written" };
        if (b.Tables.Count == 0) return new List<string> { "(no sources yet)" };
        var (root, steps) = SqlGenerator.JoinOrder(b);
        var lines = new List<string> { $"▦ {root.Alias}  {SourceName(root)}" };
        foreach (var (table, kind) in steps)
        {
            var keyword = kind switch
            {
                JoinKind.Inner => "⋈ INNER",
                JoinKind.Left => "⟕ LEFT",
                JoinKind.Right => "⟖ RIGHT",
                JoinKind.Full => "⟗ FULL",
                _ => "× CROSS"
            };
            lines.Add($"{keyword} {table.Alias}  {SourceName(table)}");
        }
        return lines;
    }

    private static string SourceName(BuilderTable t) => t.Kind switch
    {
        SourceKind.Cte => $"{t.Name} (CTE)",
        SourceKind.Subquery => $"{t.Name} (subselect ↓)",
        _ => t.DisplayName
    };

    private static List<string> FilterLines(Query q, QueryBlock b) =>
        b.Filters.Select((c, i) => (i == 0 ? "" : c.Connector + " ") + Summary(q, c)).ToList();

    /// <summary>A condition on one line: the generator's own SQL, with subqueries shown as a card below.</summary>
    private static string Summary(Query q, Condition c) =>
        !c.UsesSubquery ? SqlGenerator.ConditionText(q, c)
        : c.Op is CompareOp.Exists or CompareOp.NotExists ? $"{SqlGenerator.OperatorText(c.Op)} (subselect ↓)"
        : $"{SqlGenerator.Column(c.Left)} {SqlGenerator.OperatorText(c.Op)} (subselect ↓)";

    private static List<string> GroupLines(Query q, QueryBlock b) =>
        SqlGenerator.GroupText(q, b) is { Length: > 0 } text ? text.Split('\n').ToList() : new List<string> { "(grouped)" };

    private static List<string> ColumnLines(Query q, QueryBlock b)
    {
        if (b.IsRaw) return new List<string> { b.RawColumns is { } raw ? $"{raw.Count} columns" : "columns as written", "(kept as written)" };
        var lines = new List<string>();
        var options = (b.Distinct ? "DISTINCT " : "") + (b.UseTop && b.TopValue.Trim().Length > 0 ? $"TOP ({b.TopValue.Trim()})" : "");
        if (options.Length > 0) lines.Add(options.Trim());
        if (b.Outputs.Count == 0)
        {
            lines.Add("* (every column)");
            return lines;
        }
        var names = b.OutputNames();
        const int shown = 6;
        for (var i = 0; i < Math.Min(shown, b.Outputs.Count); i++)
        {
            var output = b.Outputs[i];
            var text = output.Case is { } c
                ? SqlGenerator.Wrap(output.Agg, SqlGenerator.CaseSummary(c)) // the full CASE is in the SQL panel
                : SqlGenerator.OutputExpression(q, output);
            var name = SqlGenerator.Name(names[i]);
            lines.Add(text == name || text.EndsWith("." + name) ? text : $"{text} AS {name}");
        }
        if (b.Outputs.Count > shown) lines.Add($"+ {b.Outputs.Count - shown} more");
        return lines;
    }

    private static List<string> CteLines(Query q, QueryBlock cte)
    {
        var lines = SourceLines(cte);
        if (cte.Filters.Count > 0)
            lines.Add("WHERE " + Summary(q, cte.Filters[0]) + (cte.Filters.Count > 1 ? $" +{cte.Filters.Count - 1}" : ""));
        if (cte.IsGrouped) lines.Add(GroupLines(q, cte)[0]);
        lines.Add($"→ {cte.ColumnCount} columns");
        return lines;
    }

    private static List<string> SubqueryLines(Query q, QueryBlock sub)
    {
        var lines = SourceLines(sub);
        if (sub.Filters.Count > 0)
            lines.Add("WHERE " + Summary(q, sub.Filters[0]) + (sub.Filters.Count > 1 ? $" +{sub.Filters.Count - 1}" : ""));
        return lines;
    }

    private static List<string> CombineLines(Query q)
    {
        var lines = new List<string> { "Part 1" };
        for (var i = 1; i < q.Parts.Count; i++) lines.Add($"{SqlGenerator.SetOperatorText(q.SetOps[i - 1])} Part {i + 1}");
        var counts = q.Parts.Select(p => p.ColumnCount).ToList();
        lines.Add(counts.Distinct().Count() == 1
            ? $"✓ {counts[0]} columns each"
            : "⚠ column counts differ: " + string.Join(", ", counts));
        return lines;
    }

    private static List<string> SortLines(Query q)
    {
        var first = q.Parts[0];
        var names = first.OutputNames();
        var lines = q.OrderBy.Select(s =>
            (s.Raw ?? (s.Output != null ? names[first.Outputs.IndexOf(s.Output)] : s.Column?.ToString() ?? "?")) +
            (s.Descending ? " DESC" : " ASC")).ToList();
        if (q.Suffix.Trim().Length > 0) lines.Add(q.Suffix.Trim().Split('\n')[0]);
        return lines;
    }

    // ───────────────────────────── drawing ─────────────────────────────

    private Rect AddCard(FlowStep step, double x, double y, string title, IReadOnlyList<string> lines, Look look, double width = CardWidth)
    {
        var height = PadY * 2 + TitleHeight + lines.Count * LineHeight;

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, look == Look.Result ? "Lean.GoodBrush" : "Lean.SubtleTextBrush");
        var header = new DockPanel { Height = TitleHeight, LastChildFill = true };
        if (look is Look.Cte or Look.Subquery)
        {
            var badge = TableBox.KindBadge(look == Look.Cte ? SourceKind.Cte : SourceKind.Subquery);
            DockPanel.SetDock(badge, Dock.Left);
            header.Children.Add(badge);
        }
        header.Children.Add(titleText);

        var stack = new StackPanel();
        stack.Children.Add(header);
        foreach (var line in lines)
        {
            var text = new TextBlock
            {
                Text = line,
                Height = LineHeight,
                FontSize = 11.5,
                FontFamily = (FontFamily)Application.Current.FindResource("CodeFont"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = line
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
            stack.Children.Add(text);
        }

        var card = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(PadX, PadY, PadX, PadY),
            Child = stack,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = step.Block != null ? "Click to see its SQL · double-click to edit it on the canvas" : "Click to see its SQL"
        };
        card.SetResourceReference(Border.BackgroundProperty, look == Look.Cte ? "Lean.CteBg" : "Lean.PanelBg");
        card.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2 && step.Block != null) OpenRequested?.Invoke(this, step.Block);
            else Select(step);
        };

        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);
        Panel.SetZIndex(card, 2);
        _surface.Children.Add(card);
        _cards[step] = (card, look);
        return new Rect(x, y, width, height);
    }

    private void StepHeader(int number, string title, double x)
    {
        var numberText = new TextBlock { Text = number.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        numberText.SetResourceReference(TextBlock.ForegroundProperty, "Lean.OnAccentBrush");
        var circle = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Child = numberText, Margin = new Thickness(0, 0, 8, 0) };
        circle.SetResourceReference(Border.BackgroundProperty, "Lean.AccentBrush");
        var label = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(circle);
        row.Children.Add(label);
        Canvas.SetLeft(row, x);
        Canvas.SetTop(row, 14);
        _surface.Children.Add(row);
    }

    private void Lane(string title, double x, double y, double width, double height)
    {
        var label = new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 7, 0, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        var lane = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = label,
            IsHitTestVisible = false
        };
        lane.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        Canvas.SetLeft(lane, x);
        Canvas.SetTop(lane, y);
        Panel.SetZIndex(lane, 0);
        _surface.Children.Add(lane);
    }

    /// <summary>A curved arrow from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private void Arrow(Point a, Point b, string brushKey = "Lean.SubtleTextBrush", bool dashed = false)
    {
        var horizontal = Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y);
        var c1 = horizontal ? new Point((a.X + b.X) / 2, a.Y) : new Point(a.X, (a.Y + b.Y) / 2);
        var c2 = horizontal ? new Point((a.X + b.X) / 2, b.Y) : new Point(b.X, (a.Y + b.Y) / 2);
        var end = new Point(b.X - (horizontal ? 2 : 0), b.Y + (horizontal ? 0 : b.Y < a.Y ? 2 : -2));
        var geometry = new PathGeometry(new[] { new PathFigure(a, new[] { new BezierSegment(c1, c2, end, true) }, false) });
        var line = new Path { Data = geometry, StrokeThickness = 1.6, IsHitTestVisible = false };
        line.SetResourceReference(Shape.StrokeProperty, brushKey);
        if (dashed) line.StrokeDashArray = new DoubleCollection { 4, 3 };

        // Arrow head, pointing along the curve's last direction.
        var dir = end - c2;
        if (dir.Length < 0.01) dir = end - a;
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);
        var head = new Polygon
        {
            Points = new PointCollection { end, end - dir * 8 + normal * 4, end - dir * 8 - normal * 4 },
            IsHitTestVisible = false
        };
        head.SetResourceReference(Shape.FillProperty, brushKey);

        Panel.SetZIndex(line, 1);
        Panel.SetZIndex(head, 1);
        _surface.Children.Add(line);
        _surface.Children.Add(head);
    }
}
