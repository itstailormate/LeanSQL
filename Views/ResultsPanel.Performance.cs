using System.Windows.Controls;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Performance;

namespace LeanSQL.Views;

/// <summary>
/// The Performance Analyzer part of the results: the Execution plan, Reads &amp; time (Detailed runs) and Client
/// statistics tabs, and the Estimated plan tab, which opens beside the results of the last run.
/// Analyzer runs go on the app-wide <see cref="RunBoard"/>, below the query of this panel.
/// </summary>
public partial class ResultsPanel
{
    private readonly int _queryId = RunBoard.NewQueryId();
    private readonly PlanView _planView = new();
    private readonly PlanView _estimateView = new();
    private readonly ReadsTimeView _readsView = new();
    private readonly ClientStatsView _statsView;
    private readonly TabItem _planTab = new() { Header = "Execution plan" };
    private readonly TabItem _estimateTab = new() { Header = "Estimated plan" };
    private readonly TabItem _readsTab = new() { Header = "Reads & time" };
    private readonly TabItem _statsTab = new() { Header = "Client statistics" };

    /// <summary>The title of the tab: the name of the runs of this panel on the board and in the history. The main window sets it.</summary>
    public Func<string>? TabTitle { get; set; }

    /// <summary>The SQL to open in a new query tab (the CREATE INDEX of a missing index, from the plan).</summary>
    public event EventHandler<string>? QueryRequested;

    private void SetUpPerformance()
    {
        _planTab.Content = _planView;
        _estimateTab.Content = _estimateView;
        _readsTab.Content = _readsView;
        _statsTab.Content = _statsView;
        foreach (var view in new[] { _planView, _estimateView })
            view.OpenInNewQuery += (_, sql) => QueryRequested?.Invoke(this, sql);
    }

    /// <summary>After an analyzer run: puts it on the board and shows its tabs.</summary>
    private void ShowPerformance(QueryRunResult result, string script)
    {
        if (result.Analysis is not { } analysis) return; // a plain run, or a run that did not get to the server
        var plans = analysis.Plans;
        var io = analysis.Io;

        _planView.Show(plans);
        ResultTabs.Items.Add(_planTab);

        if (io != null)
        {
            _readsView.Show(io, plans);
            ResultTabs.Items.Add(_readsTab);
        }

        if (_runMode.ShowsStatistics())
        {
            // The numbers of a cancelled run can only give an incorrect comparison.
            if (analysis.Statistics is { } stats && !result.Cancelled)
                RunBoard.Add(_queryId, TabTitle?.Invoke() ?? "Query", script, stats, io);
            ResultTabs.Items.Add(_statsTab);
        }

        // The Results tab stays the tab that opens. The analysis is one click away.
    }

    /// <summary>
    /// Adds an estimated plan to the results of the last run: a tab after the other tabs, and its messages below those of the
    /// run. It replaces the estimate before it. If there is no plan, or after errors, Messages opens and tells the reason.
    /// </summary>
    private void ShowEstimate(QueryRunResult result)
    {
        MessagesList.ItemsSource = AnalyzerMessages.Below(_runMessages, AnalyzerMessages.EstimateHeading, result.Messages);
        MessagesList.ScrollIntoView(result.Messages[^1]); // each run ends with a message
        ResultTabs.SelectedItem = MessagesTab;

        ResultTabs.Items.Remove(_estimateTab);
        if (result.Analysis is not { } analysis) return;
        _estimateView.Show(analysis.Plans);
        ResultTabs.Items.Add(_estimateTab);
        if (analysis.Plans.Count > 0 && !result.HadErrors && !result.Cancelled) ResultTabs.SelectedItem = _estimateTab;
    }

    /// <summary>A new run of a script starts. The analysis of the previous run goes away (the app adds it back if this run has one).</summary>
    private void RemovePerformanceTabs()
    {
        ResultTabs.Items.Remove(_planTab);
        ResultTabs.Items.Remove(_estimateTab);
        ResultTabs.Items.Remove(_readsTab);
        ResultTabs.Items.Remove(_statsTab);
    }
}
