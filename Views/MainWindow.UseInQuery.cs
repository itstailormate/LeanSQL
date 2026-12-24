using LeanSQL.Builder;
using LeanSQL.Views.Builder;

namespace LeanSQL.Views;

/// <summary>"Use in another query": the main window knows the open Visual Queries, and closes and opens their tabs.</summary>
public partial class MainWindow
{
    /// <summary>
    /// The other Visual Queries of the same connection. A query cannot read from two servers, and a different login can have different
    /// permissions.
    /// </summary>
    private IReadOnlyList<QueryBuilderTab> OtherQueries(QueryBuilderTab tab) =>
        AllTabs().Select(t => t.Doc).OfType<QueryBuilderTab>().Where(t => t != tab && t.Session == tab.Session).ToList();

    /// <summary>"Use in another query…": this query goes to a different one, or to a new one.</summary>
    private void UseInAnotherQuery(QueryBuilderTab source)
    {
        if (source.Query.IsEmpty)
            ThemedDialog.Notify(this, DialogKind.Info, "Use in another query", "This query is empty. Add tables first.");
        else
            Merge(source, OtherQueries(source), bringIn: false);
    }

    /// <summary>"+ From another query…": a different query comes into this one.</summary>
    private void BringInQuery(QueryBuilderTab target)
    {
        var sources = OtherQueries(target).Where(t => !t.Query.IsEmpty).ToList();
        if (sources.Count == 0)
            ThemedDialog.Notify(this, DialogKind.Info, "Add from another query",
                $"There is no other Visual Query with tables for {target.Session.Server}. Open the query that you want to add, and then try again.");
        else
            Merge(target, sources, bringIn: true);
    }

    private void Merge(QueryBuilderTab tab, IReadOnlyList<QueryBuilderTab> others, bool bringIn)
    {
        var window = new UseInQueryWindow(tab, others, bringIn) { Owner = this };
        if (window.ShowDialog() != true || window.Result is not { } result) return;

        Action? reopen = null;
        if (result.CloseSource && AllTabs().FirstOrDefault(t => t.Doc == result.Source) is { Item: { } item })
        {
            // A new copy, because the closed tab still listens to its own query.
            var closed = QueryCopy.Of(result.Source.Query);
            var name = result.Source.GivenName;
            reopen = () =>
            {
                var current = Tabs.SelectedItem;
                var opened = OpenBuilder(tab.Session, closed);
                if (name != null) opened.Rename(name);
                Tabs.SelectedItem = current; // the user looks at the query that it was taken out of
            };
            RemoveTab(item, result.Source);
        }
        var target = result.Target ?? OpenBuilder(tab.Session);
        target.ShowMerged(result.Merged, result.Name, reopen);
        Tabs.SelectedItem = AllTabs().First(t => t.Doc == target).Item;
    }
}
