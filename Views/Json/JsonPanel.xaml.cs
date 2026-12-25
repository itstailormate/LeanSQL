using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;
using LeanSQL.Builder;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>
/// The user wants a query for a value of the JSON viewer. <see cref="Texts"/> are values of the JSON column (a copy).
/// </summary>
public sealed record JsonWriteRequest(ResultSource? Source, IReadOnlyList<string> Columns, int JsonColumn, IReadOnlyList<string?> Texts,
    JsonTarget Target);

/// <summary>
/// The JSON viewer next to the results. It shows the full value of one cell as a tree (or as indented text). You can step
/// through the rows of the column, or follow the grid. If you select a value, the viewer shows its SQL JSON path, prepared
/// JSON_VALUE / JSON_QUERY calls, and an array of objects as a table.
/// </summary>
public partial class JsonPanel : UserControl
{
    private readonly List<JsonDocument> _documents = new();
    private ResultGrid? _grid;
    private int _row = -1;
    private int _column = -1;
    private JsonNode? _root;
    private List<JsonNode> _matches = new();
    private int _match = -1;
    private bool _textForced; // changed to Text because the value is not JSON (the user did not change it)

    public JsonPanel()
    {
        InitializeComponent();
        _pickedKeys = new PickSet<DataGridColumn>(MarkKey);
        TextView.Options.EnableEmailHyperlinks = false; // the search for addresses is slow in a long line
        TextView.TextArea.TextView.ElementGenerators.Add(new LongLineCut());
    }

    /// <summary>The grid whose cell the panel shows. Null if it shows nothing.</summary>
    public ResultGrid? ShownGrid => _grid;

    /// <summary>✕: the host hides the panel.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Write OPENJSON query, Extract fields or Extract field, for the selected value.</summary>
    public event EventHandler<JsonWriteRequest>? JsonQueryRequested;

    /// <summary>
    /// Shows a cell of <paramref name="grid"/>: the row index in its rows, and the column index in the columns of the
    /// result.
    /// </summary>
    public void Show(ResultGrid grid, int row, int column)
    {
        if (!ReferenceEquals(_grid, grid))
        {
            if (_grid != null) _grid.CurrentCellChanged -= Grid_CurrentCellChanged;
            _grid = grid;
            _grid.CurrentCellChanged += Grid_CurrentCellChanged;
        }
        _row = row;
        _column = column;
        Load();
    }

