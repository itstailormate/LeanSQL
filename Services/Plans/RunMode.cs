namespace LeanSQL.Services.Plans;

/// <summary>How Execute runs a script: the entries of its split-button menu.</summary>
public enum RunMode
{
    /// <summary>Just runs it (Execute, F5).</summary>
    Normal,

    /// <summary>Runs it with the actual execution plan (SET STATISTICS XML ON) and client statistics.</summary>
    Analyzer,

    /// <summary>As <see cref="Analyzer"/>, plus reads per table and CPU / time per statement (SET STATISTICS IO, TIME ON).</summary>
    Detailed,

    /// <summary>Shows the estimated plan only (SET SHOWPLAN_XML ON): the script is not run.</summary>
    EstimatedPlan
}

/// <summary>A way to run, as Execute's ▾ menu offers it: its command (name and shortcuts) and a line saying what it adds.</summary>
public sealed record RunChoice(RunMode Mode, AppCommand Command, string? Detail);

public static class RunModes
{
    /// <summary>
    /// Every way to run, in menu order: the one table the Execute menu and the window's shortcuts are built from,
    /// so a mode can't get a menu entry without a shortcut or the other way round. Names come from the command.
    /// </summary>
    public static IReadOnlyList<RunChoice> Choices { get; } = new RunChoice[]
    {
        new(RunMode.Normal, AppCommand.Execute, null),
        new(RunMode.Analyzer, AppCommand.ExecuteAnalyzer, "actual plan + client statistics"),
        new(RunMode.Detailed, AppCommand.ExecuteDetailed, "also reads per table and CPU / time per statement (STATISTICS IO / TIME)"),
        new(RunMode.EstimatedPlan, AppCommand.EstimatedPlan, "safe for UPDATE / DELETE or very long queries")
    };

    /// <summary>Whether the run brings back execution plans.</summary>
    public static bool WantsPlan(this RunMode mode) => mode != RunMode.Normal;

    /// <summary>Whether the run's client statistics are shown (they are collected for every run, for the history).</summary>
    public static bool ShowsStatistics(this RunMode mode) => mode is RunMode.Analyzer or RunMode.Detailed;
}
