using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Services.Plans;
using Microsoft.Win32;
using Path = System.Windows.Shapes.Path;

namespace LeanSQL.Views.Performance;

/// <summary>
/// The Execution plan tab: a summary bar (statement picker when there are several), a missing-index banner,
/// the plan drawn right to left (arrow width = rows, cost bar per operator, warnings) and, on the right, the
/// selected operator's details and the "worth a look" list. Ctrl+wheel zooms; dragging the empty canvas (or with
/// the middle button, anywhere) moves the plan around.
/// </summary>
public sealed class PlanView : Grid
{
    private const double BoxWidth = 178;
    private const double ColumnGap = 64;
    private const double RowGap = 22;
    private const double Margin0 = 24;

    private readonly ComboBox _statements = new() { MinWidth = 260, MaxWidth = 520, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _summary = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _banners = new();
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent };
    private readonly ScaleTransform _zoom = new(1, 1);
    private readonly ScrollViewer _scroller;
    private readonly StackPanel _details = new() { Margin = new Thickness(14, 12, 14, 12) };
    private readonly Dictionary<PlanOperator, Border> _boxes = new();

    private IReadOnlyList<PlanStatement> _plans = Array.Empty<PlanStatement>();
    private PlanStatement? _current;
    private PlanOperator? _selected;

