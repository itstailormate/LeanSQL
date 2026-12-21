using System.Windows;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Views.Analysis;

namespace LeanSQL.Views;

/// <summary>
/// The database analysis windows: one per server session and database, opened from a database's menu in the Servers view.
/// They aren't owned by the main window (they can sit behind it or on another screen); they close with their server's
/// disconnect and with the main window.
/// </summary>
public partial class MainWindow
{
    // ServerSession compares by reference, and database names come from sys.databases, so a plain tuple key is exact.
    private readonly Dictionary<(ServerSession Session, string Database), AnalysisWindow> _analysis = new();

    private void OpenAnalysis(ExplorerNode database, AnalysisTab tab)
    {
        if (database.Database is not { } name) return;
        var key = (database.Session, name);
        if (_analysis.TryGetValue(key, out var open))
        {
            open.Show(tab);
            return;
        }

        var window = new AnalysisWindow(database.Session, name, tab);
        _analysis[key] = window;
        window.Closed += (_, _) => _analysis.Remove(key);
        window.QueryRequested += (_, q) =>
        {
            var queryTab = OpenTab(database.Session, name, q.Sql);
            Activate();
            if (q.Run) _ = queryTab.ExecuteAsync();
        };
        window.Show(tab);
    }

    /// <summary>Closes the analysis windows of one server (Disconnect), or all of them (main window closing).</summary>
    private void CloseAnalysisWindows(ServerSession? session = null)
    {
        foreach (var window in _analysis.Where(kv => session == null || ReferenceEquals(kv.Key.Session, session))
                     .Select(kv => kv.Value).ToList())
            window.Close();
    }
}
