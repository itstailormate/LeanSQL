namespace LeanSQL.Services.Plans;

/// <summary>How a script runs: the entries of the Execute menu, and the previews of Visual Query.</summary>
public enum RunMode
{
    /// <summary>Only runs the script (Execute, F5).</summary>
    Normal,

    /// <summary>Runs the script with the actual execution plan (SET STATISTICS XML ON) and client statistics.</summary>
    Analyzer,

    /// <summary>
    /// The same as <see cref="Analyzer"/>, and also the reads for each table and the CPU and time for each statement
    /// (SET STATISTICS IO, TIME ON).
    /// </summary>
    Detailed,

    /// <summary>Shows only the estimated plan (SET SHOWPLAN_XML ON). The script does not run.</summary>
    EstimatedPlan,

    /// <summary>
    /// The previews of Visual Query: SQL Server returns only the first <see cref="RunModes.PreviewRows"/> rows
    /// (SET ROWCOUNT). The limit applies to all queries, also to a query with its own TOP and to a SELECT kept as written.
    /// </summary>
    Preview
}

/// <summary>
/// A run mode, as the ▾ menu of Execute shows it: its command (name and shortcuts) and a line that tells what the mode
/// adds.
/// </summary>
public sealed record RunChoice(RunMode Mode, AppCommand Command, string? Detail);

public static class RunModes
{
    public const int PreviewRows = 100;

    /// <summary>
    /// All run modes of the Execute menu, in menu sequence. The Execute menu and the shortcuts of the window come from this one table.
    /// Thus, a mode cannot have a menu entry without a shortcut, or a shortcut without a menu entry. The names come from the command.
    /// </summary>
    public static IReadOnlyList<RunChoice> Choices { get; } = new RunChoice[]
    {
        new(RunMode.Normal, AppCommand.Execute, null),
        new(RunMode.Analyzer, AppCommand.ExecuteAnalyzer, "actual plan + client statistics"),
        new(RunMode.Detailed, AppCommand.ExecuteDetailed, "also reads per table and CPU / time per statement (STATISTICS IO / TIME)"),
        new(RunMode.EstimatedPlan, AppCommand.EstimatedPlan, "safe for UPDATE / DELETE or very long queries")
    };

    /// <summary>True if the run returns execution plans.</summary>
    public static bool WantsPlan(this RunMode mode) => mode is RunMode.Analyzer or RunMode.Detailed or RunMode.EstimatedPlan;

    /// <summary>True if the app shows the client statistics of the run. The app collects them for all runs, for the history.</summary>
    public static bool ShowsStatistics(this RunMode mode) => mode is RunMode.Analyzer or RunMode.Detailed;

    /// <summary>False for an estimated plan: the script does not run. Thus, the results of the last run stay on the screen.</summary>
    public static bool ReplacesResults(this RunMode mode) => mode != RunMode.EstimatedPlan;

    /// <summary>False for an estimated plan (the script does not run) and for the previews of Visual Query (their limit is not in the SQL).</summary>
    public static bool GoesToHistory(this RunMode mode) => mode is not (RunMode.EstimatedPlan or RunMode.Preview);

    /// <summary>The SET statements that a mode switches on before the script and switches off after it.</summary>
    public static (string[] On, string[] Off) SetOptions(this RunMode mode) => mode switch
    {
        RunMode.Analyzer => (new[] { "SET STATISTICS XML ON;" }, new[] { "SET STATISTICS XML OFF;" }),
        RunMode.Detailed => (new[] { "SET STATISTICS XML ON;", "SET STATISTICS IO, TIME ON;" },
                             new[] { "SET STATISTICS XML OFF;", "SET STATISTICS IO, TIME OFF;" }),
        // SHOWPLAN_XML must be the only statement in its batch. While it is on, no statement runs.
        RunMode.EstimatedPlan => (new[] { "SET SHOWPLAN_XML ON;" }, new[] { "SET SHOWPLAN_XML OFF;" }),
        RunMode.Preview => (new[] { $"SET ROWCOUNT {PreviewRows};" }, new[] { "SET ROWCOUNT 0;" }),
        _ => (Array.Empty<string>(), Array.Empty<string>())
    };
}
