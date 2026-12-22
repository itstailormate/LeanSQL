using System.Windows;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Views.Analysis;

namespace LeanSQL.Views;

/// <summary>
/// The database analysis windows: one for each server session and database. The user opens them from the menu of a
/// database in the Servers view.
/// The main window does not own them (they can be behind it or on a different screen). They close when their server
/// disconnects and when the main window closes.
/// </summary>
public partial class MainWindow
{
    // ServerSession compares by reference, and database names come from sys.databases. Thus, a plain tuple key is exact.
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

    /// <summary>Closes the analysis windows of one server (Disconnect), or all of them (when the main window closes).</summary>
    private void CloseAnalysisWindows(ServerSession? session = null)
    {
        foreach (var window in _analysis.Where(kv => session == null || ReferenceEquals(kv.Key.Session, session))
                     .Select(kv => kv.Value).ToList())
            window.Close();
    }
}
