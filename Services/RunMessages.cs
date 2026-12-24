using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <summary>The texts that a run adds to Messages, and the line in the script that an error belongs to. Pure.</summary>
public static partial class RunMessages
{
    /// <summary>A run shows this number of results. A grid for each of hundreds of results stops the window.</summary>
    public const int MaxResultSets = 100;

    /// <summary>True if the next result gets a grid. <paramref name="shown"/> is the number of results of the run that have one.</summary>
    public static bool ShowsNext(int shown) => shown < MaxResultSets;

    public static MessageLine MoreResults(int total) =>
        new($"This run returned {total:N0} results. LeanSQL shows the first {MaxResultSets:N0}.", false);

    /// <summary>
    /// An error of SQL Server. The number of its line counts from the start of the batch, but for an error in a procedure or a trigger, from
    /// the start of that procedure. Then the message names the procedure, and the line stays as it is.
    /// </summary>
    /// <param name="batch">Null if the error is not from the script.</param>
    /// <param name="lineOffset">The number of lines above the script, if it is a selection.</param>
    public static MessageLine Error(int number, int level, int state, string? procedure, int line, string text, SqlBatch? batch, int lineOffset)
    {
        var start = $"Msg {number}, Level {level}, State {state}, ";
        // SQL Server also gives a procedure for a mistake in CREATE PROCEDURE itself. There the line counts from the start of the batch.
        if (!string.IsNullOrEmpty(procedure) && !(batch != null && DefinesModule().IsMatch(batch.Text)))
            return new($"{start}Procedure {procedure}, Line {line}\n{text}", true);
        return new($"{start}Line {(line > 0 ? line + (batch?.StartLine ?? 0) + lineOffset : 0)}\n{text}", true);
    }

    /// <summary>GO 0, or a number after GO that is too large.</summary>
    public static MessageLine Skipped(SqlBatch batch, int lineOffset)
    {
        var line = batch.StartLine + batch.Text.Count(c => c == '\n') + 1 + lineOffset;
        return new($"The number after GO in line {line} is 0 or too large. The batch above it was not run.", false);
    }

    /// <summary>
    /// The connection closed during the run: the server or the network stopped, or LeanSQL closed it because it could not switch off an
    /// option of the run.
    /// </summary>
    /// <param name="notAllRan">True if there are batches that did not start.</param>
    public static MessageLine ConnectionClosed(bool notAllRan) => new(
        "The connection of this tab is closed." + (notAllRan ? " The batches that hadn't started were not run." : "") +
        "\nIf a transaction was open, SQL Server rolled it back. #temp tables and SET options are gone." +
        "\nThe next run opens a new connection. Look at the Database box first: a USE in this script doesn't count for it.", true);

    /// <summary>The line in the script (from 1) of an error, for a double-click. Null if the error is not in the script itself.</summary>
    public static int? LineOf(string error) =>
        ScriptLine().Match(error) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var line) && line >= 1 ? line : null;

    /// <summary>True for an error in a procedure or a trigger: its line is not a line of the script.</summary>
    public static bool IsInProcedure(string error) => ProcedureLine().IsMatch(error);

    [GeneratedRegex(@"^Msg \d+, Level \d+, State \d+, Line (\d+)")]
    private static partial Regex ScriptLine();

    [GeneratedRegex(@"^Msg \d+, Level \d+, State \d+, Procedure ")]
    private static partial Regex ProcedureLine();

    /// <summary>In doubt (for example, the words are in a comment), the error keeps the line of the script.</summary>
    [GeneratedRegex(@"\b(?:CREATE(?:\s+OR\s+ALTER)?|ALTER)\s+(?:PROC(?:EDURE)?|FUNCTION|TRIGGER|VIEW)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefinesModule();
}
