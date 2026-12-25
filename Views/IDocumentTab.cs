using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>All items in a tab of the main window: a query editor or a table analysis.</summary>
public interface IDocumentTab : IDisposable
{
    ServerSession Session { get; }

    /// <summary>The text in the tab strip.</summary>
    string Header { get; }

    string HeaderToolTip { get; }

    /// <summary>True if <see cref="ConfirmClose"/> has a question. A sign-out from Windows needs the answer without a dialog.</summary>
    bool HasUnsavedWork { get; }

    /// <summary>Asks about unsaved work. Returns false if the user wants to keep the tab open.</summary>
    bool ConfirmClose();

    /// <summary>The header, tooltip or status changed.</summary>
    event EventHandler? StateChanged;
}

/// <summary>A tab whose SQL you can save to a .sql file (Save / Ctrl+S, Save as / Ctrl+Shift+S).</summary>
public interface ISavableTab
{
    /// <summary>
    /// Saves the SQL. It asks for a file the first time, or always if <paramref name="saveAs"/> is true. Returns false
    /// if the user cancels or if the save fails.
    /// </summary>
    bool Save(bool saveAs);
}

/// <summary>
/// The state of the last run of a tab. It shows around the Execute buttons (dashed yellow, then green or red for some
/// seconds).
/// </summary>
public enum RunState { Idle, Running, Succeeded, Failed }

/// <summary>
/// A tab that runs SQL and shows results (F5, Cancel, Ctrl+R, the counters of the status bar). The <see cref="ResultsPanel"/> of the tab
/// owns the run, its state, counters, Cancel and RunFinished. The tab adds only the items that are
/// different for each tab: the SQL that Execute runs, and where it runs.
/// </summary>
public interface IRunnableTab : IDocumentTab
{
    ResultsPanel Results { get; }

    /// <summary>The name of the tab without decorations ("Query 5", "orders.sql"). The app uses it as the label of its runs.</summary>
    string Title { get; }

    /// <summary>Changes only the name on the tab, not its file. An empty name brings the automatic name back.</summary>
    void Rename(string name);

    string Database { get; }

    /// <summary>
    /// Shows the SQL of an earlier run, from the history. Returns false, and changes nothing, if the tab does not have this SQL now.
    /// </summary>
    bool ShowSql(string sql);

    /// <summary>Runs the SQL of the tab: plainly, or with the Performance Analyzer (the ▾ menu of Execute).</summary>
    Task ExecuteAsync(RunMode mode = RunMode.Normal);

    /// <summary>The Database dropdown on the toolbar: the database where the SQL of the tab runs.</summary>
    Task ChangeDatabaseAsync(string database);

    /// <summary>Moves the keyboard focus from the toolbar into the tab: to the editor, if it has one.</summary>
    void FocusContent();

    /// <summary>Hides or shows the results (Ctrl+R).</summary>
    void ToggleResults();
}
