using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Views;

/// <summary>"Analyze table": catalog facts, columns, indexes and foreign keys, and also profiling on request.</summary>
public partial class AnalyzerTab : UserControl, IDocumentTab
{
    private readonly string _database;
    private readonly string _schema;
    private readonly string _table;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _dataRead; // Profile columns, or the top values
    private IReadOnlyList<ColumnDetail> _columns = Array.Empty<ColumnDetail>();
    private long _rows, _dataKb;
    private bool _loadedOnce;

    public ServerSession Session { get; }
    public string Header => $"Analyze: {_schema}.{_table}";
    public string HeaderToolTip => $"{Session.Server} · {_database}";

    /// <summary>The header never changes. There is nothing to raise.</summary>
    public event EventHandler? StateChanged { add { } remove { } }

    /// <summary>The user asked for a query (for example "Select top 1000 rows"). The main window opens it.</summary>
    public event EventHandler<string>? QueryRequested;

    public AnalyzerTab(ServerSession session, string database, string schema, string table)
    {
        InitializeComponent();
        Session = session;
        _database = database;
        _schema = schema;
        _table = table;
        TitleText.Text = $"{schema}.{table}";
        SubtitleText.Text = $"{database} · {session.Server}";
        foreach (ComboBoxItem scope in ScopeBox.Items) scope.Content ??= $"First {int.Parse((string)scope.Tag):N0} rows";
        Loaded += async (_, _) =>
        {
            if (_loadedOnce) return; // Loaded occurs again each time that the user selects the tab again
            _loadedOnce = true;
            await LoadAsync();
        };
    }

