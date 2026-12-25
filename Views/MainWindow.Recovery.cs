using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The recovery copy of the unsaved query tabs: when the app writes it, and the question after a crash. The rules and the files are in
/// <see cref="RecoveryStore"/>.
/// </summary>
public partial class MainWindow
{
    /// <summary>An unsaved tab. The editor makes a new version for each change of the text, thus a compare does not read the text.</summary>
    private sealed record UnsavedTab(QueryTab Tab, UnsavedQuery Details, ITextSourceVersion Version);

    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<UnsavedTab> _copied = Array.Empty<UnsavedTab>(); // the state of the last copy

    /// <summary>Looks for changes all the time. Thus, the copy is never older than some seconds, also if the user types without a stop.</summary>
    private void InitRecovery()
    {
        _recoveryTimer.Tick += (_, _) =>
        {
            if (!ReadUnsaved().Tabs.SequenceEqual(_copied)) SaveRecoveryCopy();
        };
        _recoveryTimer.Start();
    }

    /// <summary>After a save, the copy goes immediately.</summary>
    private void WatchForRecovery(QueryTab tab) => tab.StateChanged += (_, _) =>
    {
        if (!tab.IsDirty && _copied.Any(c => c.Tab == tab)) SaveRecoveryCopy();
    };

    private (IReadOnlyList<UnsavedTab> Tabs, IReadOnlyList<ITextSource> Texts) ReadUnsaved()
    {
        var (tabs, texts) = (new List<UnsavedTab>(), new List<ITextSource>());
        foreach (var tab in AllTabs().Select(t => t.Doc).OfType<QueryTab>())
        {
            if (tab.Unsaved is not var (details, text)) continue;
            tabs.Add(new UnsavedTab(tab, details, text.Version));
            texts.Add(text);
        }
        return (tabs, texts);
    }

    private void SaveRecoveryCopy()
    {
        var (tabs, texts) = ReadUnsaved();
        _copied = tabs;
        RecoveryStore.Current.Save(() => tabs.Zip(texts, (tab, text) => tab.Details with { Sql = text.Text }).ToList());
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
