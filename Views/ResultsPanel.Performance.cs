using System.Windows.Controls;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Performance;

namespace LeanSQL.Views;

/// <summary>
/// The Performance Analyzer's part of the results: the Execution plan, Reads &amp; time (Detailed runs) and Client
/// statistics tabs. Analyzer runs go on the app-wide <see cref="RunBoard"/>, under this panel's query.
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

    /// <summary>The name this panel's runs carry on the board: the tab's title (set by the main window).</summary>
    public Func<string>? BoardName { get; set; }

    /// <summary>SQL to open in a new query tab (a missing index's CREATE INDEX, from the plan).</summary>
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
        if (result.Analysis is not { } analysis) return; // a plain run, or one that never reached the server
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
            // A cancelled run's numbers would only mislead the comparison.
            if (analysis.Statistics is { } stats && !result.Cancelled)
                RunBoard.Add(_queryId, BoardName?.Invoke() ?? "Query", script, stats, io);
            ResultTabs.Items.Add(_statsTab);
        }

        // Results stay the tab that opens; the analysis is a click away. An estimated plan has no results to show.
        if (mode == RunMode.EstimatedPlan && plans.Count > 0 && !result.HadErrors) ResultTabs.SelectedItem = _planTab;
    }

    /// <summary>A new run starts: the previous run's analysis goes (it's added back if this run has one).</summary>
    private void RemovePerformanceTabs()
    {
        ResultTabs.Items.Remove(_planTab);
        ResultTabs.Items.Remove(_readsTab);
        ResultTabs.Items.Remove(_statsTab);
    }
}
