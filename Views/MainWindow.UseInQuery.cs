using LeanSQL.Builder;
using LeanSQL.Views.Builder;

namespace LeanSQL.Views;

/// <summary>"Use in another query": the main window knows the open Visual Queries, and closes and opens their tabs.</summary>
public partial class MainWindow
{
    private void UseInAnotherQuery(QueryBuilderTab source)
    {
        // Only the same connection. A query cannot read from two servers, and a different login can have different permissions.
        var others = AllTabs().Select(t => t.Doc).OfType<QueryBuilderTab>()
            .Where(t => t != source && t.Session == source.Session && !t.Query.IsEmpty).ToList();
        if (source.Query.IsEmpty || others.Count == 0)
        {
            ThemedDialog.Notify(this, DialogKind.Info, "Use in another query", source.Query.IsEmpty
                ? "This query is empty. Add tables first."
                : $"There is no other Visual Query with tables for {source.Session.Server}. Open the query that you want to add this one to, " +
                  "and then try again.");
            return;
        }

        var window = new UseInQueryWindow(source, others) { Owner = this };
        if (window.ShowDialog() != true || window.Result is not { } result) return;

        Action? reopen = null;
        if (window.CloseSource && AllTabs().FirstOrDefault(t => t.Doc == source) is { Item: { } item })
        {
            // A new copy, because the closed tab still listens to its own query.
            var closed = QueryCopy.Of(source.Query);
            reopen = () =>
            {
                var current = Tabs.SelectedItem;
                OpenBuilder(source.Session, closed);
                Tabs.SelectedItem = current; // the user looks at the query that it was taken out of
            };
            RemoveTab(item, source);
        }
        result.Tab.ShowMerged(result.Merged, result.Name, reopen);
        Tabs.SelectedItem = AllTabs().First(t => t.Doc == result.Tab).Item;
    }
}
