using System.Windows;
using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>One block of a query that runs alone, for the texts of its results.</summary>
/// <param name="Kind">The short name of the kind of block ("CTE", "SUB"), or "" for a part of a UNION.</param>
public sealed record RunAlone(string Kind, string Name);

/// <summary>
/// The results of a block that runs alone. They have their own tab beside the results of the full query, so that the user can
/// compare them. The next block replaces them, and a run of the full query removes them.
/// </summary>
public partial class ResultsPanel
{
    private readonly ResultGridTabs _aloneGrids;

    /// <summary>The tabs that get the rows of the current run.</summary>
    private ResultGridTabs RunningGrids => _alone == null ? _grids : _aloneGrids;

    private ResultGrid? CurrentGrid => _grids.Current ?? _aloneGrids.Current;

    private void BeginAlone(RunAlone alone)
    {
        if (_aloneGrids.Contains(JsonViewer.ShownGrid))
        {
            JsonViewer.Detach(); // it shows a value of the results that go away
            ShowJsonViewer(false);
        }
        _aloneGrids.Clear();
        _aloneGrids.Label = $"{alone.Kind} {alone.Name}".TrimStart();
        if (!_grids.IsEmpty) return;
        GridActions.Visibility = Visibility.Collapsed;
        if (_runMessages.Count == 0) ShowWaiting(true); // there are no last results to show during the run
    }

    private void ShowAlone(RunAlone alone, QueryRunResult result)
    {
        _aloneGrids.Complete();
        MessagesList.ItemsSource = AnalyzerMessages.Below(_runMessages, AnalyzerMessages.AloneHeading(alone.Name), result.Messages);
        MessagesList.ScrollIntoView(result.Messages[^1]); // each run ends with a message
        if (result.HadErrors || _aloneGrids.IsEmpty) ResultTabs.SelectedItem = MessagesTab;
        LastRowCount = result.ResultSets.Sum(r => r.TotalRows);
    }
}
