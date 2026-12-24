using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LeanSQL.Services;
using LeanSQL.Services.History;

namespace LeanSQL.Views.History;

/// <summary>
/// The history: the last runs of all tabs, and the SQL of the selected run. It only shows them. The main window opens the SQL, because it
/// has the servers and the tabs. While the window is open, new runs show in it.
/// </summary>
public partial class HistoryWindow : Window
{
    private readonly Subscriptions _events = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(500) }; // on while a run is in progress
    private IReadOnlyList<RunRecord> _runs = Array.Empty<RunRecord>();
    private string? _problem;
    private bool _filling; // the table gets its rows: its selection is not from the user

    public HistoryWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        SqlEditor.Configure(SqlView);
        _events.OnThemeChanged((_, _) => SqlEditor.ApplyTheme(SqlView)).OnHistoryChanged((_, _) => ReadRuns());
        _clock.Tick += (_, _) =>
        {
            foreach (var row in RunGrid.Items.OfType<HistoryRow>()) row.Tick(DateTime.Now);
        };
        Closed += (_, _) =>
        {
            _events.Dispose();
            _clock.Stop();
        };
        ReadRuns();
    }

    /// <summary>The user double-clicked a run: show its tab, or its SQL.</summary>
    public event EventHandler<RunRecord>? GoToRequested;

    /// <summary>The user wants the SQL of a run in a new query tab. The run always has its SQL.</summary>
    public event EventHandler<RunRecord>? OpenRequested;

    /// <summary>The user wants to know why the history did not keep the SQL of a run.</summary>
    public event EventHandler? DocumentationRequested;

    private RunRecord? Selected => (RunGrid.SelectedItem as HistoryRow)?.Run;

    private void ReadRuns()
    {
        (_runs, _problem) = RunHistory.Current.Read();
        ShowRuns();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ShowRuns();

    /// <summary>Shows the runs that agree with the filter. The selected run stays selected. Only the user selects a run.</summary>
    private void ShowRuns()
    {
        var before = Selected;
        var rows = _runs.Where(r => r.Matches(FilterBox.Text)).Select(r => new HistoryRow(r, DateTime.Now)).ToList();

        _filling = true;
        RunGrid.ItemsSource = rows;
        RunGrid.SelectedItem = rows.FirstOrDefault(r => before?.IsSameRun(r.Run) == true);
        _filling = false;

        _clock.IsEnabled = rows.Any(r => r.IsRunning);
        var isOn = RunHistory.Current.IsOn;
        CountText.Text = _problem ?? (rows.Count < _runs.Count ? $"{rows.Count} of {_runs.Count} runs"
            : !isOn && rows.Count > 0 ? "The history is off: new runs aren't saved" : "");
        CountText.SetResourceReference(TextBlock.ForegroundProperty, _problem == null ? "Lean.SubtleTextBrush" : "Lean.WarningBrush");
        EmptyText.Text = rows.Count > 0 ? ""
            : _runs.Count > 0 ? "No run matches the filter."
            : isOn ? "Nothing here yet. The next query that you run shows here."
            : "The history is off. You can turn it on in ☰ › Settings › General.";
        if (Selected == null || Selected != before) ShowSelected();
    }

    private void RunGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling) ShowSelected();
    }

    private GridLength _sqlHeight;

    /// <summary>Without a selected run, the table gets the space of the SQL. The height that the user set comes back.</summary>
    private void ShowDetails(bool show)
    {
        if (show == (Details.Visibility == Visibility.Visible)) return;
        if (!show) _sqlHeight = SqlRow.Height;
        Details.Visibility = SqlSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SqlRow.MinHeight = show ? 160 : 0;
        SqlRow.Height = show ? _sqlHeight : new GridLength(0);
        // The table is now less high. After the layout, the selected run must still be in view.
        if (show) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (RunGrid.SelectedItem is { } run) RunGrid.ScrollIntoView(run); });
    }

    private void ShowSelected()
    {
        ShowDetails(Selected != null);
        if (RunGrid.SelectedItem is not HistoryRow { Run: var run } row) return;

        AboutText.Text = $"{row.Tab} · {row.Started} · {row.Place}";
        SqlActions.Visibility = SqlView.Visibility = run.Sql != null ? Visibility.Visible : Visibility.Collapsed;
        if (SqlView.Text != (run.Sql ?? "")) // the same SQL keeps its scroll position, for example when its run ends
        {
            SqlView.Text = run.Sql ?? "";
            SqlView.ScrollToHome();
        }
        ErrorText.Text = run.Error;
        ErrorText.ToolTip = run.Error;
        ErrorText.Visibility = run.Error != null ? Visibility.Visible : Visibility.Collapsed;

        NotKeptCard.Visibility = run.Sql == null ? Visibility.Visible : Visibility.Collapsed;
        (NotKeptTitle.Text, NotKeptReason.Text) = run.Secret != null
            ? ("LeanSQL didn't keep this SQL, because it contains a password",
               $"Found: {run.Secret}. The history is saved on your PC, and LeanSQL doesn't write the passwords that it recognizes into it. " +
               "That's why you can't open or copy this query again.")
            : ("LeanSQL didn't keep this SQL, because it's too long",
               $"The history keeps SQL up to {RunRecord.MaxSqlLength:N0} characters. Save a longer script as a file.");
    }

    // ───────────────────────────── actions ─────────────────────────────

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { Sql: not null } run) OpenRequested?.Invoke(this, run);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => ClipboardText.Copy(Selected?.Sql);
    private void Documentation_Click(object sender, RoutedEventArgs e) => DocumentationRequested?.Invoke(this, EventArgs.Empty);

    private HistoryRow? _clicked; // the run of the last single click

    /// <summary>
    /// A double-click on a run. The first click opens or closes the SQL below the table. Thus, a different row, or the SQL, can be below the
    /// mouse at the second click. The run of the first click is always the correct one.
    /// </summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) _clicked = RowAt(e)?.Item as HistoryRow;
        if (e.ClickCount != 2 || _clicked is not { } row) return;
        e.Handled = true;
        GoToRequested?.Invoke(this, row.Run);
    }

    /// <summary>A click on the selected run, or on the empty area below the runs, clears the selection.</summary>
    private void RunGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e) is { } row)
        {
            if (!row.IsSelected || e.ClickCount > 1) return;
            e.Handled = true; // if not, the table selects the row again
        }
        else if (VisualTree.FindParent<DataGridColumnHeader>(e.OriginalSource as DependencyObject) != null ||
                 VisualTree.FindParent<ScrollBar>(e.OriginalSource as DependencyObject) != null)
        {
            return;
        }
        RunGrid.SelectedItem = null;
    }

    private static DataGridRow? RowAt(MouseButtonEventArgs e) => VisualTree.FindParent<DataGridRow>(e.OriginalSource as DependencyObject);

    private void RunGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || Selected is not { } run) return;
        e.Handled = true; // if not, Enter selects the next row
        if (e.Key == Key.Enter) GoToRequested?.Invoke(this, run);
        else RunGrid.SelectedItem = null;
    }
}
