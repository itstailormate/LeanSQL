using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>
/// One source on the builder canvas (a table, a CTE, a subquery or a function call with APPLY). It has a header that you drag to move
/// the box, and a row for each column with a checkbox (include in SELECT) and its aggregate badge.
/// To make a join, drag a column row onto a column of a different box.
/// </summary>
public sealed class TableBox : Border
{
    public const double BoxWidth = 270;
    private const double RowHeight = 26;
    private const double HeaderHeight = 34;
    /// <summary>The maximum number of visible column rows. The other rows scroll in the box.</summary>
    private const int VisibleRows = 10;

    private readonly QueryBlock _block;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroller;
    private long _lastAutoScroll;
    private readonly Dictionary<string, (Border Row, CheckBox Check, Border Badge)> _rowFor = new();
    private string _columnSignature = "";
    private readonly TextBlock _aliasText = new();
    private Border? _header;
    private readonly Button _compactButton;
    private Point? _dragOffset;
    private Point _pressPoint;
    private string? _pressColumn;

    public BuilderTable Table { get; }

    /// <summary>The box moved, or its rows moved (scrolled, compacted). The join lines must be drawn again.</summary>
    public event EventHandler? AnchorsChanged;

    /// <summary>The user dropped a column of a different table onto one of the columns of this table.</summary>
    public event EventHandler<(ColumnRef Dragged, ColumnRef Target)>? ColumnsLinked;

    public event EventHandler? RemoveRequested;
    public event EventHandler? RenameRequested;

    /// <summary>Opens the CTE or subquery that this box reads from, on its own canvas.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Renames the subquery that this box reads from.</summary>
    public event EventHandler? RenameBlockRequested;

    /// <summary>Edits the function call of this box.</summary>
    public event EventHandler? EditApplyRequested;

    /// <summary>Uses the subquery as a joined source (None) or with an APPLY.</summary>
    public event EventHandler<ApplyKind>? UseAsRequested;

    /// <summary>"Run in isolation" for the CTE or subselect of the box. The value is true for a preview.</summary>
    public event EventHandler<bool>? RunAloneRequested;

    /// <summary>"Open as its own Visual Query" for the CTE or subselect of the box.</summary>
    public event EventHandler? OpenAsOwnRequested;

    /// <summary>Gives the reason why the CTE or subselect of the box cannot run alone, or null.</summary>
    public Func<string?>? WhyNotAlone { get; set; }

    public TableBox(QueryBlock block, BuilderTable table)
    {
        _block = block;
        Table = table;
        Width = BoxWidth;
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Lean.PanelBg");
        SetHighlight(false); // the border for this type of source
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.25 };

        _compactButton = HeaderButton("", "");
        SyncCompactButton();
        _compactButton.Click += (_, _) =>
        {
            Table.Compact = !Table.Compact; // kept in the model, so that the layout line keeps it
            SyncCompactButton();
            BuildRows();
            AnchorsChanged?.Invoke(this, EventArgs.Empty);
        };

        // Wide tables: show a maximum of VisibleRows rows, and scroll the other rows in the box.
        _scroller = new ScrollViewer
        {
            Content = _rows,
            MaxHeight = VisibleRows * RowHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        SmoothScroll.SetStep(_scroller, 2 * RowHeight);
        _scroller.ScrollChanged += (_, _) => AnchorsChanged?.Invoke(this, EventArgs.Empty);
        _scroller.PreviewDragOver += AutoScrollWhileDragging;

        var panel = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(_scroller);
        Child = panel;
        BuildRows();
    }

    // ───────────────────────────── header (move, menu) ─────────────────────────────

