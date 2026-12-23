using System.Windows;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Merge;
using LeanSQL.Views.Builder;

namespace LeanSQL.Views;

/// <summary>
/// "Use in another query": the tab gives its query to the window, or gets a merged query. After that, "Take it out" gives the tab its old
/// query back, until the next change.
/// </summary>
public partial class QueryBuilderTab
{
    /// <summary>The query before the last addition.</summary>
    private sealed record Addition(Query Before, QueryBlock Block, Action? TakenOut);

    private Addition? _addition;

    /// <summary>"Use in another query…": the main window knows the other queries.</summary>
    public event EventHandler? UseInQueryRequested;

    /// <summary>"+ From another query…": the same window from the other side.</summary>
    public event EventHandler? BringInRequested;

    public Query Query => _query;

    /// <summary>The block on the canvas.</summary>
    public QueryBlock OpenBlock => _block;

    public bool IsRunning => Results.IsRunning;

    private void UseInQuery_Click(object sender, RoutedEventArgs e) => UseInQueryRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Shows a merged query, and a bar to take the addition out.</summary>
    /// <param name="takenOut">Runs after the user takes the addition out, for example to open a closed tab again.</param>
    public void ShowMerged(MergeResult merged, string name, Action? takenOut)
    {
        var before = new Addition(_query, _block, takenOut);
        ShowQuery(merged.Query, merged.Block);
        _addition = before;
        var isSource = merged.Block.Tables.Contains(merged.Box);
        AdditionText.Text = $"{name} was added to {merged.Query.Label(merged.Block)}{(isSource ? "" : " as a filter")}.";
        AdditionBar.Visibility = Visibility.Visible;
        // The box exists after the redraw, which has a higher priority.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_boxes.TryGetValue(merged.Box, out var box)) box.BringIntoView(); // a filter has no box in this block
        });
    }

    /// <summary>The tab shows a different query from now on.</summary>
    private void ShowQuery(Query query, QueryBlock block)
    {
        _query.Changed -= OnQueryChanged;
        _query = query;
        _query.Changed += OnQueryChanged;
        VariableSuggest.SetQuery(this, _query);
        SwitchTo(block);
        StateChanged?.Invoke(this, EventArgs.Empty); // the database can be different
    }

    private void TakeOut_Click(object sender, RoutedEventArgs e)
    {
        if (_addition is not { } addition) return;
        ForgetAddition();
        ShowQuery(addition.Before, addition.Block);
        addition.TakenOut?.Invoke();
    }

    private void KeepAddition_Click(object sender, RoutedEventArgs e) => ForgetAddition();

    /// <summary>After a change of the user, "Take it out" would also remove that change. Thus, it goes away.</summary>
    private void ForgetAddition()
    {
        if (_addition == null) return;
        _addition = null;
        AdditionBar.Visibility = Visibility.Collapsed;
    }
}
