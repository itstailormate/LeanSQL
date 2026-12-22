using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// Draws a <see cref="MapScene"/>: all lines in one OnRender layer, one light box element for each table, and a small label for each
/// guessed link (its menu has Check this link). The selected table and its lines have a highlight. A filter dims the other items.
/// </summary>
internal sealed class MapCanvas : Canvas
{
    private readonly LinesLayer _lines = new();
    private int? _selected;
    private string _filter = "";
    private DatabasePicture? _picture;
    private readonly Dictionary<int, Border> _boxes = new();

    public MapCanvas()
    {
        Background = Brushes.Transparent;
    }

    public event EventHandler<int>? BoxClicked;

    /// <summary>The menu for a table box (right-click).</summary>
    public Func<int, ContextMenu>? BoxMenu { get; set; }

    /// <summary>The menu for the label of a guessed link.</summary>
    public Func<GuessedLink, ContextMenu>? GuessMenu { get; set; }

    public void Show(DatabasePicture picture, MapScene scene, int? selected, string filter)
    {
        _picture = picture;
        _selected = selected;
        _filter = filter;
        Children.Clear();
        _boxes.Clear();
        Width = scene.Size.Width;
        Height = scene.Size.Height;

        _lines.Width = scene.Size.Width;
        _lines.Height = scene.Size.Height;
        _lines.Scene = scene;
        _lines.Selected = selected;
        Children.Add(_lines);

        foreach (var caption in scene.Captions)
        {
            var t = AnalysisUi.Text(caption.Text, "Lean.SubtleTextBrush", 13, FontWeights.SemiBold);
            SetLeft(t, caption.At.X);
            SetTop(t, caption.At.Y);
            Children.Add(t);
        }
        foreach (var box in scene.Boxes) AddBox(box);
        foreach (var line in scene.Lines) if (line.Guess is { } guess) AddGuessLabel(line, guess);

        ApplyLook();
        _lines.InvalidateVisual();
    }

    /// <summary>The selection or the filter changed. Change the style without a new build.</summary>
    public void Restyle(int? selected, string filter)
    {
        _selected = selected;
        _filter = filter;
        _lines.Selected = selected;
        ApplyLook();
        _lines.InvalidateVisual();
    }

    public void ThemeChanged() => _lines.InvalidateVisual();

    public FrameworkElement? BoxElement(int id) => _boxes.GetValueOrDefault(id);

    private void AddBox(MapBox box)
    {
        var stack = new StackPanel();
        var header = new Border { Height = MapScene.HeaderHeight, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(5, 5, 0, 0) };
        header.SetResourceReference(Border.BackgroundProperty, "Lean.ChromeBg");
        var title = AnalysisUi.Text(box.Title, size: 12, weight: FontWeights.SemiBold);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Child = title;
        stack.Children.Add(header);
        foreach (var row in box.Rows)
        {
            var dock = new DockPanel { Height = MapScene.RowHeight, Margin = new Thickness(8, 0, 8, 0) };
            if (row.Marks.Length > 0)
            {
                var marks = AnalysisUi.Text(row.Marks, "Lean.SubtleTextBrush", 10);
                marks.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(marks, Dock.Right);
                dock.Children.Add(marks);
            }
            var name = AnalysisUi.Text(row.Name, size: 11);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            dock.Children.Add(name);
            stack.Children.Add(dock);
        }

        var border = new Border
        {
            Child = stack, Width = box.Rect.Width, Height = box.Rect.Height, CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand, ToolTip = $"{box.Title} — click to select, right-click for more",
        };
        border.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        border.MouseLeftButtonUp += (_, e) => { BoxClicked?.Invoke(this, box.Id); e.Handled = true; };
        border.MouseRightButtonUp += (_, e) =>
        {
            if (BoxMenu?.Invoke(box.Id) is { } menu) { border.ContextMenu = menu; menu.PlacementTarget = border; menu.IsOpen = true; }
            e.Handled = true;
        };
        SetLeft(border, box.Rect.X);
        SetTop(border, box.Rect.Y);
        Children.Add(border);
        _boxes[box.Id] = border;
    }

