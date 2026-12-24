using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LeanSQL.Services.History;

[JsonConverter(typeof(JsonStringEnumConverter<RunOutcome>))]
public enum RunOutcome
{
    Completed, Failed, Cancelled,

    /// <summary>The run did not end. Only the memory of the app has such runs, never the file.</summary>
    Running
}

/// <summary>One run in the history: what ran, where, and how it ended. It never contains results. Pure.</summary>
public sealed partial record RunRecord
{
    /// <summary>The history does not keep longer SQL. Ten long scripts would make each save slow.</summary>
    public const int MaxSqlLength = 500_000;

    /// <summary>The tab that ran it. Each tab gets a new id when it opens. Thus, after a restart, the id agrees with no tab.</summary>
    public Guid TabId { get; init; }

    public required DateTime Started { get; init; }

    /// <summary>The name of the tab at the time of the run.</summary>
    public required string Tab { get; init; }

    public required string Server { get; init; }
    public required string User { get; init; }

    /// <summary>The database where the run started. A USE in the script can change it during the run.</summary>
    public required string Database { get; init; }

    /// <summary>The SQL that ran. Null if the history does not keep it: refer to <see cref="Secret"/>.</summary>
    public string? Sql { get; init; }

    /// <summary>The type of password that <see cref="SqlSecrets"/> found. Null if there is none (the SQL can also be too long).</summary>
    public string? Secret { get; init; }

    public RunOutcome Outcome { get; init; }

    /// <summary>All rows of all results. Null if the run gave no result.</summary>
    public long? Rows { get; init; }

    public TimeSpan Elapsed { get; init; }

    /// <summary>The first error message of a run that failed.</summary>
    public string? Error { get; init; }

    /// <summary>A run that starts now.</summary>
    public static RunRecord Start(Guid tabId, DateTime started, string tab, string server, string user, string database, string sql)
    {
        var tooLong = sql.Length > MaxSqlLength;
        var secret = tooLong ? null : SqlSecrets.Find(sql);
        return new RunRecord
        {
            TabId = tabId,
            Started = started,
            Tab = tab,
            Server = server,
            User = user,
            Database = database,
            Sql = tooLong || secret != null ? null : sql,
            Secret = secret,
            Outcome = RunOutcome.Running
        };
    }

    /// <summary>True for the same run, also if only one of the two records has its end. A tab runs one script at a time.</summary>
    public bool IsSameRun(RunRecord other) => TabId == other.TabId && Started == other.Started;

    /// <summary>The user closed the tab during the run.</summary>
    public RunRecord Stop(TimeSpan elapsed, long? rows) => this with { Outcome = RunOutcome.Cancelled, Elapsed = elapsed, Rows = rows };

    /// <summary>
    /// The run ended. <paramref name="lineOffset"/> is the number of lines above the selection that ran. The history keeps only the
    /// selection, thus the error gets the line in the selection.
    /// </summary>
    public RunRecord End(QueryRunResult result, TimeSpan elapsed, int lineOffset)
    {
        var outcome = result.Cancelled ? RunOutcome.Cancelled : result.HadErrors ? RunOutcome.Failed : RunOutcome.Completed;
        return this with
        {
            Outcome = outcome,
            Elapsed = elapsed,
            Rows = result.ResultSets.Count == 0 ? null : result.ResultSets.Sum(r => r.TotalRows),
            Error = outcome == RunOutcome.Failed ? ErrorText(result, lineOffset) : null
        };
    }

    /// <summary>
    /// The text of an error can repeat a part of the SQL ("Incorrect syntax near 'my password'"). Thus, if the history does not keep the
    /// SQL, it keeps only the line with the numbers ("Msg 102, Level 15, …").
    /// </summary>
    private string? ErrorText(QueryRunResult result, int lineOffset)
    {
        if (result.Messages.FirstOrDefault(m => m.IsError)?.Text is not { } text) return null;
        if (RunMessages.IsInProcedure(text)) return Sql == null ? text.Split('\n')[0] : text; // its line is not a line of the selection
        if (MessageNumbers().Match(text) is not { Success: true } numbers) return Sql == null ? null : text;
        var line = int.Parse(numbers.Groups["line"].Value) - lineOffset;
        var heading = numbers.Groups["start"].Value + Math.Max(line, 0);
        return Sql == null ? heading : heading + text[numbers.Length..];
    }

    [GeneratedRegex(@"^(?<start>Msg \d+, Level \d+, State \d+, Line )(?<line>\d{1,9})")]
    private static partial Regex MessageNumbers();

    /// <summary>True if each word of the filter is in the SQL, the tab, the server or the database.</summary>
    public bool Matches(string filter) =>
        filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(word =>
            new[] { Sql, Tab, Server, Database }.Any(text => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true));
}
