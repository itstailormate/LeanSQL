using System.Data;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Json;
using LeanSQL.Views.Performance;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Views;

/// <summary>
/// Runs SQL and shows the results: one tab for each result set (rows come in while the query runs),
/// and Messages, with Copy with headers and Export CSV. It owns its connection and keeps it open between
/// runs, the same as SSMS. Thus, temp tables and SET options stay. Query tabs and the query builder use it.
/// </summary>
public partial class ResultsPanel : UserControl, IDisposable
{
    private static readonly Regex ErrorLine = new(@"Line (\d+)", RegexOptions.Compiled);

    /// <summary>
    /// The UI time for each tick to move received rows into grids. Thus, the window stays responsive at all download
    /// speeds.
    /// </summary>
    private static readonly TimeSpan PumpBudget = TimeSpan.FromMilliseconds(40);

    private readonly DispatcherTimer _runTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly List<(ResultSet Rs, TabItem Tab, ResultGrid Grid)> _live = new();
    private ServerSession? _session;
    private SqlConnection? _conn;
    private readonly RunLifetime _run = new();
    private DateTime _runStarted;
    private bool _disposed;
    private readonly Subscriptions _events = new();

    public ResultsPanel()
    {
        InitializeComponent();
        _runTimer.Tick += (_, _) => OnRunTick();
        JsonViewer.CloseRequested += (_, _) => ShowJsonViewer(false);
        JsonViewer.OpenJsonRequested += (_, request) => OpenJsonRequested?.Invoke(this, request);
        _statsView = new ClientStatsView(_queryId);
        SetUpPerformance();
        ShowShortcuts();
        _events.OnShortcutsChanged(OnShortcutsChanged);
        _settleTimer.Tick += (_, _) =>
        {
            _settleTimer.Stop();
            RunState = RunState.Idle;
            Raise();
        };
    }

    /// <summary>The server for the run, and the start database. Call this one time, before the first run.</summary>
    public void Attach(ServerSession session, string database)
    {
        _session = session;
        Database = database;
    }

    private ServerSession Session => _session ?? throw new InvalidOperationException("ResultsPanel.Attach wasn't called.");

    public string Database { get; private set; } = "";
    public bool IsRunning => RunState == RunState.Running;
    public bool LastRunFailed { get; private set; }
    public string StatusText { get; private set; } = "Ready";
    public long? LastRowCount { get; private set; }
    public TimeSpan? LastElapsed { get; private set; }

    /// <summary>Running, then Succeeded / Failed for <see cref="SettleTime"/>, then Idle again.</summary>
    public RunState RunState { get; private set; }

    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(5);
    private readonly DispatcherTimer _settleTimer = new() { Interval = SettleTime };

    /// <summary>The run state, counters, status or database changed.</summary>
    public event EventHandler? StateChanged;

    /// <summary>A run ended with results or errors (not if the user cancelled it).</summary>
    public event EventHandler? RunFinished;

    /// <summary>
    /// There is new data to see (a result set, or the messages of a completed run). If the host hid the panel, it shows
    /// it.
    /// </summary>
    public event EventHandler? ContentArrived;

    /// <summary>
    /// The user double-clicked an error message. The value is the line (1-based, in the script given to
    /// <see cref="RunAsync"/>, plus its line offset).
    /// </summary>
    public event EventHandler<int>? ErrorLineActivated;

    /// <summary>The user wants a query that reads an array of the JSON viewer as rows.</summary>
    public event EventHandler<OpenJsonRequest>? OpenJsonRequested;