    private FrameworkElement BuildHeader()
    {
        var close = HeaderButton("✕", "Remove from the query");
        close.Click += (_, _) => RemoveRequested?.Invoke(this, EventArgs.Empty);

        FrameworkElement icon = Table.Kind == SourceKind.Table ? TableIcon() : KindBadge(Table.Kind);

        var name = new TextBlock
        {
            Text = Table.DisplayName,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        _aliasText.FontFamily = (FontFamily)Application.Current.FindResource("CodeFont");
        _aliasText.FontSize = 12;
        _aliasText.Margin = new Thickness(8, 0, 4, 0);
        _aliasText.VerticalAlignment = VerticalAlignment.Center;
        _aliasText.SetResourceReference(TextBlock.ForegroundProperty, "Lean.AccentBrush");

        var dock = new DockPanel { LastChildFill = true };
        foreach (var right in new UIElement[] { close, _compactButton, _aliasText })
        {
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);
        }
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(name);

        var header = new Border
        {
            Height = HeaderHeight,
            Padding = new Thickness(10, 0, 4, 0),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Cursor = Cursors.SizeAll,
            Child = dock,
            ContextMenu = BuildMenu()
        };
        _header = header;
        header.SetResourceReference(BackgroundProperty, Table.Kind == SourceKind.Cte ? "Lean.CteBg" : "Lean.RaisedBg");
        header.SetResourceReference(BorderBrushProperty, "Lean.LineStrongBrush");

        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                (Table.Kind switch
                {
                    SourceKind.Table => RenameRequested,
                    SourceKind.Function => EditApplyRequested,
                    _ => OpenRequested
                })?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            _dragOffset = e.GetPosition(this);
            header.CaptureMouse();
            e.Handled = true;
        };
        header.MouseMove += (_, e) =>
        {
            if (_dragOffset is not { } offset || !header.IsMouseCaptured || Parent is not Canvas canvas) return;
            var p = e.GetPosition(canvas);
            MoveTo(Math.Max(0, p.X - offset.X), Math.Max(0, p.Y - offset.Y));
        };
        header.MouseLeftButtonUp += (_, _) =>
        {
            _dragOffset = null;
            header.ReleaseMouseCapture();
        };