    /// <summary>The results that it showed are gone (a new run). Remove them.</summary>
    public void Detach()
    {
        if (_grid != null) _grid.CurrentCellChanged -= Grid_CurrentCellChanged;
        _grid = null;
        _root = null;
        Tree.ItemsSource = null;
        TextView.Text = "";
        _textOf = null;
        FreeDocuments();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    // ───────────────────────────── loading a value ─────────────────────────────

    private void Load()
    {
        if (_grid is not { } grid || _row < 0 || _row >= grid.Result.Rows.Count) return;
        var result = grid.Result;
        var text = result.FullValue(_row, _column);

        ColumnText.Text = result.Columns[_column];
        WhereText.Text = $"row {_row + 1:N0} of {result.Rows.Count:N0}" + (text != null ? $" · {Size(text.Length)}" : "");
        PrevRowButton.IsEnabled = _row > 0;
        NextRowButton.IsEnabled = _row < result.Rows.Count - 1;

        FreeDocuments();
        _root = null;
        Tree.ItemsSource = null;
        DetailsPane.Visibility = Visibility.Collapsed;
        ClearFind();

        if (text == null)
        {
            SetStatus("Lean.MutedBrush", "NULL");
            TextView.Text = "";
            _textOf = null;
            return;
        }

        try
        {
            var doc = JsonText.Parse(text, out var forSqlServer);
            _documents.Add(doc);
            _root = JsonNode.Root(doc.RootElement, _documents.Add);
            Tree.ItemsSource = new[] { _root };
            ShowTextIfVisible();
            var (values, depth) = Measure(doc.RootElement);
            var size = $"{values:N0} values · depth {depth}";
            if (forSqlServer) SetStatus("Lean.GoodBrush", $"Valid JSON · {size}");
            else SetStatus("Lean.WarningBrush", $"Not valid JSON for SQL Server (comment or trailing comma) · {size}");
            TreeMode.IsEnabled = true;
            if (_textForced) TreeMode.IsChecked = true; // back to the tree after a row that was not JSON
            _textForced = false;
        }
        catch (JsonException ex)
        {
            // Not JSON (or cut short): show the text without a change, with the caret where the parse stopped.
            TextView.Text = text;
            _textOf = null;
            TreeMode.IsEnabled = false;
            _textForced |= TextMode.IsChecked != true;
            TextMode.IsChecked = true;
            var line = (int)(ex.LineNumber ?? 0) + 1;
            var column = (int)(ex.BytePositionInLine ?? 0) + 1;
            SetStatus("Lean.ErrorBrush", $"Not valid JSON: stops at line {line}, position {column}");
            if (line <= TextView.Document.LineCount)
            {
                var docLine = TextView.Document.GetLineByNumber(line);
                TextView.CaretOffset = docLine.Offset + Math.Min(column - 1, docLine.Length);
                TextView.ScrollToLine(line);
            }
        }
    }

    /// <summary>
    /// The app writes the indented text only if Text view shows (or starts to show). Thus, if you step through rows
    /// in Tree view, the app does not format and lay out each value two times.
    /// </summary>
    private void ShowTextIfVisible()
    {
        if (_root == null || TextMode.IsChecked != true) return;
        if (!ReferenceEquals(_textOf, _root))
        {
            TextView.Text = _root.ToJson(indented: true);
            _textOf = _root;
        }
    }

    private JsonNode? _textOf; // the root that TextView shows now

    private void SetStatus(string brush, string text)
    {
        StatusDot.SetResourceReference(Shape.FillProperty, brush);
        StatusText.Text = text;
    }

    private static string Size(int chars) => chars < 1024 ? $"{chars:N0} chars" : $"{chars / 1024.0:N1} K chars";

    private static (int Values, int Depth) Measure(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
            {
                int values = 0, depth = 0;
                foreach (var p in e.EnumerateObject())
                {
                    var (v, d) = Measure(p.Value);
                    values += v;
                    depth = Math.Max(depth, d);
                }
                return (values, depth + 1);
            }
            case JsonValueKind.Array:
            {
                int values = 0, depth = 0;
                foreach (var item in e.EnumerateArray())
                {
                    var (v, d) = Measure(item);
                    values += v;
                    depth = Math.Max(depth, d);
                }
                return (values, depth + 1);
            }
            default:
                return (1, 0);
        }
    }

    /// <summary>
    /// Only for a new value (<see cref="Load"/>) and at the end (<see cref="Detach"/>). Not in Unloaded: it also occurs when the user looks at
    /// a different query tab, and the nodes of the tree read the documents when they open.
    /// </summary>
    private void FreeDocuments()
    {
        foreach (var doc in _documents) doc.Dispose();
        _documents.Clear();
    }

    // ───────────────────────────── rows ─────────────────────────────

    private void PrevRow_Click(object sender, RoutedEventArgs e) => MoveRow(-1);
    private void NextRow_Click(object sender, RoutedEventArgs e) => MoveRow(+1);

    private void MoveRow(int by)
    {
        if (_grid == null) return;
        _row = Math.Clamp(_row + by, 0, _grid.Result.Rows.Count - 1);
        Load();
    }

    private void Grid_CurrentCellChanged(object? sender, EventArgs e)
    {
        if (FollowBox.IsChecked != true || _grid?.CurrentCell.Item is not { } item) return;
        var row = -1;
        for (var i = 0; i < _grid.Result.Rows.Count && row < 0; i++)
            if (ReferenceEquals(_grid.Result.Rows[i], item)) row = i;
        if (row < 0 || row == _row) return;
        _row = row;
        Load();
    }

    // ───────────────────────────── views ─────────────────────────────