    private void AddGuessLabel(MapLine line, GuessedLink link)
    {
        var label = new Border { Padding = new Thickness(4, 0, 4, 1), CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand };
        label.SetResourceReference(Border.BackgroundProperty, "Lean.AppBg");
        label.Child = AnalysisUi.Text(line.Label!, "Lean.MutedBrush", 10);
        label.ToolTip = link.Reason + "\nRight-click: Check this link";
        label.MouseRightButtonUp += (_, e) =>
        {
            if (GuessMenu?.Invoke(link) is { } menu) { label.ContextMenu = menu; menu.PlacementTarget = label; menu.IsOpen = true; }
            e.Handled = true;
        };
        label.MouseLeftButtonUp += (_, e) => { BoxClicked?.Invoke(this, link.ChildId); e.Handled = true; };
        label.Loaded += (_, _) =>
        {
            SetLeft(label, line.Middle.X - label.ActualWidth / 2);
            SetTop(label, line.Middle.Y - label.ActualHeight - 2);
        };
        SetLeft(label, line.Middle.X - 40);
        SetTop(label, line.Middle.Y - 16);
        Children.Add(label);
    }

    private void ApplyLook()
    {
        foreach (var (id, border) in _boxes)
        {
            var selected = id == _selected;
            var matches = _filter.Length == 0 || (_picture?.Table(id) is { } t && OverviewStats.Matches(t, _filter));
            border.BorderThickness = new Thickness(selected ? 2 : 1);
            border.SetResourceReference(Border.BorderBrushProperty, selected ? "Lean.AccentBrush" : _filter.Length > 0 && matches ? "Lean.WarningBrush" : "Lean.LineStrongBrush");
            border.Opacity = matches ? 1 : 0.35;
        }
    }

    /// <summary>All lines in one pass: cubic curves, crow's feet at the child end, dashes for not trusted / disabled / guessed.</summary>
    private sealed class LinesLayer : FrameworkElement
    {
        public MapScene Scene { get; set; } = MapScene.Empty;
        public int? Selected { get; set; }

        public LinesLayer() => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            var normal = Theme.Brush("Lean.LineStrongBrush");
            var accent = Theme.Brush("Lean.AccentBrush");
            var muted = Theme.Brush("Lean.MutedBrush");
            var dashes = new DashStyle([4, 3], 0);
            dashes.Freeze();

            // Draw the highlighted lines last, so that they are on top.
            foreach (var line in Scene.Lines.OrderBy(l => Selected != null && (l.ChildId == Selected || l.ParentId == Selected)))
            {
                var hot = Selected != null && (line.ChildId == Selected || line.ParentId == Selected);
                var brush = hot ? accent : line.Kind == MapLineKind.Guessed ? muted : normal;
                var pen = new Pen(brush, hot ? 2 : 1.2);
                if (line.Kind != MapLineKind.Real) pen.DashStyle = dashes;
                pen.Freeze();

                var figure = new PathFigure { StartPoint = line.Start, IsFilled = false };
                figure.Segments.Add(new BezierSegment(line.C1, line.C2, line.End, true));
                var geometry = new PathGeometry([figure]);
                geometry.Freeze();
                dc.DrawGeometry(null, pen, geometry);

                var solid = new Pen(brush, hot ? 2 : 1.2);
                solid.Freeze();
                foreach (var (a, b) in MapScene.CrowsFoot(line)) dc.DrawLine(solid, a, b);
                // The "one" end: a short bar across the line at the parent.
                var d = line.EndDirection;
                dc.DrawLine(solid, new Point(line.End.X + d * 6, line.End.Y - 5), new Point(line.End.X + d * 6, line.End.Y + 5));
            }
        }
    }
}
