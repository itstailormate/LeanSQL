using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>Anything that lives in a main-window tab: a query editor or a table analysis.</summary>
public interface IDocumentTab : IDisposable
{
    ServerSession Session { get; }

    /// <summary>Text in the tab strip.</summary>
    string Header { get; }

    string HeaderToolTip { get; }

    /// <summary>Asks about unsaved work; false if the user wants to keep the tab open.</summary>
    bool ConfirmClose();

    /// <summary>Header, tooltip or status changed.</summary>
    event EventHandler? StateChanged;
}

/// <summary>A tab whose SQL can be saved to a .sql file (Save / Ctrl+S, Save as / Ctrl+Shift+S).</summary>
public interface ISavableTab
{
    /// <summary>Saves (asking for a file the first time, or always with <paramref name="saveAs"/>); false if cancelled or failed.</summary>
    bool Save(bool saveAs);
}

/// <summary>Where a tab's last run is: shown around the Execute buttons (dashed yellow, then green or red for a few seconds).</summary>
public enum RunState { Idle, Running, Succeeded, Failed }

/// <summary>
/// A tab that runs SQL and shows results (F5, Cancel, Ctrl+R, the status bar's counters). The run itself, its
/// state, counters, Cancel and RunFinished, belongs to its <see cref="ResultsPanel"/>; the tab adds only what
/// differs per tab: what Execute runs, and where.
/// </summary>
public interface IRunnableTab : IDocumentTab
{
    ResultsPanel Results { get; }

    /// <summary>The tab's name without decorations ("Query 5", "orders.sql"): how its runs are labelled.</summary>
    string Title { get; }

    string Database { get; }

    /// <summary>Runs the tab's SQL: plainly, or with the Performance Analyzer (Execute's ▾ menu).</summary>
    Task ExecuteAsync(RunMode mode = RunMode.Normal);

    /// <summary>The toolbar's Database dropdown: where the tab's SQL runs.</summary>
    Task ChangeDatabaseAsync(string database);

    /// <summary>Hides or shows the results (Ctrl+R).</summary>
    void ToggleResults();
}
