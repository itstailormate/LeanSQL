using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The grid for one result set. The look and the behaviour come from the ResultGrid style in App.xaml.
/// This class adds only the items that depend on the data: columns, row numbers and copy.
/// </summary>
public sealed class ResultGrid : DataGrid
{
    private readonly double _minRowHeaderWidth;
    private int _rowNumberDigits = -1;

    public ResultSet Result { get; }

    public ResultGrid(ResultSet result)
    {
        Result = result;
        Style = (Style)Application.Current.FindResource("ResultGrid");
        ItemsSource = result.Rows;

        for (var i = 0; i < result.Columns.Length; i++)
        {
            Columns.Add(new DataGridTextColumn
            {
                Header = HeaderFor(result.Columns[i], json: false),
                Binding = new Binding($"[{i}]") { Mode = BindingMode.OneTime, TargetNullValue = ResultText.NullText },
                ElementStyle = NullAwareTextStyle(i)
            });
        }

        _minRowHeaderWidth = RowHeaderWidth;
        RowsAdded();
        LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString("N0");
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) =>
        {
            Copy(includeHeaders: false);
            e.Handled = true;
        }));
        PreviewKeyDown += (_, e) =>
        {
            if (KeyBindings.Matches(AppCommand.OpenJson, e))
            {
                if (CurrentCell is { Item: { } item, Column: { } column }) RequestJson(item, Columns.IndexOf(column));
                e.Handled = true;
                return;
            }
            if (!KeyBindings.Matches(AppCommand.CopyWithHeaders, e)) return;
            Copy(includeHeaders: true);
            e.Handled = true;
        };
        MouseDoubleClick += (_, e) =>
        {
            // A double-click on a cell of a JSON column opens it in the JSON viewer.
            var cell = VisualTree.FindParent<DataGridCell>(e.OriginalSource as DependencyObject);
            if (cell?.DataContext is not { } item || cell.Column == null) return;
            var column = Columns.IndexOf(cell.Column);
            if (!JsonColumns.Contains(column)) return;
            RequestJson(item, column);
            e.Handled = true;
        };
        PreviewMouseRightButtonDown += OnRightButtonDown;
        // If you drag the edge of a column, the automatic width limit for that column goes away. Then you can make the
        // column as wide as necessary.
        AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
            new System.Windows.Controls.Primitives.DragStartedEventHandler((_, e) =>
            {
                if ((e.OriginalSource as FrameworkElement)?.TemplatedParent is not System.Windows.Controls.Primitives.DataGridColumnHeader { Column: { } column }) return;
                // The left edge grip of a header changes the size of the column before it.
                var index = column.DisplayIndex;
                foreach (var c in Columns.Where(c => c.DisplayIndex == index || c.DisplayIndex == index - 1)) LiftWidthCap(c);
            }));
        ContextMenu = BuildMenu();
    }

    // ───────────────────────────── right-click menu ─────────────────────────────

    /// <summary>The cell where the menu opened (the right-clicked cell), for Copy value and Copy column name.</summary>
    private (object Row, int Column)? _menuCell;

    /// <summary>A right-click on a cell outside the selection selects that cell first, the same as in Excel and SSMS.</summary>
    private void OnRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _menuCell = null;
        var cell = VisualTree.FindParent<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell?.DataContext is not { } row || cell.Column == null) return;
        _menuCell = (row, Columns.IndexOf(cell.Column));
        if (cell.IsSelected) return;
        SelectedCells.Clear();
        var info = new DataGridCellInfo(row, cell.Column);
        SelectedCells.Add(info);
        CurrentCell = info;
        cell.Focus();
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string? gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        Item("Copy", "Ctrl+C", () => Copy(includeHeaders: false));
        var withHeaders = Item("Copy with headers", null, () => Copy(includeHeaders: true));
        var value = Item("Copy value", null, CopyValue);
        value.ToolTip = "The right-clicked cell's whole value, as it is (no tabs or quotes added, never cut short)";
        var name = Item("Copy column name", null, () =>
        {
            if (_menuCell is { Column: var column } && column >= 0) ClipboardText.Copy(Result.Columns[column]);
        });
        var separator = new Separator();
        menu.Items.Add(separator);
        var json = Item("Open JSON viewer", null, () =>
        {
            if (_menuCell is { } at) RequestJson(at.Row, at.Column);
        });
        menu.Opened += (_, _) =>
        {
            withHeaders.InputGestureText = KeyBindings.Text(AppCommand.CopyWithHeaders);
            json.InputGestureText = KeyBindings.Text(AppCommand.OpenJson);
            value.IsEnabled = name.IsEnabled = _menuCell != null;
            // Only for a cell that contains JSON.
            var isJson = _menuCell is { } at && at.Column >= 0 && LooksLikeJson(at.Row is string[] cells ? cells[at.Column] : null);
            json.Visibility = separator.Visibility = isJson ? Visibility.Visible : Visibility.Collapsed;
        };
        return menu;
    }

    // ───────────────────────────── column widths ─────────────────────────────

    /// <summary>
    /// The width of a column agrees with its values, to the limit of the grid (600 px). After the user drags the edge of a column,
    /// that column keeps its current width as a start point and has no limit.
    /// </summary>
    private static void LiftWidthCap(DataGridColumn column)
    {
        if (double.IsPositiveInfinity(column.MaxWidth)) return;
        var width = column.ActualWidth;
        column.MaxWidth = double.PositiveInfinity;
        if (width > 0) column.Width = new DataGridLength(width);
    }

    // ───────────────────────────── JSON ─────────────────────────────

    /// <summary>
    /// A cell to show in the JSON viewer: the row index in the rows of the grid, and the column index in the columns of
    /// the result.
    /// </summary>
    public event EventHandler<(int Row, int Column)>? JsonRequested;

    /// <summary>Text columns whose values are JSON (their header shows { }).</summary>
    public HashSet<int> JsonColumns { get; } = new();

    private bool _jsonChecked;

    private void RequestJson(object row, int column)
    {
        var index = IndexOfRow(row);
        if (index >= 0 && column >= 0) JsonRequested?.Invoke(this, (index, column));
    }

    /// <summary>
    /// Marks the columns that contain JSON. It uses the first 20 values that are not NULL or empty. All of them must
    /// look like JSON. It runs one time, when 20 rows are in the grid (or all rows of a shorter result).
    /// </summary>
    public void DetectJsonColumns()
    {
        if (_jsonChecked || (Result.Rows.Count < 20 && !Result.AllRowsShown)) return;
        _jsonChecked = true;
        for (var c = 0; c < Result.Columns.Length; c++)
        {
            var samples = Result.Rows.Take(200).Select(r => r[c]).Where(v => !string.IsNullOrWhiteSpace(v)).Take(20).ToList();
            if (samples.Count == 0 || !samples.All(LooksLikeJson)) continue;
            JsonColumns.Add(c);
            Columns[c].Header = HeaderFor(Result.Columns[c], json: true);
        }
    }

    /// <summary>
    /// True if the value starts like an object or array, and the parse is successful. If the grid shows only the start
    /// of a value, the value counts if it starts correctly. (A read of each long value from the disk only to mark a
    /// header is slow.)
    /// </summary>
    public static bool LooksLikeJson(string? value)
    {
        if (value == null) return false;
        var text = value.AsSpan().TrimStart();
        if (text.IsEmpty || text[0] is not ('{' or '[')) return false;
        if (ResultSet.IsPreview(value)) return true;
        try
        {
            using var _ = CellJson.Parse(value);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>A column header: the name in a TextBlock (this keeps underscores visible), and { } for a JSON column.</summary>
    private static object HeaderFor(string name, bool json)
    {
        var text = new TextBlock { Text = name };
        if (!json) return text;
        var badge = new Border
        {
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(4, 0, 4, 0),
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = KeyBindings.Tip("Holds JSON: double-click a cell, or right-click › Open JSON viewer", AppCommand.OpenJson),
            Child = new TextBlock { Text = "{ }", FontSize = 10.5, FontWeight = FontWeights.SemiBold }
        };
        badge.SetResourceReference(Border.BackgroundProperty, "Lean.CteBg");
        ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, "Syntax.Function");
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { text, badge } };
    }

    /// <summary>The full value of the right-clicked cell (not the 1,000-character preview of the grid). NULL copies as empty.</summary>
    private void CopyValue()
    {
        if (_menuCell is not { } at || at.Column < 0) return;
        var index = IndexOfRow(at.Row);
        var value = index >= 0 ? Result.FullValue(index, at.Column) : null;
        ClipboardText.Copy(value ?? "");
    }

    private int IndexOfRow(object row)
    {
        for (var i = 0; i < Result.Rows.Count; i++)
            if (ReferenceEquals(Result.Rows[i], row)) return i;
        return -1;
    }

    /// <summary>The sheet limit of Excel (1,048,576 rows) minus a header row.</summary>
    private const long ClipboardRowLimit = 1_048_575;

    /// <summary>
    /// Call this before a copy or an export of the full result, when the result is complete. It moves the rows that still wait into the
    /// grid. If rows are missing, it asks the user.
    /// </summary>
    /// <param name="action">"Export" or "Copy", for the question and its button.</param>
    /// <returns>False if the user does not want the incomplete result.</returns>
    public bool PrepareAllRows(string action)
    {
        if (Result.Publish(int.MaxValue) > 0) RowsAdded();
        return ResultText.IncompleteQuestion(Result.Partial, Result.OverflowFailed, action) is not { } question
               || ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Warning, "This result isn't complete", question, action);
    }

    /// <summary>
    /// Copies the selected cells, or all rows of the result if there is no selection. One cell without its header is copied as it is:
    /// without quotes and without a line end, because the user often pastes it into the editor.
    /// </summary>
    public void Copy(bool includeHeaders)
    {
        string text;
        if (!Result.IsComplete && SelectedCells.Count == 0)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Still loading",
                "The whole result can be copied once all rows have arrived. Selected cells can be copied right away.");
            return;
        }

        if (SelectedCells.Count == 0)
        {
            if (Result.TotalRows > ClipboardRowLimit)
            {
                ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Too many rows for the clipboard",
                    $"This result has {Result.TotalRows:N0} rows, more than an Excel sheet holds. Use Export CSV instead.");
                return;
            }
            if (!PrepareAllRows("Copy")) return;
            text = WithWaitCursor(() =>
                ResultText.ToTsv(Result, Result.AllRows(), Enumerable.Range(0, Result.Columns.Length).ToList(), includeHeaders));
        }
        else if (SelectedCells.Count == 1 && !includeHeaders)
        {
            var cell = SelectedCells[0];
            text = Result.FullValue(IndexOfRow(cell.Item), Columns.IndexOf(cell.Column)) ?? ResultText.NullText;
        }
        else
        {
            text = WithWaitCursor(() => SelectedText(includeHeaders));
        }

        ClipboardText.Copy(text);
    }

    /// <summary>
    /// If a screen reader or a different automation program listens, WPF reports each cell to it. For Ctrl+A in a large result, the window
    /// stops for more than a minute. Thus, the grid does not report a large change.
    /// </summary>
    protected override void OnSelectedCellsChanged(SelectedCellsChangedEventArgs e)
    {
        if (e.AddedCells.Count + e.RemovedCells.Count <= 1_000) base.OnSelectedCellsChanged(e);
    }

    private static string WithWaitCursor(Func<string> write)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try { return write(); }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>The selection can have millions of cells. Thus, this goes through it one time.</summary>
    private string SelectedText(bool includeHeaders)
    {
        var indexOf = Columns.Select((column, i) => (column, i)).ToDictionary(c => c.column, c => c.i);
        var usedColumns = new HashSet<DataGridColumn>();
        var cells = new Dictionary<object, bool[]>(ReferenceEqualityComparer.Instance);
        foreach (var cell in SelectedCells)
        {
            if (!cells.TryGetValue(cell.Item, out var selected)) cells.Add(cell.Item, selected = new bool[Columns.Count]);
            selected[indexOf[cell.Column]] = true;
            usedColumns.Add(cell.Column);
        }

        var columns = usedColumns.OrderBy(c => c.DisplayIndex).Select(c => indexOf[c]).ToList();
        var rows = Enumerable.Range(0, Result.Rows.Count).Where(i => cells.ContainsKey(Result.Rows[i])).ToList();
        return ResultText.ToTsv(Result, rows.Select(Result.FullRow), columns, includeHeaders,
            (position, column) => cells[Result.Rows[rows[position]]][column]);
    }

    /// <summary>Call this after rows are published. It makes the row-number column wider when the count gets one more digit.</summary>
    public void RowsAdded()
    {
        DetectJsonColumns();
        var label = Result.Rows.Count.ToString("N0");
        if (label.Length == _rowNumberDigits) return;
        _rowNumberDigits = label.Length;
        RowHeaderWidth = Math.Max(_minRowHeaderWidth, RowNumberWidth(Result.Rows.Count));
    }

    /// <summary>The width for the largest row number in the font of the grid, with space for the padding of the header.</summary>
    private double RowNumberWidth(int largest)
    {
        var text = new FormattedText(largest.ToString("N0"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return Math.Ceiling(text.Width) + 28;
    }

    /// <summary>The cell text style that shows NULL in muted italics.</summary>
    private static Style NullAwareTextStyle(int column)
    {
        var style = new Style(typeof(TextBlock), (Style)Application.Current.FindResource("ResultCellText"));
        var isNull = new DataTrigger { Binding = new Binding($"[{column}]") { Mode = BindingMode.OneTime }, Value = null }; // rows never change
        isNull.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Lean.MutedBrush")));
        isNull.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
        style.Triggers.Add(isNull);
        return style;
    }
}
