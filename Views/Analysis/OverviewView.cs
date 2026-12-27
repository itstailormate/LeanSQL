using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// The Overview tab (§8 of the design): tiles, data volume treemap, largest tables, breakdown, column types, findings, and the
/// tables list with the columns of the selected table. A click on a group, type or finding filters the list. No new query runs.
/// </summary>
internal sealed class OverviewView : Grid, IAnalysisView
{
    private readonly AnalysisWindow _host;
    private GroupBy _groupBy = GroupBy.Schema;
    private LargestBy _largestBy = LargestBy.Size;
    private OverviewFilter _filter = OverviewFilter.None;
    private int? _selectedId;

    private readonly UniformGrid _tiles = new() { Rows = 1 };
    private readonly TreemapView _treemap = new();
    private readonly StackPanel _largest = new();
    private readonly StackPanel _breakdown = new();
    private readonly StackPanel _types = new();
    private readonly StackPanel _findings = new();
    private readonly WrapPanel _filterChips = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly DataGrid _tables;
    private readonly DataGrid _columns;
    private readonly TextBlock _tablesHeading, _breakdownHeading, _columnsHeading;
    private readonly TextBlock _empty = AnalysisUi.Text("", "Lean.MutedBrush", 13);

    public OverviewView(AnalysisWindow host)
    {
        _host = host;
        Margin = new Thickness(6);

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 200 });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.4, GridUnitType.Star), MinHeight = 150 });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 200 });

        // Row 0: Group by
        var groupBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 4) };
        var groupLabel = AnalysisUi.Text("Group by", "Lean.SubtleTextBrush", 12);
        groupLabel.Margin = new Thickness(0, 0, 8, 0);
        groupBar.Children.Add(groupLabel);
        groupBar.Children.Add(new SegmentGroup(["Schema", "App prefix"], 0, i =>
        {
            _groupBy = (GroupBy)i;
            _filter = _filter with { Group = null };
            ShowPicture();
        }));
        Add(groupBar, 0, 0);

        // Row 1: tiles
        _tiles.Margin = new Thickness(0);
        Add(_tiles, 1, 0);

        // Row 2: treemap + largest tables
        var row2 = TwoColumns(3, 2);
        Add(AnalysisUi.Section("Data volume (used size) — click a group to filter, a table to select it", _treemap), row2, 0);
        var largestHead = new DockPanel();
        var largestBy = new SegmentGroup(["Size", "Rows", "Width"], 0, i => { _largestBy = (LargestBy)i; RenderLargest(); });
        largestBy.Margin = new Thickness(0, 0, 0, 6);
        largestBy.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(largestBy, Dock.Top);
        largestHead.Children.Add(largestBy);
        largestHead.Children.Add(Scroll(_largest));
        Add(AnalysisUi.Section($"Largest tables (top {OverviewStats.LargestCount})", largestHead), row2, 1);
        Add(row2, 2, 0);

        // Row 3: breakdown, column types, findings
        var row3 = new Grid();
        foreach (var w in new[] { 3.0, 2.0, 2.0 }) row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        Add(AnalysisUi.Section("By schema", Scroll(_breakdown), out _breakdownHeading), row3, 0);
        Add(AnalysisUi.Section("Column types", Scroll(_types)), row3, 1);
        Add(AnalysisUi.Section("Findings", Scroll(_findings)), row3, 2);
        Add(row3, 3, 0);

        // Row 4: tables list + columns of selected
        var row4 = TwoColumns(3, 2);
        _tables = NewGrid();
        _tables.Columns.Add(TextColumn("Table", "Table", null, bold: true));
        _tables.Columns.Add(TextColumn("Group", "Group"));
        _tables.Columns.Add(TextColumn("Rows", "Rows", "N0", right: true));
        _tables.Columns.Add(TextColumn("Columns", "Columns", null, right: true));
        _tables.Columns.Add(TextColumn("Declared width (bytes)", "WidthText", null, right: true, sortBy: "Width"));
        _tables.Columns.Add(TextColumn("Used size", "UsedText", null, right: true, sortBy: "UsedKb"));
        _tables.Columns.Add(TextColumn("KB per row", "KbPerRowText", null, right: true, sortBy: "KbPerRow"));
        _tables.Columns.Add(TextColumn("Key", "Key"));
        _tables.SelectionChanged += (_, _) =>
        {
            if (_tables.SelectedItem is OverviewTableRow row) { _selectedId = row.Id; ShowColumns(row.Line.Table); }
        };
        _tables.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_tables, (DependencyObject)e.OriginalSource) is DataGridRow r) r.IsSelected = true;
        };
        _tables.ContextMenu = TableMenu();
        _tables.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_tables, (DependencyObject)e.OriginalSource) is DataGridRow { Item: OverviewTableRow row })
                ShowOnMapRequested?.Invoke(this, row.Id);
        };

        var tablesBody = new DockPanel();
        DockPanel.SetDock(_filterChips, Dock.Top);
        tablesBody.Children.Add(_filterChips);
        tablesBody.Children.Add(_tables);
        Add(AnalysisUi.Section("Tables", tablesBody, out _tablesHeading), row4, 0);

        _columns = NewGrid();
        _columns.Columns.Add(TextColumn("#", "Ordinal", null, right: true));
        _columns.Columns.Add(TextColumn("Column", "Name", null, bold: true));
        _columns.Columns.Add(TextColumn("Type", "Type"));
        _columns.Columns.Add(TextColumn("Nullable", "Nullable"));
        _columns.Columns.Add(TextColumn("Key", "Key"));
        Add(AnalysisUi.Section("Columns of selected", _columns, out _columnsHeading), row4, 1);
        Add(row4, 4, 0);

        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.Visibility = Visibility.Collapsed;
        SetRowSpan(_empty, 5);
        Children.Add(_empty);

        _treemap.GroupClicked += (_, g) => SetFilter(_filter with { Group = g });
        _treemap.TableClicked += (_, id) => Select(id);
        host.Events.OnThemeChanged((_, _) => _treemap.ThemeChanged());
    }

    /// <summary>A table selected here (double-click, or the menu). The schema map puts this table in its centre.</summary>
    public event EventHandler<int>? ShowOnMapRequested;

    public IReadOnlyList<(string Label, Action Run)> ExportChoices =>
    [
        ("Column rows (one row per column, all tables)…", () =>
        {
            if (_host.Picture is { } p) FileExport.SaveCsv(this, $"{FileExport.SafeName(_host.Database)} columns.csv", w => AnalysisExport.ColumnRows(w, p));
        }),
        ("Table summary (the tables list as shown)…", () =>
        {
            var lines = _tables.Items.OfType<OverviewTableRow>().Select(r => r.Line).ToList();
            FileExport.SaveCsv(this, $"{FileExport.SafeName(_host.Database)} tables.csv", w => AnalysisExport.TableSummary(w, lines));
        }),
    ];

    public void ApplyFilter(string text) => SetFilter(_filter with { Text = text.Length == 0 ? null : text });

    public void ShowPicture()
    {
        if (_host.Picture is not { } p) return;
        _empty.Text = "No tables here. Every table may be in a schema that is left out.";
        _empty.Visibility = p.Tables.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderTiles(p);
        _treemap.Show(p, _groupBy);
        RenderLargest();
        RenderBreakdown(p);
        RenderTypes(p);
        RenderFindings(p);
        if (_selectedId is { } id && p.Table(id) == null) _selectedId = null;
        RenderTables();
    }

    // ───────────────────────────── sections ─────────────────────────────

    private void RenderTiles(DatabasePicture p)
    {
        var t = OverviewStats.Tiles(p);
        _tiles.Children.Clear();
        _tiles.Columns = 7;
        Tile("Schemas", AnalysisUi.Count(t.Schemas), null);
        Tile("App prefixes", AnalysisUi.Count(t.Prefixes), null);
        Tile("Tables", AnalysisUi.Count(t.Tables), t.EmptyTables > 0 ? $"{AnalysisUi.Count(t.EmptyTables)} empty" : null);
        Tile("Columns", AnalysisUi.Count(t.Columns), null);
        Tile("Rows", AnalysisUi.Count(t.Rows), null);
        Tile("Data size", AnalysisUi.Size(t.UsedKb), null, $"Used {AnalysisUi.Size(t.UsedKb)} · reserved {AnalysisUi.Size(t.ReservedKb)}");
        Tile("Without key", AnalysisUi.Count(t.WithoutKey), null, "No primary key or (non-filtered) unique index — click to list them",
            () => SetFilter(_filter with { Finding = Finding.NoKey }));

        void Tile(string label, string value, string? note, string? tip = null, Action? click = null)
        {
            var stack = new StackPanel();
            stack.Children.Add(AnalysisUi.Text(label, "Lean.SubtleTextBrush", 12));
            stack.Children.Add(AnalysisUi.Text(value, size: 20, weight: FontWeights.SemiBold));
            if (note != null) stack.Children.Add(AnalysisUi.Text(note, "Lean.WarningBrush", 11));
            UIElement content = click == null ? stack : AnalysisUi.ClickRow(stack, click);
            var border = AnalysisUi.Section("", content);
            ((DockPanel)border.Child).Children.RemoveAt(0); // tiles have no heading
            border.ToolTip = tip;
            _tiles.Children.Add(border);
        }
    }

    private void RenderLargest()
    {
        _largest.Children.Clear();
        if (_host.Picture is not { } p) return;
        var lines = OverviewStats.Largest(p, _largestBy, _groupBy);
        double Value(TableLine l) => _largestBy switch { LargestBy.Rows => l.Table.Rows, LargestBy.Width => l.Width, _ => l.Table.UsedKb };
        var max = lines.Count == 0 ? 0 : lines.Max(Value);
        foreach (var line in lines)
        {
            var value = Value(line);
            var text = _largestBy switch
            {
                LargestBy.Rows => AnalysisUi.Count(line.Table.Rows),
                LargestBy.Width => $"{AnalysisUi.Count(line.Width)} B" + (line.MaxColumns > 0 ? $" + {line.MaxColumns} max" : ""),
                _ => AnalysisUi.Size(line.Table.UsedKb),
            };
            var id = line.Table.ObjectId;
            _largest.Children.Add(AnalysisUi.ClickRow(BarRow(line.Table.FullName, max > 0 ? value / max : 0, text), () => Select(id),
                "Select this table in the list"));
        }
        if (lines.Count == 0) _largest.Children.Add(AnalysisUi.Text("No tables.", "Lean.MutedBrush", 12));
    }

    private void RenderBreakdown(DatabasePicture p)
    {
        _breakdownHeading.Text = _groupBy == GroupBy.Schema ? "By schema — click to filter" : "By app prefix — click to filter";
        _breakdown.Children.Clear();
        foreach (var g in OverviewStats.Breakdown(p, _groupBy))
        {
            var group = g.Group;
            var label = $"{(group.Length == 0 ? "(none)" : group)}  ·  {AnalysisUi.Count(g.Tables)} tables · {AnalysisUi.Count(g.Rows)} rows";
            _breakdown.Children.Add(AnalysisUi.ClickRow(BarRow(label, g.Share, $"{AnalysisUi.Size(g.UsedKb)} · {g.Share:P0}"),
                () => SetFilter(_filter with { Group = group })));
        }
    }

    private void RenderTypes(DatabasePicture p)
    {
        _types.Children.Clear();
        foreach (var (type, count) in OverviewStats.ColumnTypes(p))
        {
            var t = type;
            _types.Children.Add(AnalysisUi.ClickRow(AnalysisUi.Pair(t, AnalysisUi.Count(count)), () => SetFilter(_filter with { DataType = t }),
                $"List the tables with a {t} column"));
        }
    }

    private void RenderFindings(DatabasePicture p)
    {
        _findings.Children.Clear();
        var counts = OverviewStats.Findings(p);
        foreach (var (finding, label) in new[]
                 {
                     (Finding.NoKey, "No primary key or unique index"),
                     (Finding.Empty, "Empty tables (0 rows)"),
                     (Finding.WideRow, $"Declared row width over {OverviewStats.WideRowBytes:N0} bytes"),
                     (Finding.HasMax, "Tables with (max) columns"),
                 })
        {
            var f = finding;
            _findings.Children.Add(AnalysisUi.ClickRow(AnalysisUi.Pair(label, AnalysisUi.Count(counts[f]), counts[f] > 0 ? "Lean.WarningBrush" : "Lean.MutedBrush"),
                () => SetFilter(_filter with { Finding = f }), "List these tables"));
        }
        var note = AnalysisUi.Note("A filtered unique index doesn't count as a key.");
        note.FontSize = 11;
        note.Margin = new Thickness(6, 6, 0, 0);
        _findings.Children.Add(note);
    }

    // ───────────────────────────── tables list ─────────────────────────────

    private void SetFilter(OverviewFilter filter)
    {
        _filter = filter;
        RenderTables();
    }

    private void RenderTables()
    {
        if (_host.Picture is not { } p) return;
        var lines = OverviewStats.Tables(p, _groupBy, _filter);
        var sort = _tables.Items.SortDescriptions.ToList();
        var rows = lines.Select(l => new OverviewTableRow(l)).ToList();
        _tables.ItemsSource = rows;
        foreach (var s in sort) _tables.Items.SortDescriptions.Add(s);
        foreach (var c in _tables.Columns)
        {
            var match = sort.FirstOrDefault(s => s.PropertyName == c.SortMemberPath);
            c.SortDirection = match.PropertyName == null ? null : match.Direction;
        }
        _tablesHeading.Text = lines.Count == p.Tables.Count ? $"Tables ({AnalysisUi.Count(lines.Count)})"
            : $"Tables ({AnalysisUi.Count(lines.Count)} of {AnalysisUi.Count(p.Tables.Count)})";

        var selected = rows.FirstOrDefault(r => r.Id == _selectedId);
        // Selected (treemap, Largest tables), but the filters hide it. Continue to show its columns and tell the reason.
        var hidden = selected == null && _selectedId is { } id ? p.Table(id) : null;
        RenderFilterChips(hidden);

        if (selected != null)
        {
            _tables.SelectedItem = selected;
            _tables.ScrollIntoView(selected);
        }
        else if (hidden != null) ShowColumns(hidden);
        else
        {
            _columns.ItemsSource = null;
            _columnsHeading.Text = "Columns of selected";
        }
    }

    private void RenderFilterChips(AnalysedTable? hiddenSelection)
    {
        _filterChips.Children.Clear();
        void Chip(string text, OverviewFilter without)
        {
            var chip = AnalysisUi.SmallButton($"{text}  ✕", () => SetFilter(without), "Remove this filter");
            chip.Margin = new Thickness(0, 0, 4, 0);
            _filterChips.Children.Add(chip);
        }
        if (_filter.Group is { } g) Chip($"{(_groupBy == GroupBy.Schema ? "Schema" : "Prefix")}: {(g.Length == 0 ? "(none)" : g)}", _filter with { Group = null });
        if (_filter.DataType is { } t) Chip($"Has a {t} column", _filter with { DataType = null });
        if (_filter.Finding is { } f) Chip(f switch
        {
            Finding.NoKey => "No key",
            Finding.Empty => "Empty",
            Finding.WideRow => "Wide rows",
            _ => "(max) columns",
        }, _filter with { Finding = null });
        if (!string.IsNullOrWhiteSpace(_filter.Text))
        {
            var note = AnalysisUi.Text($"Filter box: “{_filter.Text}”", "Lean.SubtleTextBrush", 12);
            note.Margin = new Thickness(0, 0, 8, 0);
            _filterChips.Children.Add(note);
        }
        if (_filter.Group != null || _filter.DataType != null || _filter.Finding != null)
            _filterChips.Children.Add(AnalysisUi.SmallButton("Clear", () => SetFilter(OverviewFilter.None with { Text = _filter.Text }), "Clear the filters (not the filter box)"));
        if (hiddenSelection != null)
        {
            var note = AnalysisUi.Text($"{hiddenSelection.FullName} is selected, but the current filters hide it from the list.", "Lean.WarningBrush", 12);
            note.Margin = new Thickness(8, 0, 0, 0);
            _filterChips.Children.Add(note);
        }
        _filterChips.Visibility = _filterChips.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Selects a table in the list (and clears the filters that hide it).</summary>
    private void Select(int id)
    {
        _selectedId = id;
        if (_host.Picture is { } p && p.Table(id) != null && !OverviewStats.Tables(p, _groupBy, _filter).Any(l => l.Table.ObjectId == id))
            _filter = OverviewFilter.None with { Text = _filter.Text };
        RenderTables();
        if (_host.Picture?.Table(id) is { } table) ShowColumns(table);
    }

    private void ShowColumns(AnalysedTable table)
    {
        _columnsHeading.Text = $"Columns of {table.FullName} ({table.Columns.Count})";
        _columns.ItemsSource = table.Columns.Select(c => new OverviewColumnRow(c)).ToList();
    }

    private ContextMenu TableMenu()
    {
        var menu = new ContextMenu();
        var map = new MenuItem { Header = "Show on schema map" };
        map.Click += (_, _) => { if (_tables.SelectedItem is OverviewTableRow r) ShowOnMapRequested?.Invoke(this, r.Id); };
        var top = new MenuItem { Header = "Select top 1000 rows" };
        top.Click += (_, _) =>
        {
            if (_tables.SelectedItem is OverviewTableRow r)
                _host.RequestQuery(new AnalysisQuery(Metadata.SelectTop(r.Line.Table.Schema, r.Line.Table.Name), true));
        };
        menu.Items.Add(map);
        menu.Items.Add(top);
        menu.Opened += (_, _) => map.IsEnabled = top.IsEnabled = _tables.SelectedItem is OverviewTableRow;
        return menu;
    }

    // ───────────────────────────── building blocks ─────────────────────────────

    private void Add(UIElement e, int row, int column)
    {
        SetRow(e, row);
        SetColumn(e, column);
        Children.Add(e);
    }

    private static void Add(UIElement e, Grid grid, int column)
    {
        SetColumn(e, column);
        grid.Children.Add(e);
    }

    private static Grid TwoColumns(double left, double right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(left, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(right, GridUnitType.Star) });
        return g;
    }

    /// <summary>
    /// A list that scrolls. The content stays away from the overlay scrollbar of the app. Thus, the values on the right
    /// stay readable.
    /// </summary>
    private static ScrollViewer Scroll(FrameworkElement content)
    {
        content.Margin = new Thickness(0, 0, 12, 0);
        return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>A label on the left, a value on the right, and a share bar below.</summary>
    private static UIElement BarRow(string label, double share, string value)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
        var name = AnalysisUi.Text(label, size: 12);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = label;
        var val = AnalysisUi.Text(value, "Lean.SubtleTextBrush", 12);
        val.Margin = new Thickness(8, 0, 0, 0);
        SetColumn(val, 1);
        grid.Children.Add(name);
        grid.Children.Add(val);

        var track = new Grid { Margin = new Thickness(0, 1, 0, 0) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(share, 0, 1), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - Math.Clamp(share, 0, 1), GridUnitType.Star) });
        var bar = new Rectangle { RadiusX = 2, RadiusY = 2, MinWidth = share > 0 ? 2 : 0 };
        bar.SetResourceReference(Shape.FillProperty, "Lean.AccentBrush");
        track.Children.Add(bar);
        SetRow(track, 1);
        SetColumnSpan(track, 2);
        grid.Children.Add(track);
        return grid;
    }

    private DataGrid NewGrid()
    {
        var style = new Style(typeof(DataGrid), (Style)FindResource("ResultGrid"));
        style.Setters.Add(new Setter(DataGrid.HeadersVisibilityProperty, DataGridHeadersVisibility.Column));
        style.Setters.Add(new Setter(DataGrid.RowHeaderWidthProperty, 0.0));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Segoe UI")));
        style.Setters.Add(new Setter(DataGrid.SelectionUnitProperty, DataGridSelectionUnit.FullRow));
        style.Setters.Add(new Setter(DataGrid.SelectionModeProperty, DataGridSelectionMode.Single));
        style.Setters.Add(new Setter(DataGrid.CanUserSortColumnsProperty, true));
        return new DataGrid { Style = style };
    }

    private static DataGridTextColumn TextColumn(string header, string path, string? format = null, bool right = false, bool bold = false,
        string? sortBy = null)
    {
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { StringFormat = format, ConverterCulture = CultureInfo.CurrentCulture },
            SortMemberPath = sortBy ?? path,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        if (right)
        {
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            cell.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0)));
            column.ElementStyle = cell;
        }
        return column;
    }
}
