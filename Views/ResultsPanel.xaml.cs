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
/// and Messages, with Copy with headers and Export CSV. It owns the course and the state of a run. The connection is in
/// <see cref="RunConnection"/>, and the grids are in <see cref="ResultGridTabs"/>. Query tabs and the query builder use it.
/// </summary>
public partial class ResultsPanel : UserControl, IDisposable
{
    /// <summary>
    /// The UI time for each tick to move received rows into grids. Thus, the window stays responsive at all download
    /// speeds.
    /// </summary>
    private static readonly TimeSpan PumpBudget = TimeSpan.FromMilliseconds(40);

    private readonly DispatcherTimer _runTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly ResultGridTabs _grids;
    private RunConnection? _connection;
    private readonly RunLifetime _run = new();
    private DateTime _runStarted;
    private RunMode _runMode; // of the current run, or of the last run
    private RunAlone? _alone; // the block of that run, if it did not run the full query

    /// <summary>The messages of the last run of a script. An estimated plan puts its messages below them.</summary>
    private IReadOnlyList<MessageLine> _runMessages = Array.Empty<MessageLine>();

    private bool _disposed;
    private readonly Subscriptions _events = new();

    public ResultsPanel()
    {
        InitializeComponent();
        _grids = new ResultGridTabs(ResultTabs);
        _aloneGrids = new ResultGridTabs(ResultTabs, after: _grids);
        _runTimer.Tick += (_, _) => OnRunTick();
        JsonViewer.CloseRequested += (_, _) => ShowJsonViewer(false);
        JsonViewer.JsonQueryRequested += (_, request) => JsonQueryRequested?.Invoke(this, request);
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
    public void Attach(ServerSession session, string database) => _connection = new RunConnection(session, database);

    private RunConnection Connection => _connection ?? throw new InvalidOperationException("ResultsPanel.Attach wasn't called.");

    public string Database => _connection?.Database ?? "";

    /// <summary>The new database while the open connection changes to it. If not, null.</summary>
    public string? ChangingTo { get; private set; }

    public bool HasOpenTransaction => _connection?.HasOpenTransaction == true;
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

    /// <summary>The user wants a query for a value of the JSON viewer: the items of an array, or the fields of an object.</summary>
    public event EventHandler<JsonWriteRequest>? JsonQueryRequested;

    private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);

    // ───────────────────────────── running ─────────────────────────────