    private void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (Tree == null || TextView == null) return; // during InitializeComponent
        var text = TextMode.IsChecked == true;
        if (text) ShowTextIfVisible();
        Tree.Visibility = text ? Visibility.Collapsed : Visibility.Visible;
        TreeTools.Visibility = text ? Visibility.Collapsed : Visibility.Visible;
        TextView.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null) return;
        if (_root.ExpandAll(budget: 3000) <= 0)
            SetStatus("Lean.BusyBrush", "Opened the first 3,000 values; open the rest by hand or use Find");
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e) => _root?.CollapseAll();

    private void ParseInner_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is JsonNode node) node.ParseInner();
    }

    // ───────────────────────────── find ─────────────────────────────

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _matches = _root != null && FindBox.Text.Length > 0 ? _root.Find(FindBox.Text).Take(1000).ToList() : new List<JsonNode>();
        _match = -1;
        FindCount.Text = FindBox.Text.Length == 0 ? "" : _matches.Count == 0 ? "no match" : $"{_matches.Count:N0}{(_matches.Count == 1000 ? "+" : "")}";
        if (_matches.Count > 0) NextMatch();
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _matches.Count == 0) return;
        NextMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
        e.Handled = true;
    }

    private void NextMatch(int by = 1)
    {
        _match = (_match + by + _matches.Count) % _matches.Count;
        ShowNode(_matches[_match]);
        FindCount.Text = $"{_match + 1} of {_matches.Count:N0}";
    }

    /// <summary>Opens the tree to a value, scrolls there and selects it. The tree has no row for a value that is not on the screen.</summary>
    private void ShowNode(JsonNode node)
    {
        if (Selected is { } old) old.IsSelected = false;
        var path = new List<object>();
        for (var n = node; n != null; n = n.Parent) path.Insert(0, n);
        var wasExpanded = node.IsExpanded;
        var row = VisualTree.Realize(Tree, path);
        node.IsExpanded = wasExpanded; // Realize also opens the last item
        node.IsSelected = true;
        row?.BringIntoView();
    }

    private void ClearFind()
    {
        _matches = new List<JsonNode>();
        _match = -1;
        FindCount.Text = "";
    }

    // ───────────────────────────── the selected value ─────────────────────────────

    private JsonNode? Selected => Tree.SelectedItem as JsonNode;

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // The old value can be off the screen. Then it has no row that tells it. If not, it selects itself again when it comes back.
        if (e.OldValue is JsonNode old && !ReferenceEquals(old, e.NewValue)) old.IsSelected = false;
        if (Selected is not { } node)
        {
            DetailsPane.Visibility = Visibility.Collapsed;
            return;
        }
        DetailsPane.Visibility = Visibility.Visible;
        DetailsTitle.Text = node.Kind switch
        {
            JsonValueKind.Object => $"SELECTED · OBJECT, {node.Children.Count} KEYS",
            JsonValueKind.Array => $"SELECTED · ARRAY OF {node.Children.Count}",
            _ => $"SELECTED · {node.Kind.ToString().ToUpperInvariant()}"
        };
        PathBox.Text = node.InsideString ? $"{node.Path}   (inside a text value: open it with JSON_VALUE first)" : node.Path;
        CopyPathButton.IsEnabled = CopySqlButton.IsEnabled = !node.InsideString;
        CopySqlText.Text = $"Copy {SqlFor(node)}";
        ShowArray(node); // also shows the write button, because its text follows the selected keys
    }

    private void ShowWriteButton(JsonNode node)
    {
        var target = TargetOf(node);
        WriteQueryButton.Visibility = target != null || node.InsideString ? Visibility.Visible : Visibility.Collapsed;
        WriteQueryButton.IsEnabled = target != null;
        WriteQueryButton.Content = node.Kind switch
        {
            JsonValueKind.Array when _pickedKeys.Items.Count > 0 => "Write OPENJSON query ▾",
            JsonValueKind.Array => "Write OPENJSON query",
            JsonValueKind.Object => "Extract fields",
            _ => "Extract field"
        };
        WriteQueryButton.ToolTip = (target, node.Kind) switch
        {
            (null, _) => "This is inside a text value. One query can't reach it in one step.",
            (_, JsonValueKind.Array) => "Write a query that reads this list as rows, for every row of the result",
            (ListTarget, _) => "This is inside a list, so the query reads it from every item",
            (_, JsonValueKind.Object) => "Write a query that returns these fields as columns, for every row of the result",
            _ => "Write a query that returns this field as a column, for every row of the result"
        };
    }

    /// <summary>What a query for this value must read. Null if one query cannot read it.</summary>
    private static JsonTarget? TargetOf(JsonNode node) => node.InsideString ? null : JsonTarget.For(node.Segments, node.Kind);

    /// <summary>JSON_VALUE for a scalar, JSON_QUERY for an object or array (JSON_VALUE returns NULL for those).</summary>
    private string SqlFor(JsonNode node)
    {
        var column = _grid != null && _column >= 0 ? SqlGenerator.Name(_grid.Result.Columns[_column]) : "column";
        var function = node.IsContainer ? "JSON_QUERY" : "JSON_VALUE";
        return $"{function}({column}, '{node.Path.Replace("'", "''")}')";
    }

    /// <summary>An array whose items are objects, as a table (<see cref="JsonTable"/>).</summary>
    private void ShowArray(JsonNode node)
    {
        _pickedKeys.Clear();
        _keyPaths.Clear();
        var table = JsonTable.From(node.Element);
        ArrayGrid.ItemsSource = null;
        ArrayGrid.Columns.Clear();
        ArrayGrid.Visibility = KeysText.Visibility = table == null ? Visibility.Collapsed : Visibility.Visible;
        _tableNote = table?.Note ?? "";
        ShowPickedKeys();
        if (table == null) return;

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = new DataGridTextColumn
            {
                Header = new Border { Padding = new Thickness(4, 1, 4, 1), CornerRadius = new CornerRadius(3), Child = new TextBlock { Text = table.Columns[i] } },
                Binding = new Binding($"[{i}]") { Mode = BindingMode.OneTime, TargetNullValue = "" }
            };
            _keyPaths[column] = table.Paths[i];
            ArrayGrid.Columns.Add(column);
        }
        ArrayGrid.ItemsSource = table.Rows;
    }

    // ───────────────────────────── a query for the value ─────────────────────────────

    private readonly PickSet<DataGridColumn> _pickedKeys;
    private readonly Dictionary<DataGridColumn, string> _keyPaths = new(); // the SQL JSON path of each column of the array table
    private string _tableNote = ""; // which part of a large array the table shows

    /// <summary>Ctrl+click on a header of the array table selects that key, or removes it from the selection.</summary>
    private void ArrayGrid_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 ||
            VisualTree.FindParent<DataGridColumnHeader>(e.OriginalSource as DependencyObject)?.Column is not { } column) return;
        _pickedKeys.Toggle(column);
        ShowPickedKeys();
        e.Handled = true; // do not start to move the column
    }

    private static void MarkKey(DataGridColumn column, bool picked)
    {
        if (column.Header is not Border header) return;
        if (picked) header.SetResourceReference(Border.BackgroundProperty, "Lean.SelectionBrush");
        else header.ClearValue(Border.BackgroundProperty);
    }

    private void ShowPickedKeys()
    {
        var count = _pickedKeys.Items.Count;
        KeysText.Text = (count == 0 ? "Ctrl+click a column header to select keys" : count == 1 ? "1 key selected" : $"{count} keys selected") + _tableNote;
        if (Selected is { } node) ShowWriteButton(node);
    }

    private void WriteQuery_Click(object sender, RoutedEventArgs e)
    {
        if (_pickedKeys.Items.Count == 0)
        {
            RequestQuery(pick: null);
            return;
        }
        var paths = _pickedKeys.Items.Select(c => _keyPaths[c]).ToList();
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        void Add(string header, KeyPick? pick)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => RequestQuery(pick);
            menu.Items.Add(item);
        }
        Add("Entire array", null);
        Add("Selected keys only", new KeyPick(paths));
        menu.IsOpen = true;
    }

    /// <param name="pick">The selected keys of the array table. Null: the keys that the selected value gives.</param>
    private void RequestQuery(KeyPick? pick)
    {
        if (_grid is not { Result: var result } || Selected is not { } node || TargetOf(node) is not { } target) return;
        if (pick != null) target = target with { Pick = pick };
        JsonQueryRequested?.Invoke(this, new JsonWriteRequest(result.Source, result.Columns, _column, JsonSample.Take(result, _column, _row), target));
    }

    // ───────────────────────────── copying ─────────────────────────────

    private void CopyMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        void Add(string header, Func<string?> text)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => ClipboardText.Copy(text());
            menu.Items.Add(item);
        }
        Add("Copy JSON, indented", () => _root?.ToJson(indented: true) ?? TextView.Text);
        Add("Copy JSON on one line", () => _root?.ToJson(indented: false) ?? TextView.Text);
        if (Selected != null) Add("Copy the selected value", () => Selected?.ToJson(indented: true));
        menu.IsOpen = true;
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e) => ClipboardText.Copy(Selected?.Path);
    private void CopySql_Click(object sender, RoutedEventArgs e) => ClipboardText.Copy(Selected is { } node ? SqlFor(node) : null);
    private void CopyNode_Click(object sender, RoutedEventArgs e) =>
        ClipboardText.Copy(Selected is { Kind: JsonValueKind.String } s ? s.Element.GetString() : Selected?.ToJson(indented: true));
}