    /// <summary>The number of rows to read for profiling and top values. Null = the full table.</summary>
    private int? SampleRows =>
        ScopeBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var n) && n > 0 ? n : null;

    private string ScopeText => SampleRows is { } n ? $"first {n:N0} rows" : "whole table";

    /// <summary>Cancels the work of <paramref name="source"/> and returns a token for the next work.</summary>
    private static CancellationToken Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source = new CancellationTokenSource();
        return source.Token;
    }

    // ───────────────────────────── catalog facts ─────────────────────────────

    private async Task LoadAsync()
    {
        _dataRead?.Cancel();
        var ct = Restart(ref _load);
        StatusLine.Text = "Loading table information…";
        try
        {
            Show(await TableAnalysis.LoadAsync(Session, _database, _schema, _table, ct));
            StatusLine.Text = "Row count and sizes come from catalog statistics (instant, no table scan).";
        }
        catch (Exception) when (ct.IsCancellationRequested) { /* replaced by a newer request */ }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            StatusLine.Text = "Couldn't analyze this table: " + ex.Message;
        }
    }

    private void Show(TableAnalysisResult a)
    {
        var o = a.Overview;
        (_rows, _dataKb) = (o.Rows, o.DataKb);
        Cards.Children.Clear();
        AddCard("Rows", o.Rows.ToString("N0"));
        AddCard("Columns", a.Columns.Count.ToString("N0"));
        AddCard("Space reserved", Size(o.ReservedKb));
        AddCard("Data", Size(o.DataKb));
        AddCard("Indexes", Size(o.IndexKb));
        AddCard("Created", o.Created.ToString("yyyy-MM-dd HH:mm"));
        AddCard("Schema last changed", o.SchemaChanged.ToString("yyyy-MM-dd HH:mm"));
        if (o.Partitions > 1) AddCard("Partitions", o.Partitions.ToString("N0"));
        if (o.Temporal != null) AddCard("Temporal", o.Temporal);

        ShowColumns(a.Columns);
        ColumnsTitle.Text = $"Columns ({a.Columns.Count})";

        IndexesGrid.ItemsSource = a.Indexes;
        IndexesTitle.Text = $"Indexes ({a.Indexes.Count})";
        IndexesGrid.Visibility = a.Indexes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoIndexes.Visibility = a.Indexes.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

        ForeignKeysGrid.ItemsSource = a.ForeignKeys;
        ForeignKeysTitle.Text = $"Foreign keys ({a.ForeignKeys.Count})";
        ForeignKeysGrid.Visibility = a.ForeignKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoForeignKeys.Visibility = a.ForeignKeys.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowColumns(IReadOnlyList<ColumnDetail> columns)
    {
        _columns = columns;
        ColumnsGrid.ItemsSource = columns;
        ProfileButton.IsEnabled = columns.Count > 0;
        TopValuesPanel.Visibility = Visibility.Collapsed;
    }

    private void AddCard(string label, string value)
    {
        var card = new Border
        {
            Padding = new Thickness(16, 10, 16, 12),
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinWidth = 130,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = label, FontSize = 12 },
                    new TextBlock { Text = value, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        card.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        ((TextBlock)((StackPanel)card.Child).Children[0]).SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
        Cards.Children.Add(card);
    }

    private static string Size(long kb) => kb switch
    {
        >= 1024L * 1024 => $"{kb / 1024.0 / 1024:0.0} GB",
        >= 1024 => $"{kb / 1024.0:0.0} MB",
        _ => $"{kb:N0} KB"
    };

    // ───────────────────────────── profiling ─────────────────────────────

    private async void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileButton.Content as string == "Cancel")
        {
            _dataRead?.Cancel();
            return;
        }
        if (TableAnalysis.MustAsk(_rows, SampleRows) && !ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Question,
                "Profile the whole table?",
                $"{_schema}.{_table} has {_rows:N0} rows ({Size(_dataKb)}). Counting the distinct values of every column can take long, " +
                "and can use a lot of tempdb on the server.", "Profile"))
            return;

        var ct = Restart(ref _dataRead);
        var scope = ScopeText;
        ProfileButton.Content = "Cancel";
        ProfileNote.Text = $"Profiling all columns over the {scope}…";
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await TableAnalysis.ProfileAsync(Session, _database, _schema, _table, _columns, SampleRows, ct);
            ShowColumns(result.Columns);
            ProfileNote.Text = $"Profiled {result.RowsScanned:N0} rows ({scope}) in {clock.Elapsed.TotalSeconds:0.0} s. " +
                               "Min, max and distinct aren't available for (max), text, ntext, image, xml, json, vector and spatial types.";
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            ProfileNote.Text = "Profiling cancelled.";
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            ProfileNote.Text = "Profiling failed: " + ex.Message;
        }
        finally
        {
            ProfileButton.Content = "Profile columns";
        }
    }

    private void ColumnsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ColumnsGrid.SelectedItem is not ColumnDetail column)
        {
            TopValuesPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TopValuesPanel.Visibility = Visibility.Visible;
        TopValuesTitle.Text = $"Most common values · {column.Name}";
        TopValuesList.ItemsSource = null;
        TopValuesButton.IsEnabled = column.Comparable;
        TopValuesNote.Text = column.Comparable
            ? $"Counts over the {ScopeText}."
            : $"Not available for {column.Type} columns.";
    }

    private async void TopValues_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnsGrid.SelectedItem is not ColumnDetail column) return;

        var ct = Restart(ref _dataRead);
        TopValuesButton.IsEnabled = false;
        TopValuesNote.Text = $"Counting values over the {ScopeText}…";
        try
        {
            TopValuesList.ItemsSource = await TableAnalysis.TopValuesAsync(Session, _database, _schema, _table, column, SampleRows, 10, ct);
            TopValuesNote.Text = $"Counts over the {ScopeText}.";
        }
        catch (Exception) when (ct.IsCancellationRequested) { /* replaced by a newer request */ }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            TopValuesNote.Text = "Couldn't count values: " + ex.Message;
        }
        finally
        {
            TopValuesButton.IsEnabled = column.Comparable;
        }
    }

    // ───────────────────────────── actions ─────────────────────────────

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void SelectTop_Click(object sender, RoutedEventArgs e) =>
        QueryRequested?.Invoke(this, Metadata.SelectTop(_schema, _table));

    public bool HasUnsavedWork => false;

    public bool ConfirmClose() => true;

    public void Dispose()
    {
        _load?.Cancel();
        _dataRead?.Cancel();
    }
}
