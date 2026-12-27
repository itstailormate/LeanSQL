using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <summary>One text in Messages.</summary>
/// <param name="Error">The data of the text, if it is an error of SQL Server.</param>
public sealed record MessageLine(string Text, bool IsError, RunError? Error = null);

/// <summary>An error that SQL Server gave during a run.</summary>
/// <param name="Procedure">The procedure or trigger with the error. Null if the error is in the script itself.</param>
/// <param name="Line">The line in the script (from 1), or in the procedure. 0 if SQL Server gave no line.</param>
public sealed record RunError(int Number, int Level, int State, string? Procedure, int Line, string Message)
{
    /// <summary>The line in the script, for a double-click. Null if the error is not in the script itself.</summary>
    public int? ScriptLine => Procedure == null && Line > 0 ? Line : null;

    /// <summary>The line without the message. The message can repeat a part of the SQL.</summary>
    public string Heading => $"Msg {Number}, Level {Level}, State {State}, {(Procedure == null ? "" : $"Procedure {Procedure}, ")}Line {Line}";

    public string Text => $"{Heading}\n{Message}";

    /// <summary>The same error, with the line in the selection that ran.</summary>
    /// <param name="lineOffset">The number of lines above the selection.</param>
    public RunError InSelection(int lineOffset) => ScriptLine is { } line ? this with { Line = Math.Max(line - lineOffset, 0) } : this;
}

/// <summary>
/// The last text of PRINT or RAISERROR during a run. The panel reads it on its ticks: a script can send thousands of texts in a second.
/// </summary>
public sealed class LiveMessage : IProgress<string>
{
    private const int MaxLength = 100;

    private volatile string? _text;

    /// <summary>The text in one short line. Null if there is none yet.</summary>
    public string? Text => _text;

    public void Report(string value)
    {
        var line = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length > 0) _text = line.Length > MaxLength ? line[..MaxLength] + "…" : line;
    }
}

/// <summary>The texts that a run adds to Messages.</summary>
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
        // SQL Server also gives a procedure for a mistake in CREATE PROCEDURE itself. There the line counts from the start of the batch.
        var inProcedure = !string.IsNullOrEmpty(procedure) && !(batch != null && DefinesModule().IsMatch(batch.Text));
        var error = inProcedure
            ? new RunError(number, level, state, procedure, line, text)
            : new RunError(number, level, state, null, line > 0 ? line + (batch?.StartLine ?? 0) + lineOffset : 0, text);
        return new MessageLine(error.Text, true, error);
    }

    /// <summary>True for the texts that the script itself sends: PRINT is 0, and RAISERROR with a text is 50000.</summary>
    public static bool IsFromScript(int number) => number is 0 or 50000;

    public static MessageLine NotAllSaved(int result, int maxRows) => new(
        $"Result set {result}: the disk with the temp folder is full or almost full, so not all rows after the first {maxRows:N0} are saved. " +
        "Export CSV will be incomplete.", true);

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

    /// <summary>In doubt (for example, the words are in a comment), the error keeps the line of the script.</summary>
    [GeneratedRegex(@"\b(?:CREATE(?:\s+OR\s+ALTER)?|ALTER)\s+(?:PROC(?:EDURE)?|FUNCTION|TRIGGER|VIEW)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefinesModule();
}