    /// <summary>
    /// Runs a script (split on GO), in <paramref name="database"/> if given. It never throws an exception: all failures
    /// go to Messages. The method adds <paramref name="lineOffset"/> to error line numbers.
    /// </summary>
    /// <param name="alone">Set if the script is only one block of the query. Then its rows go beside the last results.</param>
    public async Task RunAsync(string script, int lineOffset = 0, string? database = null, RunMode mode = RunMode.Normal, RunAlone? alone = null)
    {
        if (_change is { } change && !await change) return; // the user already saw the reason. The script must not run in the old database
        if (_disposed || IsRunning || string.IsNullOrWhiteSpace(script)) return;
        var ct = _run.Begin();
        QueryRunResult result;
        try
        {
            BeginRun(mode, alone);
            BeginRecord(script, database);
            var onResultSet = new Progress<ResultSet>(AddResultTab); // created here, so that it reports on the UI thread
            result = await Connection.RunAsync(script, lineOffset, database, mode, App.Settings.MaxRowsPerResult, onResultSet, ct);
        }
        catch (Exception ex)
        {
            // The connection failed, or an unexpected error occurred (SQL errors in the script are already in the result).
            // The run must still end. If not, the tab stays in the "running" state permanently, and you cannot cancel or close it.
            result = ct.IsCancellationRequested ? QueryRunResult.CancelledBeforeStart() : QueryRunResult.Failed(Describe(ex));
        }
        finally
        {
            _run.End();
        }

        try
        {
            EndRecord(result, lineOffset);
            EndRun(result, script);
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

    private void BeginRun(RunMode mode, RunAlone? alone)
    {
        _runMode = mode;
        _alone = alone;
        RunState = RunState.Running;
        _settleTimer.Stop();
        LastRunFailed = false;
        LastRowCount = null;
        StatusText = alone != null ? $"Executing {alone.Name} only…"
            : mode.ReplacesResults() ? "Executing query…" : "Getting the estimated plan…";
        _runStarted = DateTime.Now;
        _runTimer.Start();
        if (alone != null) BeginAlone(alone);
        else if (mode.ReplacesResults())
        {
            ClearResults();
            ShowWaiting(true);
        }
        Raise();
    }

    /// <summary>Between the start of a run and its first result set (or its end), the tabs give their space to a note.</summary>
    private void ShowWaiting(bool waiting)
    {
        WaitingNote.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        ResultTabs.Visibility = waiting ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>
    /// While a run occurs: moves received rows into the grids and updates the live counters. During an estimated plan, the
    /// grids show the last run, which is complete. Thus, only the time changes.
    /// </summary>
    private void OnRunTick()
    {
        var elapsed = DateTime.Now - _runStarted;
        LastElapsed = elapsed;
        if (_runMode.ReplacesResults())
        {
            RunningGrids.Pump(PumpBudget);
            LastRowCount = RunningGrids.RowCount;
            if (LastRowCount is > 0 and var rows)
                StatusText = $"Receiving rows · {rows / Math.Max(elapsed.TotalSeconds, 0.001):N0} rows/s";
        }
        Raise();
    }

    private void EndRun(QueryRunResult result, string script)
    {
        _runTimer.Stop();
        if (_disposed)
        {
            // The user closed the tab during the run. Nothing will show these results, so release them now.
            foreach (var rs in result.ResultSets) rs.Dispose();
            return;
        }

        ShowWaiting(false);
        if (_alone != null) ShowAlone(_alone, result);
        else if (_runMode.ReplacesResults()) ShowRun(result, script);
        else ShowEstimate(result);
        ContentArrived?.Invoke(this, EventArgs.Empty);

        LastElapsed = DateTime.Now - _runStarted;
        GoIdle((_alone == null ? "" : $"{_alone.Name} only · ") + (
            result.Cancelled ? "Query cancelled"
                : result.HadErrors ? "Query completed with errors"
                : _runMode == RunMode.EstimatedPlan ? "Estimated plan ready (not run)"
                : "Query completed"),
            result.Cancelled ? RunState.Idle : result.HadErrors ? RunState.Failed : RunState.Succeeded,
            failed: result.HadErrors);
        if (!result.Cancelled) RunFinished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Completes the results of a run of the script: the last rows, the messages and the analyzer tabs.</summary>
    private void ShowRun(QueryRunResult result, string script)
    {
        _grids.Complete();
        MessagesList.ItemsSource = _runMessages = result.Messages;
        if (result.HadErrors || _grids.IsEmpty) ResultTabs.SelectedItem = MessagesTab;
        ShowPerformance(result, script);
        LastRowCount = result.ResultSets.Sum(r => r.TotalRows);
    }

    /// <summary>The database change in progress. Its result is false if the change failed.</summary>
    private Task<bool>? _change;

    /// <summary>
    /// Changes the database for the next run (and for the open connection, if there is one). A run that starts during the change waits
    /// for it, because the connection cannot do two things at the same time.
    /// </summary>
    public async Task ChangeDatabaseAsync(string database)
    {
        if (IsRunning || _change != null || database == Database) return;
        ChangingTo = database;
        var change = SwitchAsync(database);
        if (!change.IsCompleted) // without an open connection, the change is immediate
        {
            _change = change;
            Raise();
        }
        await change;
        Raise();
    }

    private async Task<bool> SwitchAsync(string database)
    {
        try
        {
            await Connection.UseDatabaseAsync(database, CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            if (!_disposed) ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, $"Couldn't switch to {database}", Describe(ex));
            return false;
        }
        finally
        {
            ChangingTo = null;
            _change = null;
        }
    }

    // ───────────────────────────── results ─────────────────────────────

    /// <summary>A result set starts to come in. Give it a tab immediately. The rows come later, on the ticks of the run.</summary>
    private void AddResultTab(ResultSet rs)
    {
        if (_disposed)
        {
            rs.Dispose();
            return;
        }

        ShowWaiting(false);
        var grid = RunningGrids.Add(rs);
        grid.JsonRequested += (_, cell) =>
        {
            ShowJsonViewer(true);
            JsonViewer.Show(grid, cell.Row, cell.Column);
        };
        GridActions.Visibility = Visibility.Visible;
        ContentArrived?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes the result tabs and releases their data (also the temp files).</summary>
    private void ClearResults()
    {
        _grids.Clear();
        _aloneGrids.Clear();
        RemovePerformanceTabs();
        GridActions.Visibility = Visibility.Collapsed;
        MessagesList.ItemsSource = null;
        _runMessages = Array.Empty<MessageLine>();
        JsonViewer.Detach();
        ShowJsonViewer(false);
    }

    private void CopyWithHeaders_Click(object sender, RoutedEventArgs e) => CurrentGrid?.Copy(includeHeaders: true);

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentGrid is not { Result: var rs } grid) return;
        if (!rs.IsComplete)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Still loading",
                "Export CSV becomes available once all rows have arrived, so the file is always complete.");
            return;
        }
        if (!grid.PrepareAllRows("Export")) return;
        FileExport.SaveCsv(this, "results.csv", writer => ResultText.WriteCsv(writer, rs));
    }

    private void Messages_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MessagesList.SelectedItem is MessageLine { IsError: true } msg && RunMessages.LineOf(msg.Text) is { } line)
            ErrorLineActivated?.Invoke(this, line);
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

    // ───────────────────────────── shortcuts and close ─────────────────────────────

    private void OnShortcutsChanged(object? sender, EventArgs e) => ShowShortcuts();

    private void ShowShortcuts() => CopyWithHeadersButton.ToolTip =
        KeyBindings.Tip("Copies the selected cells (or the whole result) with column names; shortcut in the grid", AppCommand.CopyWithHeaders);

    public void Dispose()
    {
        StopRecord();
        _disposed = true;
        _events.Dispose();
        _runTimer.Stop();
        _settleTimer.Stop();
        _run.Cancel();
        _connection?.Dispose();
        ClearResults();
        RunBoard.QueryClosed(_queryId);
        _statsView.Dispose();
    }
}
