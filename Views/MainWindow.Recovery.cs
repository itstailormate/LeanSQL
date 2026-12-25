using System.Windows.Threading;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The recovery copy of the unsaved query tabs: when the app writes it, and the question after a crash. The rules and the files are in
/// <see cref="RecoveryStore"/>.
/// </summary>
public partial class MainWindow
{
    /// <summary>It starts at the first change after a write, and a later change does not start it again. Thus, it also ends while the user types.</summary>
    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private void InitRecovery() => _recoveryTimer.Tick += (_, _) => SaveRecoveryCopy();

    private void WatchForRecovery(QueryTab tab)
    {
        var wasDirty = tab.IsDirty;
        tab.TextEdited += (_, _) => _recoveryTimer.Start();
        tab.StateChanged += (_, _) =>
        {
            if (wasDirty && !tab.IsDirty) SaveRecoveryCopy(); // saved: the copy goes immediately
            else if (tab.IsDirty) _recoveryTimer.Start();     // possibly a new name or database
            wasDirty = tab.IsDirty;
        };
    }

    private void SaveRecoveryCopy()
    {
        _recoveryTimer.Stop();
        var queries = AllTabs().Select(t => t.Doc).OfType<QueryTab>().Select(t => t.UnsavedCopy()).OfType<Func<UnsavedQuery>>().ToList();
        RecoveryStore.Current.Save(() => queries.Select(read => read()).ToList());
    }

    /// <summary>After a normal close, there is nothing to recover.</summary>
    private void EndRecovery()
    {
        _recoveryTimer.Stop();
        RecoveryStore.Current.Delete();
    }

    /// <summary>
    /// After a connection: if a crash left queries of this server and login, the method asks and opens them. It does not run them. Returns true
    /// if it opened a tab.
    /// </summary>
    private bool OpenRecovered(ServerSession session)
    {
        var store = RecoveryStore.Current;
        var queries = store.LeftOver(session.Server, session.UserLabel);
        if (queries.Count == 0) return false;

        var one = queries.Count == 1;
        var answer = ThemedDialog.Ask(this, DialogKind.Question, $"LeanSQL closed without saving {(one ? "1 query" : $"{queries.Count} queries")}",
            one ? "Open it?" : "Open them?", "Open", "Delete", "Later");
        if (answer == DialogChoice.Cancel) return false; // asks again at the next connection

        if (answer == DialogChoice.Primary)
        {
            foreach (var q in queries)
                OpenTab(session, q.Database, q.Sql, q.FilePath != null ? new SavedFile(q.FilePath, q.FileWritten) : null, q.Number).MarkRecovered(q.Name);
            SaveRecoveryCopy();
            if (!store.Finish()) return true; // the new copy failed: the old one stays
        }
        store.RemoveLeftOver(session.Server, session.UserLabel);
        return answer == DialogChoice.Primary;
    }
}
