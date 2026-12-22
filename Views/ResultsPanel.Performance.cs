using System.Windows.Controls;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Performance;

namespace LeanSQL.Views;

/// <summary>
/// The Performance Analyzer part of the results: the Execution plan, Reads &amp; time (Detailed runs) and Client
/// statistics tabs. Analyzer runs go on the app-wide <see cref="RunBoard"/>, below the query of this panel.
/// </summary>
public partial class ResultsPanel
{
    private readonly int _queryId = RunBoard.NewQueryId();
    private readonly PlanView _planView = new();
    private readonly ReadsTimeView _readsView = new();
    private readonly ClientStatsView _statsView;
    private readonly TabItem _planTab = new();
    private readonly TabItem _readsTab = new() { Header = "Reads & time" };
    private readonly TabItem _statsTab = new() { Header = "Client statistics" };

    /// <summary>The name of the runs of this panel on the board: the title of the tab (the main window sets it).</summary>
    public Func<string>? BoardName { get; set; }

    /// <summary>The SQL to open in a new query tab (the CREATE INDEX of a missing index, from the plan).</summary>
    public event EventHandler<string>? QueryRequested;

    private void SetUpPerformance()
    {
        _planTab.Content = _planView;
        _readsTab.Content = _readsView;
        _statsTab.Content = _statsView;
        _planView.OpenInNewQuery += (_, sql) => QueryRequested?.Invoke(this, sql);
    }

    /// <summary>After an analyzer run: puts it on the board and shows its tabs.</summary>
    private void ShowPerformance(QueryRunResult result, RunMode mode, string script)
    {
        if (result.Analysis is not { } analysis) return; // a plain run, or a run that did not get to the server
        var plans = analysis.Plans;
        var io = analysis.Io;

        _planTab.Header = mode == RunMode.EstimatedPlan ? "Estimated plan" : "Execution plan";
        _planView.Show(plans);
        ResultTabs.Items.Add(_planTab);

        if (io != null)
        {
            _readsView.Show(io, plans);
            ResultTabs.Items.Add(_readsTab);
        }

        if (mode.ShowsStatistics())
        {
            // The numbers of a cancelled run can only give an incorrect comparison.
            if (analysis.Statistics is { } stats && !result.Cancelled)
                RunBoard.Add(_queryId, BoardName?.Invoke() ?? "Query", script, stats, io);
            ResultTabs.Items.Add(_statsTab);
        }

        // The Results tab stays the tab that opens. The analysis is one click away. An estimated plan has no results to show.
        if (mode == RunMode.EstimatedPlan && plans.Count > 0 && !result.HadErrors) ResultTabs.SelectedItem = _planTab;
    }

    /// <summary>A new run starts. The analysis of the previous run goes away (the app adds it back if this run has one).</summary>
    private void RemovePerformanceTabs()
    {
        ResultTabs.Items.Remove(_planTab);
        ResultTabs.Items.Remove(_readsTab);
        ResultTabs.Items.Remove(_statsTab);
    }
}
