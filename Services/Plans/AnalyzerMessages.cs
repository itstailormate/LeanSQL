namespace LeanSQL.Services.Plans;

/// <summary>
/// The texts of the Performance Analyzer in Messages. The numbers have their own tabs. Thus, Messages stays short,
/// and shows mainly the output of the script.
/// </summary>
public static class AnalyzerMessages
{
    /// <summary>The line between the messages of the last run and the messages of an estimated plan.</summary>
    public const string EstimateHeading = "── Estimated plan ──";

    /// <summary>
    /// "(1,000 rows affected)". SQL Server also counts the row that contains the plan. That count gets a label. It stays in the
    /// list, so that an incorrect label cannot hide a count of the script.
    /// </summary>
    public static string RowCount(long rows, bool isPlanRow) =>
        $"({rows:N0} row{(rows == 1 ? "" : "s")} affected)" + (isPlanRow ? " · Performance Analyzer (the plan's row)" : "");

    /// <summary>
    /// Reads the STATISTICS IO / TIME messages and replaces them with one line, which has the totals. If SQL Server
    /// sends them in a different language, LeanSQL does not know them, and they stay.
    /// </summary>
    public static IoStatistics TakeStatistics(List<MessageLine> messages)
    {
        var taken = messages.Where(IsStatistics).Select(m => m.Text).ToList();
        var io = IoStatistics.Parse(taken);
        if (taken.Count == 0) return io;
        messages.RemoveAll(IsStatistics);
        messages.Add(new MessageLine(Summary(io), false));
        return io;
    }

    /// <summary>The messages of an estimated plan, below the messages of the last run (if there are any).</summary>
    public static IReadOnlyList<MessageLine> WithEstimate(IReadOnlyList<MessageLine> lastRun, IReadOnlyList<MessageLine> estimate) =>
        Below(lastRun, EstimateHeading, estimate);

    /// <summary>The line above the messages of a block that ran alone.</summary>
    public static string AloneHeading(string name) => $"── {name} only ──";

    /// <summary>The messages of a run that keeps the last results, below the messages of the last run (if there are any).</summary>
    public static IReadOnlyList<MessageLine> Below(IReadOnlyList<MessageLine> lastRun, string heading, IReadOnlyList<MessageLine> messages) =>
        lastRun.Count == 0 ? messages : lastRun.Append(new MessageLine(heading, false)).Concat(messages).ToList();

    private static string Summary(IoStatistics io)
    {
        var tables = io.Tables.Count;
        var reads = tables == 0
            ? "no table reads"
            : $"{PlanFormat.Number(io.AllLogicalReads)} logical reads from {tables} table{(tables == 1 ? "" : "s")}";
        return $"Performance Analyzer: {reads} · CPU {PlanFormat.Ms(io.CpuMs)} · elapsed {PlanFormat.Ms(io.ElapsedMs)} · " +
               $"compile {PlanFormat.Ms(io.CompileElapsedMs)} (details in Reads & time)";
    }

    private static bool IsStatistics(MessageLine message) => !message.IsError && IoStatistics.IsStatistics(message.Text);
}