    public PlanView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });

        // Summary bar
        var bar = new DockPanel { LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        actions.Children.Add(SmallButton("Save .sqlplan", SavePlan, "Save the plan as a .sqlplan file (opens in SSMS too)"));
        actions.Children.Add(SmallButton("Copy XML", () => SetClipboard(_current?.DocumentXml), "Copy the plan's XML"));
        bar.Children.Add(actions);
        bar.Children.Add(_title);
        bar.Children.Add(_statements);
        bar.Children.Add(_summary);
        _statements.SelectionChanged += (_, _) =>
        {
            if (_statements.SelectedIndex >= 0 && _statements.SelectedIndex < _plans.Count) ShowStatement(_plans[_statements.SelectedIndex]);
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        var barHost = new Border { Padding = new Thickness(12, 7, 8, 7), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        barHost.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        barHost.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        SetColumnSpan(barHost, 2);
        Children.Add(barHost);

        SetRow(_banners, 1);
        SetColumnSpan(_banners, 2);
        Children.Add(_banners);

        // Plan canvas
        _canvas.LayoutTransform = _zoom;
        _scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _canvas
        };
        _scroller.SetResourceReference(Control.BackgroundProperty, "Lean.CanvasBrush");
        DragPan.SetEnabled(_scroller, true); // middle button anywhere, or left button on the empty canvas, moves the plan around
        _scroller.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            var scale = Math.Clamp(_zoom.ScaleX * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.3, 2.0);
            _zoom.ScaleX = _zoom.ScaleY = scale;
            e.Handled = true;
        };
        SetRow(_scroller, 2);
        Children.Add(_scroller);

        // Details
        var side = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _details };
        var sideHost = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = side };
        sideHost.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        sideHost.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        SetRow(sideHost, 2);
        SetColumn(sideHost, 1);
        Children.Add(sideHost);
    }

    /// <summary>Shows the plans of a run (or a note when none came back).</summary>
    public void Show(IReadOnlyList<PlanStatement> plans)
    {
        _plans = plans;
        _statements.Items.Clear();
        for (var i = 0; i < plans.Count; i++)
            _statements.Items.Add($"Statement {i + 1} of {plans.Count}: {OneLine(plans[i].Text, 70)}");
        _statements.Visibility = plans.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (plans.Count == 0)
        {
            _current = null;
            _title.Text = "No plan";
            _summary.Text = "The script had no statement with a plan (SET, DECLARE, PRINT …), or no plan came back. See Messages.";
            _banners.Children.Clear();
            _canvas.Children.Clear();
            _details.Children.Clear();
            return;
        }

        // Start on the most expensive statement: that's usually the one to look at.
        var start = plans.Select((p, i) => (p, i)).OrderByDescending(x => x.p.Cost).First().i;
        _statements.SelectedIndex = start;
        ShowStatement(plans[start]); // no-op if SelectionChanged already showed it
    }

    private void ShowStatement(PlanStatement plan)
    {
        if (ReferenceEquals(plan, _current)) return;
        _current = plan;
        _title.Text = plan.IsActual ? "Actual plan" : "Estimated plan";
        var parts = new List<string> { "cost " + plan.Cost.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) };
        if (plan.Dop is > 1) parts.Add($"DOP {plan.Dop}");
        if (plan.CompileMs is { } compile) parts.Add("compile " + PlanFormat.Ms(compile));
        if (plan.CpuMs is { } cpu) parts.Add("CPU " + PlanFormat.Ms(cpu));
        if (plan.ElapsedMs is { } elapsed) parts.Add("elapsed " + PlanFormat.Ms(elapsed));
        if (plan.GrantedKb is { } granted && granted > 0)
            parts.Add($"memory grant {PlanFormat.Bytes(granted * 1024.0)}" + (plan.UsedKb is { } used ? $" (used {PlanFormat.Bytes(used * 1024.0)})" : ""));
        _summary.Text = string.Join(" · ", parts);
        ShowBanners(plan);
        Draw(plan);
        Select(plan.Findings.FirstOrDefault(f => f.Operator != null)?.Operator ?? plan.Root);
    }

    // ───────────────────────────── missing index ─────────────────────────────

    private void ShowBanners(PlanStatement plan)
    {
        _banners.Children.Clear();
        foreach (var index in plan.MissingIndexes.Take(3))
        {
            var row = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            buttons.Children.Add(SmallButton("Copy CREATE INDEX", () => SetClipboard(index.CreateStatement()),
                "Copy a CREATE INDEX for it. Check it first: an index speeds up reads and slows down writes."));
            buttons.Children.Add(SmallButton("Open in new query", () => OpenInNewQuery?.Invoke(this, index.CreateStatement()), null));
            row.Children.Add(buttons);
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            var warn = new Run("⚠ Missing index   ") { FontWeight = FontWeights.SemiBold };
            warn.SetResourceReference(TextElement.ForegroundProperty, "Lean.BusyBrush");
            text.Inlines.Add(warn);
            text.Inlines.Add(new Run(
                $"SQL Server estimates {index.Impact:0}% less cost for this query with an index on {index.Describe()}"));
            text.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
            row.Children.Add(text);
            var host = new Border { Padding = new Thickness(12, 6, 8, 6), BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
            host.SetResourceReference(Border.BackgroundProperty, "Lean.CteBg");
            host.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
            _banners.Children.Add(host);
        }
    }

    /// <summary>"Open in new query" on a missing index: the main window opens a query tab with the SQL.</summary>
    public event EventHandler<string>? OpenInNewQuery;

    // ───────────────────────────── drawing ─────────────────────────────

    /// <summary>Draws the plan: boxes where <see cref="PlanLayout"/> puts them, arrows from each input to its parent.</summary>
    private void Draw(PlanStatement plan)
    {
        _canvas.Children.Clear();
        _boxes.Clear();
        if (plan.Root is not { } root) return;

        // Measure every box first: heights differ (warnings, actual rows).
        foreach (var op in root.SelfAndDescendants())
        {
            var box = OperatorBox(op);
            box.Measure(new Size(BoxWidth, double.PositiveInfinity));
            _boxes[op] = box;
        }

        var places = PlanLayout.Arrange(root, op => _boxes[op].DesiredSize.Height, BoxWidth, ColumnGap, RowGap, Margin0);

        // Arrows first (under the boxes): from each input's left edge to its parent's right edge, width by rows.
        var maxRows = Math.Max(1, root.SelfAndDescendants().Max(o => o.Rows));
        foreach (var op in root.SelfAndDescendants())
        {
            var from = places[op];
            foreach (var child in op.Children)
            {
                var to = places[child];
                var y1 = from.Y + 24;
                var y2 = to.Y + 24;
                var x1 = from.X + BoxWidth;
                var x2 = to.X;
                var midX = x1 + ColumnGap / 2;
                var thickness = Math.Clamp(1.5 + 9 * Math.Log10(child.Rows + 1) / Math.Log10(maxRows + 1), 1.5, 10.5);
                var line = new Path
                {
                    Data = Geometry.Parse(FormattableString.Invariant($"M {x2},{y2} L {midX},{y2} L {midX},{y1} L {x1},{y1}")),
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false
                };
                line.SetResourceReference(Shape.StrokeProperty, child.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.LineStrongBrush");
                _canvas.Children.Add(line);

                var label = new TextBlock { Text = PlanFormat.Rows(child.Rows), FontSize = 10.5, IsHitTestVisible = false }; // clicks fall through to the canvas (pan)
                label.SetResourceReference(TextBlock.ForegroundProperty, child.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.MutedBrush");
                Canvas.SetLeft(label, midX + 4);
                Canvas.SetTop(label, y2 - 16 - thickness / 2);
                _canvas.Children.Add(label);
            }
        }

        foreach (var (op, box) in _boxes)
        {
            Canvas.SetLeft(box, places[op].X);
            Canvas.SetTop(box, places[op].Y);
            _canvas.Children.Add(box);
        }

        _canvas.Width = places.Values.Max(p => p.X) + BoxWidth + Margin0;
        _canvas.Height = _boxes.Max(b => places[b.Key].Y + b.Value.DesiredSize.Height) + Margin0;
        _scroller.ScrollToHome();
    }

    private Border OperatorBox(PlanOperator op)
    {
        var panel = new StackPanel();
        var name = new TextBlock { Text = op.Physical, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
        panel.Children.Add(name);

        var what = op.Object ?? (op.Logical != op.Physical ? op.Logical : null);
        if (what != null) panel.Children.Add(Muted(what, mono: op.Object != null));

        // Cost bar and share
        var cost = new DockPanel { Margin = new Thickness(0, 5, 0, 2) };
        var pct = new TextBlock { Text = PlanFormat.Pct(op.CostShare), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
        pct.SetResourceReference(TextBlock.ForegroundProperty, op.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.SubtleTextBrush");
        DockPanel.SetDock(pct, Dock.Right);
        cost.Children.Add(pct);
        var track = new Border { Height = 5, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        track.SetResourceReference(Border.BackgroundProperty, "Lean.LineBrush");
        var fill = new Border { Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(2, 110 * op.CostShare) };
        fill.SetResourceReference(Border.BackgroundProperty, op.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.AccentBrush");
        cost.Children.Add(new Grid { Children = { track, fill } });
        panel.Children.Add(cost);

        // Rows: estimated vs actual, with the misestimate when it's large
        var off = op.Misestimate ?? 0;
        var rows = op.ActualRows is { } actual
            ? (off >= 10
                ? $"est {PlanFormat.Rows(op.EstimatedRows)} · act {PlanFormat.Rows(actual)} ×{PlanFormat.Number(off)}"
                : $"{PlanFormat.Rows(actual)} rows")
            : $"est {PlanFormat.Rows(op.EstimatedRows)} rows";
        var rowsText = Muted(rows, mono: false);
        if (off >= 10) rowsText.SetResourceReference(TextBlock.ForegroundProperty, "Lean.BusyBrush");
        panel.Children.Add(rowsText);

        foreach (var warning in op.Warnings)
        {
            var w = new TextBlock { Text = "⚠ " + warning, FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = warning };
            w.SetResourceReference(TextBlock.ForegroundProperty, "Lean.BusyBrush");
            panel.Children.Add(w);
        }

        var box = new Border
        {
            Width = BoxWidth,
            Padding = new Thickness(10, 7, 10, 8),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Child = panel,
            Cursor = Cursors.Hand,
            ToolTip = $"{op.Physical}{(op.Logical != op.Physical ? " · " + op.Logical : "")}{(op.Object != null ? "\n" + op.Object : "")}"
        };
        box.SetResourceReference(Border.BackgroundProperty, "Lean.RaisedBg");
        box.SetResourceReference(Border.BorderBrushProperty, op.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.LineStrongBrush");
        box.MouseLeftButtonUp += (_, _) => Select(op);
        return box;
    }

    private void Select(PlanOperator? op)
    {
        if (_selected != null && _boxes.TryGetValue(_selected, out var old))
        {
            old.BorderThickness = new Thickness(1);
            old.SetResourceReference(Border.BorderBrushProperty, _selected.CostShare >= 0.4 ? "Lean.ErrorBrush" : "Lean.LineStrongBrush");
        }
        _selected = op;
        if (op != null && _boxes.TryGetValue(op, out var box))
        {
            box.BorderThickness = new Thickness(2);
            box.SetResourceReference(Border.BorderBrushProperty, "Lean.AccentBrush");
            box.BringIntoView();
        }
        ShowDetails();
    }

    // ───────────────────────────── details ─────────────────────────────

    private void ShowDetails()
    {
        _details.Children.Clear();
        if (_selected is { } op)
        {
            _details.Children.Add(Heading("SELECTED OPERATOR"));
            var title = new TextBlock { Text = op.Physical + (op.Logical != op.Physical ? " · " + op.Logical : ""), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 4, 0, 6), TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
            _details.Children.Add(title);
            if (op.Object != null) Property("Object", op.Object);
            Property("Cost", $"{PlanFormat.Pct(op.CostShare)} ({op.OwnCost.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})");
            Property("Subtree cost", op.SubtreeCost.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            Property("Estimated rows", PlanFormat.Number(op.EstimatedRows));
            if (op.ActualRows is { } actual) Property("Actual rows", PlanFormat.Number(actual));
            if (op.ActualExecutions is { } runs) Property("Executions", PlanFormat.Number(runs));
            if (op.LogicalReads is { } reads) Property("Logical reads", PlanFormat.Number(reads));
            if (op.ExecutionMode != null) Property("Execution mode", op.ExecutionMode + (op.Parallel ? ", parallel" : ""));
            foreach (var warning in op.Warnings) Property("Warning", warning, warn: true);
        }

        if (_current is { Findings.Count: > 0 } plan)
        {
            _details.Children.Add(Heading($"WORTH A LOOK · {plan.Findings.Count}", top: 18));
            foreach (var finding in plan.Findings)
            {
                var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), Cursor = finding.Operator != null ? Cursors.Hand : null };
                var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
                dot.SetResourceReference(Shape.FillProperty, finding.Serious ? "Lean.ErrorBrush" : "Lean.BusyBrush");
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                var text = new TextBlock { Text = finding.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
                row.Children.Add(text);
                if (finding.Operator is { } target) row.MouseLeftButtonUp += (_, _) => Select(target);
                _details.Children.Add(row);
            }
        }
    }

    private void Property(string name, string value, bool warn = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var label = new TextBlock { Text = name, FontSize = 12, Margin = new Thickness(0, 0, 12, 0), MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        var text = new TextBlock { Text = value, FontSize = 12, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Lean.BusyBrush" : "Lean.TextBrush");
        row.Children.Add(text);
        _details.Children.Add(row);
    }

    private static TextBlock Heading(string text, double top = 0)
    {
        var heading = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 2) };
        heading.SetResourceReference(StyleProperty, "PanelHeading");
        return heading;
    }

    private static TextBlock Muted(string text, bool mono)
    {
        var t = new TextBlock { Text = text, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text };
        if (mono) t.SetResourceReference(TextBlock.FontFamilyProperty, "CodeFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        return t;
    }

    private static Button SmallButton(string text, Action click, string? tip)
    {
        var button = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
        button.SetResourceReference(StyleProperty, "SmallButton");
        button.Click += (_, _) => click();
        return button;
    }

    private static string OneLine(string text, int max)
    {
        var one = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= max ? one : one[..(max - 1)] + "…";
    }

    private static void SetClipboard(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { /* clipboard busy; the user can retry */ }
    }

    private void SavePlan()
    {
        if (_current is not { } plan) return;
        var dialog = new SaveFileDialog { Filter = "Execution plan (*.sqlplan)|*.sqlplan", FileName = "plan.sqlplan" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, plan.DocumentXml, new UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, "Couldn't save the plan", ex.Message);
        }
    }
}
