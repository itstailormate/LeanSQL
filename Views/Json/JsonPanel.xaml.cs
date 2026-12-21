using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;
using LeanSQL.Builder;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>
/// The JSON viewer beside the results: one cell's full value as a tree (or indented text), stepping
/// through the column's rows or following the grid. Selecting a value shows its SQL JSON path, ready-made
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
    private bool _textForced; // switched to Text because the value isn't JSON, not by the user

    public JsonPanel()
    {
        InitializeComponent();
        Unloaded += (_, _) => FreeDocuments();
    }

    /// <summary>✕: the host hides the panel.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Shows a cell of <paramref name="grid"/>: row index into its rows, column index into the result's columns.</summary>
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

    /// <summary>The results it showed are gone (a new run): forget them.</summary>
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
            var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            _documents.Add(doc);
            _root = JsonNode.Root(doc.RootElement, _documents.Add);
            Tree.ItemsSource = new[] { _root };
            ShowTextIfVisible();
            var (values, depth) = Measure(doc.RootElement);
            SetStatus("Lean.GoodBrush", $"Valid JSON · {values:N0} values · depth {depth}");
            TreeMode.IsEnabled = true;
            if (_textForced) TreeMode.IsChecked = true; // back to the tree after a row that wasn't JSON
            _textForced = false;
        }
        catch (JsonException ex)
        {
            // Not JSON (or cut short): show the text as it is, with the caret where parsing stopped.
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
    /// The indented text is written only when Text view is showing (or gets shown): stepping through rows
    /// in Tree view then doesn't format and lay out every value twice.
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

    private JsonNode? _textOf; // the root TextView currently shows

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

    private void TreeItem_Selected(object sender, RoutedEventArgs e) => (e.OriginalSource as TreeViewItem)?.BringIntoView();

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
        var node = _matches[_match];
        for (var p = node.Parent; p != null; p = p.Parent) p.IsExpanded = true;
        node.IsSelected = true;
        FindCount.Text = $"{_match + 1} of {_matches.Count:N0}";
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
        CopySqlButton.Content = $"Copy {SqlFor(node)}";
        ShowArray(node);
    }

    /// <summary>JSON_VALUE for a scalar, JSON_QUERY for an object or array (JSON_VALUE returns NULL for those).</summary>
    private string SqlFor(JsonNode node)
    {
        var column = _grid != null && _column >= 0 ? SqlGenerator.Name(_grid.Result.Columns[_column]) : "column";
        var function = node.IsContainer ? "JSON_QUERY" : "JSON_VALUE";
        return $"{function}({column}, '{node.Path.Replace("'", "''")}')";
    }

    /// <summary>An array whose items are objects, as a table: one column per key (from the first 200 items).</summary>
    private void ShowArray(JsonNode node)
    {
        var items = node.Kind == JsonValueKind.Array ? node.Element.EnumerateArray().ToList() : new List<JsonElement>();
        if (items.Count == 0 || items.Any(i => i.ValueKind != JsonValueKind.Object))
        {
            ArrayGrid.Visibility = Visibility.Collapsed;
            ArrayGrid.ItemsSource = null;
            return;
        }

        var keys = new List<string>();
        foreach (var item in items.Take(200))
            foreach (var property in item.EnumerateObject())
                if (!keys.Contains(property.Name)) keys.Add(property.Name);

        ArrayGrid.Columns.Clear();
        for (var i = 0; i < keys.Count; i++)
            ArrayGrid.Columns.Add(new DataGridTextColumn
            {
                Header = new TextBlock { Text = keys[i] },
                Binding = new Binding($"[{i}]") { Mode = BindingMode.OneTime, TargetNullValue = "" }
            });
        ArrayGrid.ItemsSource = items.Select(item => keys.Select(k => item.TryGetProperty(k, out var v) ? Cell(v) : null).ToArray()).ToList();
        ArrayGrid.Visibility = Visibility.Visible;
    }

    private static string? Cell(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null => null,
        _ => value.GetRawText()
    };

    // ───────────────────────────── copying ─────────────────────────────

    private void CopyMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, Func<string?> text)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => SetClipboard(text());
            menu.Items.Add(item);
        }
        Add("Copy JSON, indented", () => _root?.ToJson(indented: true) ?? TextView.Text);
        Add("Copy JSON on one line", () => _root?.ToJson(indented: false) ?? TextView.Text);
        if (Selected != null) Add("Copy the selected value", () => Selected?.ToJson(indented: true));
        menu.IsOpen = true;
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e) => SetClipboard(Selected?.Path);
    private void CopySql_Click(object sender, RoutedEventArgs e) => SetClipboard(Selected is { } node ? SqlFor(node) : null);
    private void CopyNode_Click(object sender, RoutedEventArgs e) =>
        SetClipboard(Selected is { Kind: JsonValueKind.String } s ? s.Element.GetString() : Selected?.ToJson(indented: true));

    private static void SetClipboard(string? text)
    {
        if (text == null) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { /* clipboard busy */ }
    }
}