    private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);

    // ───────────────────────────── running ─────────────────────────────

    /// <summary>
    /// Runs a script (split on GO), in <paramref name="database"/> if given. It never throws an exception: all failures
    /// go to Messages. The method adds <paramref name="lineOffset"/> to error line numbers.
    /// </summary>
    public async Task RunAsync(string script, int lineOffset = 0, string? database = null, RunMode mode = RunMode.Normal)
    {
        if (IsRunning || string.IsNullOrWhiteSpace(script)) return;
        var ct = _run.Begin();
        QueryRunResult result;
        try
        {
            BeginRun();
            result = await RunCoreAsync(script, lineOffset, database, mode, ct);
        }
        catch (Exception ex)
        {
            // The connection failed, or an unexpected error occurred (SQL errors in the script are already in the result).
            // The run must still end. If not, the tab stays in the "running" state permanently, and you cannot cancel or close it.
            result = ct.IsCancellationRequested ? QueryRunResult.CancelledBeforeStart() : QueryRunResult.Failed(Describe(ex));
            DropConnection(); // its state is unknown: the next run opens a new connection
        }
        finally
        {
            _run.End();
        }

        try
        {
            EndRun(result, mode, script);
        }
        catch (Exception ex) when (!_disposed)
        {
            // The display of the results failed. The tab still goes back to idle, and it tells the reason.
            GoIdle($"Couldn't show the results ({ex.GetType().Name}): {ex.Message}", RunState.Failed, failed: true);
        }
    }

    /// <summary>A failure for Messages: the text of SQL Server, or for all other failures, the message with its type.</summary>
    private static string Describe(Exception ex) => ex is SqlException ? ex.Message : $"{ex.Message} ({ex.GetType().Name})";

    /// <summary>
    /// Cancels the query that runs, if there is one. It never throws an exception. Thus, Cancel and the close of a tab
    /// always operate.
    /// </summary>
    public void Cancel() => _run.Cancel();

    /// <summary>The end of each run: the run stops, with this status (and the green / red frame, but not for Idle).</summary>
    private void GoIdle(string status, RunState state, bool failed)
    {
        _runTimer.Stop();
        ShowWaiting(false);
        LastRunFailed = failed;
        StatusText = status;
        RunState = state;
        if (state != RunState.Idle) _settleTimer.Start();
        Raise();
    }

    private async Task<QueryRunResult> RunCoreAsync(string script, int lineOffset, string? database, RunMode mode, CancellationToken ct)
    {
        if (database != null) await UseDatabaseAsync(database, ct);
        var conn = await EnsureOpenAsync(ct);

        var maxRows = App.Settings.MaxRowsPerResult;
        var onResultSet = new Progress<ResultSet>(AddResultTab); // created here, so that it reports on the UI thread
        var result = await Task.Run(() => QueryRunner.Run(conn, script, lineOffset, maxRows, onResultSet, ct, mode));

        if (conn.State == ConnectionState.Open) Database = conn.Database; // gets the changes of USE statements
        else DropConnection();                                              // connect again cleanly on the next run
        SqlCatalog.ForgetIfChanged(Session, script);              // new or dropped tables show in autocomplete
        return result;
    }

    private void BeginRun()
    {
        RunState = RunState.Running;
        _settleTimer.Stop();
        LastRunFailed = false;
        LastRowCount = null;
        StatusText = "Executing query…";
        _runStarted = DateTime.Now;
        _runTimer.Start();
        ClearResults();
        ShowWaiting(true);
        Raise();
    }

    /// <summary>Between the start of a run and its first result set (or its end), the tabs give their space to a note.</summary>
    private void ShowWaiting(bool waiting)
    {
        WaitingNote.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        ResultTabs.Visibility = waiting ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>While a run occurs: moves received rows into the grids and updates the live counters.</summary>
    private void OnRunTick()
    {
        PumpRows(PumpBudget);
        LastElapsed = DateTime.Now - _runStarted;
        var rows = LastRowCount ?? 0;
        StatusText = rows == 0
            ? "Executing query…"
            : $"Receiving rows · {rows / Math.Max(LastElapsed.Value.TotalSeconds, 0.001):N0} rows/s";
        Raise();
    }

    private void EndRun(QueryRunResult result, RunMode mode, string script)
    {
        _runTimer.Stop();
        if (_disposed)
        {
            // The user closed the tab during the run. Nothing will show these results, so release them now.
            foreach (var rs in result.ResultSets) rs.Dispose();
            return;
        }

        ShowWaiting(false);
        PumpRows(TimeSpan.MaxValue); // the rows that still wait
        foreach (var (_, _, grid) in _live) grid.DetectJsonColumns(); // results that are shorter than the sample
        MessagesList.ItemsSource = result.Messages;
        if (result.HadErrors || _live.Count == 0) ResultTabs.SelectedItem = MessagesTab;
        ShowPerformance(result, mode, script);
        ContentArrived?.Invoke(this, EventArgs.Empty);

        LastRowCount = result.ResultSets.Sum(r => r.TotalRows);
        LastElapsed = DateTime.Now - _runStarted;
        GoIdle(
            result.Cancelled ? "Query cancelled"
                : result.HadErrors ? "Query completed with errors"
                : mode == RunMode.EstimatedPlan ? "Estimated plan ready (not run)"
                : "Query completed",
            result.Cancelled ? RunState.Idle : result.HadErrors ? RunState.Failed : RunState.Succeeded,
            failed: result.HadErrors);
        if (!result.Cancelled) RunFinished?.Invoke(this, EventArgs.Empty);
    }

    private async Task<SqlConnection> EnsureOpenAsync(CancellationToken ct)
    {
        if (_conn is { State: ConnectionState.Open }) return _conn;
        DropConnection();
        var conn = Session.CreateConnection(Database);
        try
        {
            await conn.OpenAsync(ct);
        }
        catch
        {
            conn.Dispose();
            throw;
        }
        _conn = conn;
        return conn;
    }

    /// <summary>
    /// The only location that sets the database of the panel. If there is no open connection, the panel only keeps the name. The next
    /// connection opens in that database. An open connection changes the database (and keeps its #temp tables). If the
    /// server does not permit
    /// that (Azure SQL Database), the panel closes the connection, and the next connection opens in the new database.
    /// </summary>
    private async Task UseDatabaseAsync(string database, CancellationToken ct)
    {
        if (_conn is { State: ConnectionState.Open } conn && !string.Equals(conn.Database, database, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Task.Run(() => conn.ChangeDatabase(database), ct);
            }
            catch (SqlException ex) when (ServerSession.CannotSwitchDatabase(ex))
            {
                DropConnection();
            }
        }
        Database = database;
    }

    private void DropConnection()
    {
        _conn?.Dispose();
        _conn = null;
    }

    /// <summary>Changes the database for the next run (and for the open connection, if there is one).</summary>
    public async Task ChangeDatabaseAsync(string database)
    {
        if (IsRunning || database == Database) return;
        try
        {
            await UseDatabaseAsync(database, CancellationToken.None);
        }
        catch (SqlException ex)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, $"Couldn't switch to {database}", ex.Message);
        }
        Raise();
    }

    // ───────────────────────────── results ─────────────────────────────

    /// <summary>Removes the result tabs and releases their data (also the temp files).</summary>
    private void ClearResults()
    {
        foreach (var (rs, tab, _) in _live)
        {
            rs.Dispose();
            ResultTabs.Items.Remove(tab);
        }
        _live.Clear();
        RemovePerformanceTabs();
        GridActions.Visibility = Visibility.Collapsed;
        MessagesList.ItemsSource = null;
        JsonViewer.Detach();
        ShowJsonViewer(false);
    }

    // ───────────────────────────── JSON viewer ─────────────────────────────

    private GridLength _jsonWidth = new(440);

    private void ShowJsonViewer(bool show)
    {
        var shown = JsonViewer.Visibility == Visibility.Visible;
        if (show == shown) return;
        if (!show) _jsonWidth = JsonColumn.Width;
        JsonColumn.Width = show ? _jsonWidth : new GridLength(0);
        JsonColumn.MinWidth = show ? 260 : 0;
        JsonSplitterColumn.Width = new GridLength(show ? 5 : 0);
        JsonViewer.Visibility = JsonSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A result set starts to come in. Give it a tab immediately. The rows come later through <see cref="PumpRows"/>.</summary>
    private void AddResultTab(ResultSet rs)
    {
        if (_disposed)
        {
            rs.Dispose();
            return;
        }

        ShowWaiting(false);
        var grid = new ResultGrid(rs);
        grid.JsonRequested += (_, cell) =>
        {
            ShowJsonViewer(true);
            JsonViewer.Show(grid, cell.Row, cell.Column);
        };
        var tab = new TabItem { Content = grid };
        ResultTabs.Items.Insert(_live.Count, tab); // result tabs come before Messages
        _live.Add((rs, tab, grid));
        GridActions.Visibility = Visibility.Visible;
        tab.Header = ResultHeader(rs, _live.Count);

        if (_live.Count == 1) ResultTabs.SelectedItem = tab;
        ContentArrived?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves received rows into the grids, in chunks, until the time budget is used.</summary>
    private void PumpRows(TimeSpan budget)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < _live.Count; i++)
        {
            var (rs, tab, grid) = _live[i];
            var moved = 0;
            int chunk;
            while (clock.Elapsed < budget && (chunk = rs.Publish(1_000)) > 0) moved += chunk;
            if (moved > 0) grid.RowsAdded();
            var header = ResultHeader(rs, i + 1);
            if (!Equals(tab.Header, header)) tab.Header = header; // only if the text changed, to prevent an unnecessary layout of the tab
        }
        LastRowCount = _live.Sum(l => l.Rs.TotalRows);
    }

    private static string ResultHeader(ResultSet rs, int number) =>
        !rs.IsComplete ? $"Results {number} ({rs.TotalRows:N0}…)"
        : rs.Truncated ? $"Results {number} ({rs.KeptRows:N0} of {rs.TotalRows:N0})"
        : $"Results {number} ({rs.TotalRows:N0})";

    /// <summary>The grid on the screen, or the first grid if Messages shows.</summary>
    private ResultGrid? CurrentGrid() =>
        (ResultTabs.SelectedItem as TabItem)?.Content as ResultGrid
        ?? ResultTabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<ResultGrid>().FirstOrDefault();

    private void CopyWithHeaders_Click(object sender, RoutedEventArgs e) => CurrentGrid()?.Copy(includeHeaders: true);

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentGrid() is not { Result: var rs }) return;
        if (!rs.IsComplete)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Still loading",
                "Export CSV becomes available once all rows have arrived, so the file is always complete.");
            return;
        }
        FileExport.SaveCsv(this, "results.csv", writer => ResultText.WriteCsv(writer, rs));
    }

    private void Messages_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MessagesList.SelectedItem is not MessageLine { IsError: true } msg) return;
        var m = ErrorLine.Match(msg.Text);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var line) && line >= 1) ErrorLineActivated?.Invoke(this, line);
    }

    private void OnShortcutsChanged(object? sender, EventArgs e) => ShowShortcuts();

    private void ShowShortcuts() => CopyWithHeadersButton.ToolTip =
        KeyBindings.Tip("Copies the selected cells (or the whole result) with column names; shortcut in the grid", AppCommand.CopyWithHeaders);

    public void Dispose()
    {
        _disposed = true;
        _events.Dispose();
        _runTimer.Stop();
        _settleTimer.Stop();
        _run.Cancel();
        DropConnection();
        ClearResults();
        RunBoard.QueryClosed(_queryId);
        _statsView.Dispose();
    }
}
