using System.Windows;
using LeanSQL.Services;
using LeanSQL.Services.History;
using LeanSQL.Services.Organizer;
using LeanSQL.Views.History;

namespace LeanSQL.Views;

/// <summary>
/// The history window (one for the app). The main window does not own it, so that it can be behind it or on a different screen. It closes
/// when the main window closes.
/// </summary>
public partial class MainWindow
{
    private HistoryWindow? _history;

    /// <summary>The tabs that the history opened, each with its run. Thus, a second double-click goes to the same tab.</summary>
    private readonly HashSet<(Guid Tab, Guid RunTab, DateTime Started)> _reopened = new();

    private void History_Click(object sender, RoutedEventArgs e) => ShowHistory();

    private void ShowHistory()
    {
        if (_history != null)
        {
            if (_history.WindowState == WindowState.Minimized) _history.WindowState = WindowState.Normal;
            _history.Activate();
            return;
        }

        _history = new HistoryWindow();
        _history.Closed += (_, _) => _history = null;
        _history.GoToRequested += (_, run) => GoToRun(run);
        _history.OpenRequested += (_, run) => OpenInNewQuery(run);
        _history.DocumentationRequested += (_, _) => OpenDocumentation("history-passwords");
        _history.Show();
    }

    /// <summary>Goes to the tab of a run. If no open tab has its SQL, the SQL opens in a new query tab.</summary>
    private void GoToRun(RunRecord run)
    {
        if (AllTabs().FirstOrDefault(t => t.Doc is IRunnableTab tab && ShowRun(tab, run)).Item is { } open)
        {
            BringToFront();
            Tabs.SelectedItem = open;
        }
        else if (run.Sql != null)
        {
            OpenInNewQuery(run);
        }
    }

    /// <summary>
    /// Shows the SQL of a run in a tab that ran it or that the history opened for it. Returns false if the tab does not have the SQL. If the
    /// run is in progress, or if the history did not keep its SQL, the tab that ran it is always the correct one.
    /// </summary>
    private bool ShowRun(IRunnableTab tab, RunRecord run)
    {
        var ranHere = tab.Results.TabId == run.TabId;
        if (!ranHere && !_reopened.Contains((tab.Results.TabId, run.TabId, run.Started))) return false;
        if (run.Sql != null && tab.ShowSql(run.Sql)) return true;
        return ranHere && (run.Sql == null || run.Outcome == RunOutcome.Running);
    }

    /// <summary>
    /// Opens the SQL of a run in a new query tab, in the database where it ran, but does not run it. If the server has more than one
    /// session, the method uses the login of the run. If it has none, the method offers to connect.
    /// </summary>
    private void OpenInNewQuery(RunRecord run)
    {
        BringToFront(); // first, because the question about the server belongs to this window
        var session = _sessions.FirstOrDefault(s => OrganizerRules.SameServer(s.Server, run.Server) && s.UserLabel == run.User)
                      ?? EnsureSession(run.Server, $"The database {run.Database}");
        if (session == null) return;
        IRunnableTab tab = OpenTab(session, run.Database, run.Sql);
        _reopened.Add((tab.Results.TabId, run.TabId, run.Started));
    }

    private void CloseHistory() => _history?.Close();
}