        RefreshState();
        return header;
    }

    /// <summary>The text changes with the aliases of the sources that a call reads. Thus, each refresh sets it again.</summary>
    private string HeaderToolTip() => Table.Kind switch
    {
        SourceKind.Table => $"{Table.Database}.{Table.DisplayName}\nDrag to move · double-click to rename the alias",
        SourceKind.Function => $"{SqlGenerator.ApplyText(Table.Apply)} {Table.Call!.Text()}\nDrag to move · double-click to edit the call",
        SourceKind.Cte => $"CTE {Table.DisplayName}\nDrag to move · double-click to open it on its own canvas",
        _ => $"{(Table.Apply == ApplyKind.None ? "Subselect" : SqlGenerator.ApplyText(Table.Apply))} {Table.DisplayName}\n" +
             "Drag to move · double-click to open it on its own canvas"
    };

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (Table.Kind == SourceKind.Function)
        {
            Add("Edit APPLY…", () => EditApplyRequested?.Invoke(this, EventArgs.Empty));
            menu.Items.Add(new Separator());
        }
        else if (Table.Kind != SourceKind.Table)
        {
            Add(Table.Kind == SourceKind.Cte ? "Open CTE" : "Open subselect", () => OpenRequested?.Invoke(this, EventArgs.Empty));
            IsolationMenu.AddTo(menu, () => WhyNotAlone?.Invoke(), preview => RunAloneRequested?.Invoke(this, preview),
                () => OpenAsOwnRequested?.Invoke(this, EventArgs.Empty));
            if (Table.Kind == SourceKind.Subquery)
            {
                Add("Rename subselect…", () => RenameBlockRequested?.Invoke(this, EventArgs.Empty));
                var useAs = new MenuItem { Header = "Use as" };
                AddUseAs(useAs, Table, kind => UseAsRequested?.Invoke(this, kind));
                menu.Items.Add(useAs);
            }
            menu.Items.Add(new Separator());
        }
        Add("Rename alias…", () => RenameRequested?.Invoke(this, EventArgs.Empty));
        Add("Select all columns", () => SelectAll(true));
        Add("Clear selected columns", () => SelectAll(false));
        menu.Items.Add(new Separator());
        Add("Remove from query", () => RemoveRequested?.Invoke(this, EventArgs.Empty));
        return menu;
    }

    /// <summary>The items Source, CROSS APPLY and OUTER APPLY, with a check mark on the current one.</summary>
    public static void AddUseAs(ItemsControl menu, BuilderTable table, Action<ApplyKind> pick)
    {
        foreach (var kind in Enum.GetValues<ApplyKind>())
        {
            var item = new MenuItem { Header = kind == ApplyKind.None ? "Source" : SqlGenerator.ApplyText(kind), IsChecked = table.Apply == kind };
            item.Click += (_, _) => pick(kind);
            menu.Items.Add(item);
        }
    }

    private void SelectAll(bool selected)
    {
        foreach (var column in Table.Columns)
        {
            var existing = _block.OutputFor(Table, column.Name);
            if (selected && existing == null) _block.Outputs.Add(new OutputColumn { Ref = new ColumnRef(Table, column.Name) });
            if (!selected && existing != null) _block.Outputs.Remove(existing);
        }
        _block.NotifyChanged();
    }

    private void SyncCompactButton()
    {
        _compactButton.Content = Table.Compact ? "▸" : "▾";
        _compactButton.ToolTip = Table.Compact ? "Show all columns" : "Show only selected, joined and key columns";
    }

    private static TextBlock TableIcon()
    {
        var icon = new TextBlock { Text = "▦", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Icon.Table");
        return icon;
    }

    /// <summary>The small "CTE" / "SUB" / "ƒ" label in front of the name of a block or a call.</summary>
    public static Border KindBadge(SourceKind kind)
    {
        var (label, foreground, border) = kind switch
        {
            SourceKind.Cte => ("CTE", "Lean.CteBrush", "Lean.CteBrush"),
            SourceKind.Function => ("ƒ", "Lean.AccentBrush", "Lean.AccentBrush"),
            _ => ("SUB", "Lean.SubtleTextBrush", "Lean.LineStrongBrush")
        };
        var text = new TextBlock { Text = label, FontSize = 9.5, FontWeight = FontWeights.Bold };
        text.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        var badge = new Border
        {
            Child = text,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        badge.SetResourceReference(Border.BorderBrushProperty, border);
        return badge;
    }

    private static Button HeaderButton(string text, string tip) => new()
    {
        Content = text,
        ToolTip = tip,
        Padding = new Thickness(6, 0, 6, 0),
        MinHeight = 0,
        MinWidth = 0,
        Height = 24,
        FontSize = 11,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center
    };

    public void MoveTo(double x, double y)
    {
        Table.X = x;
        Table.Y = y;
        Canvas.SetLeft(this, x);
        Canvas.SetTop(this, y);
        AnchorsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ───────────────────────────── column rows (select, join by drag) ─────────────────────────────

    /// <summary>A line goes to this column: a join uses it, or a call reads it.</summary>
    private bool IsJoined(string column) =>
        _block.Joins.Any(j => j.Conditions.OfType<ColumnCondition>().Any(c =>
            (c.Left.Table == Table && c.Left.Column == column) ||
            (c.RightColumn?.Table == Table && c.RightColumn.Column == column))) ||
        _block.Tables.Any(t => t.Call?.Parts.Any(p => p.Column?.Table == Table && p.Column.Column == column) == true);

    private void BuildRows()
    {
        _rows.Children.Clear();
        _rowFor.Clear();
        var columns = Table.Columns;
        _columnSignature = string.Join("|", columns.Select(c => c.Name + ":" + c.Type));
        foreach (var column in columns)
        {
            if (Table.Compact && !column.IsPrimaryKey && !_block.IsSelected(Table, column.Name) && !IsJoined(column.Name)) continue;
            if (_rowFor.ContainsKey(column.Name)) continue; // SELECT * over a join can give the same name two times
            var row = BuildRow(column);
            _rowFor[column.Name] = row;
            _rows.Children.Add(row.Row);
        }
        if (_rows.Children.Count == 0)
            _rows.Children.Add(new TextBlock
            {
                Text = columns.Count > 0 ? "No columns selected or joined"
                    : Table.Kind == SourceKind.Function ? "The columns of this call aren't known"
                    : "No columns yet: open it and add a source",
                Margin = new Thickness(10, 6, 10, 8), FontSize = 12, Opacity = 0.7
            });
        RefreshState();
    }

    private (Border Row, CheckBox Check, Border Badge) BuildRow(BuilderColumn column)
    {
        var check = new CheckBox
        {
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Include in the SELECT"
        };
        check.Click += (_, _) => _block.SetSelected(Table, column.Name, check.IsChecked == true);

        var type = new TextBlock
        {
            Text = column.Type + (column.IsPrimaryKey ? " · PK" : column.IsForeignKey ? " · FK" : ""),
            FontFamily = (FontFamily)Application.Current.FindResource("CodeFont"),
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        type.SetResourceReference(TextBlock.ForegroundProperty, column.IsPrimaryKey ? "Icon.Key" : "Lean.MutedBrush");

        var name = new TextBlock { Text = column.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

        // GROUP / COUNT / MAX …: what the SELECT does with this column (set in the right panel).
        var badgeText = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, FontFamily = type.FontFamily };
        var badge = new Border
        {
            Child = badgeText,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(check, Dock.Left);
        DockPanel.SetDock(type, Dock.Right);
        DockPanel.SetDock(badge, Dock.Right);
        dock.Children.Add(check);
        dock.Children.Add(type);
        dock.Children.Add(badge);
        dock.Children.Add(name);

        var row = new Border
        {
            Height = RowHeight,
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent, // necessary for hit tests (drag and drop)
            AllowDrop = true,
            Child = dock,
            ToolTip = "Drag onto a column of another table to join on it"
        };

        // A drag can start at all positions on the row, but not on the checkbox.
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsWithin<CheckBox>(e.OriginalSource as DependencyObject)) return;
            _pressPoint = e.GetPosition(this);
            _pressColumn = column.Name;
        };
        row.PreviewMouseLeftButtonUp += (_, _) => _pressColumn = null;
        row.PreviewMouseMove += (_, e) =>
        {
            if (_pressColumn != column.Name || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - _pressPoint;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pressColumn = null;
            DragDrop.DoDragDrop(row, new DataObject(typeof(ColumnRef), new ColumnRef(Table, column.Name)), DragDropEffects.Link);
        };

        // Accept a column from a different table.
        row.DragOver += (_, e) =>
        {
            if (DraggedColumn(e) is not { } dragged) return; // not from this box: the canvas handles it
            e.Effects = dragged.Table != Table ? DragDropEffects.Link : DragDropEffects.None;
            if (dragged.Table != Table) row.SetResourceReference(BackgroundProperty, "Lean.SelectionBrush");
            e.Handled = true;
        };
        row.DragLeave += (_, _) => RefreshState();
        row.Drop += (_, e) =>
        {
            if (DraggedColumn(e) is not { } dragged) return;
            e.Handled = true;
            RefreshState();
            if (dragged.Table != Table)
                ColumnsLinked?.Invoke(this, (dragged, new ColumnRef(Table, column.Name)));
        };

        return (row, check, badge);
    }

    /// <summary>
    /// The wheel does not operate during a drag. Thus, if you hold a dragged column near the top or bottom
    /// edge of the list, the list scrolls. Then you can get to join targets that are not visible.
    /// </summary>
    private void AutoScrollWhileDragging(object sender, DragEventArgs e)
    {
        if (DraggedColumn(e) is not { } dragged || dragged.Table == Table) return;
        var now = Environment.TickCount64;
        if (now - _lastAutoScroll < 40) return;

        var y = e.GetPosition(_scroller).Y;
        var step = y < RowHeight ? -RowHeight / 2 : y > _scroller.ActualHeight - RowHeight ? RowHeight / 2 : 0;
        if (step == 0) return;
        _lastAutoScroll = now;
        _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + step);
    }

    private static ColumnRef? DraggedColumn(DragEventArgs e) =>
        e.Data.GetDataPresent(typeof(ColumnRef)) ? e.Data.GetData(typeof(ColumnRef)) as ColumnRef : null;

    private static bool IsWithin<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d != null;
    }

    /// <summary>A blue border while the mouse is on a join line of this box.</summary>
    public void SetHighlight(bool on)
    {
        if (on)
        {
            SetResourceReference(BorderBrushProperty, "Lean.AccentBrush");
            BorderThickness = new Thickness(2);
            return;
        }
        SetResourceReference(BorderBrushProperty, Table.Kind switch
        {
            SourceKind.Cte => "Lean.CteBrush",
            SourceKind.Subquery => "Lean.MutedBrush",
            _ => "Lean.LineStrongBrush"
        });
        BorderThickness = new Thickness(Table.Kind == SourceKind.Subquery ? 1.5 : 1);
    }

    /// <summary>
    /// Makes the alias, checkboxes and row highlights agree with the model (no new build, so that clicks are not
    /// interrupted).
    /// </summary>
    public void RefreshState()
    {
        _aliasText.Text = Table.Alias;
        if (_header != null) _header.ToolTip = HeaderToolTip();
        var grouped = _block.IsGrouped;
        foreach (var (column, (row, check, badge)) in _rowFor)
        {
            var output = _block.OutputFor(Table, column);
            check.IsChecked = output != null;
            if (output != null) row.SetResourceReference(BackgroundProperty, "Lean.RaisedBg");
            else row.Background = Brushes.Transparent;

            var role = output == null ? null
                : output.Agg != Aggregate.None ? Operators.AggregateText(output.Agg)
                : grouped ? "GROUP" : null;
            var formatted = output is { Steps.Count: > 0 };
            var text = formatted ? (role == null ? "ƒ" : "ƒ " + role) : role;
            badge.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            if (text == null) continue;
            ((TextBlock)badge.Child).Text = text;
            badge.ToolTip = formatted ? "Formatting: " + string.Join(" → ", output!.Steps.Select(Formatting.Summary)) : null;
            var key = output!.Agg != Aggregate.None ? "Lean.CteBrush" : "Lean.AccentBrush";
            ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, key);
            badge.SetResourceReference(Border.BorderBrushProperty, key);
        }
    }

    /// <summary>
    /// Builds the rows again if they depend on the model: the compact view (the selected and joined columns),
    /// or a CTE / subquery whose output columns changed.
    /// </summary>
    public void RefreshRows()
    {
        var signature = Table.Kind == SourceKind.Table ? _columnSignature
            : string.Join("|", Table.Columns.Select(c => c.Name + ":" + c.Type));
        if (Table.Compact || signature != _columnSignature) BuildRows();
        else RefreshState();
    }

    /// <summary>
    /// The attachment point of a join line: the row of the column on the left or right edge. If that row is scrolled out of view, the point
    /// stays at the top or bottom of the list. If the row is not visible in the box, the point is on the header.
    /// </summary>
    public Point Anchor(string? column, bool rightEdge)
    {
        var y = HeaderHeight / 2;
        if (column != null && _rowFor.TryGetValue(column, out var r) && r.Row.ActualHeight > 0)
        {
            var top = _scroller.TranslatePoint(new Point(0, 0), this).Y;
            var row = r.Row.TranslatePoint(new Point(0, RowHeight / 2), this).Y;
            y = Math.Clamp(row, top + 3, Math.Max(top + 3, top + _scroller.ActualHeight - 3));
        }
        return new Point(Table.X + (rightEdge ? BoxWidth : 0), Table.Y + y);
    }
}
