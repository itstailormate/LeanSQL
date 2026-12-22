namespace LeanSQL.Services.Plans;

/// <summary>One Performance Analyzer run on the board.</summary>
public sealed class BoardRun
{
    public required int QueryId { get; init; }
    public required string QueryName { get; init; }

    /// <summary>1, 2, 3 … for each query.</summary>
    public required int Number { get; init; }

    public required string Sql { get; init; }

    /// <summary>
    /// <see cref="Sql"/> with less whitespace. The app calculates it one time and compares it often (each cell of each
    /// redraw).
    /// </summary>
    public required string SqlKey { get; init; }

    /// <summary>The SQL is different from the previous run of the query on the board.</summary>
    public required bool SqlChanged { get; init; }

    public required ClientStatistics Stats { get; init; }

    /// <summary>STATISTICS IO / TIME (only Detailed runs).</summary>
    public IoStatistics? Io { get; init; }

    public RunMode Mode => Stats.Mode;
    public bool IsDetailed => Io != null;

    /// <summary>The total logical reads for all tables (only Detailed runs).</summary>
    public long? LogicalReads => Io?.Tables.Sum(t => t.LogicalReads + t.LobLogicalReads);
}

/// <summary>The runs of a query on the board, as the Client statistics tab shows them (oldest → newest).</summary>
public sealed record BoardGroup(int QueryId, string Name, bool IsCurrent, bool IsClosed, IReadOnlyList<BoardRun> Runs);

/// <summary>
/// The Client statistics board: Performance Analyzer runs from all tabs, for the session (not saved). Each tab
/// is a "query". The run numbers of a query start at 1. The board keeps the last <see cref="Capacity"/> runs. The oldest runs go first.
/// </summary>
public static class RunBoard
{
    public const int Capacity = 20;

    private static readonly List<BoardRun> Runs = new();
    private static readonly HashSet<int> Closed = new();
    private static readonly Dictionary<int, int> LastNumber = new(); // the numbers continue when runs go off the board
    private static readonly object Gate = new();
    private static int _nextQueryId;

    /// <summary>A run was added or removed, a query closed, or the board was reset. This occurs on the thread of the caller.</summary>
    public static event EventHandler? Changed;

    /// <summary>An ID for a new query (a results panel). The board groups the runs of the query under it.</summary>
    public static int NewQueryId() => Interlocked.Increment(ref _nextQueryId);

    public static BoardRun Add(int queryId, string queryName, string sql, ClientStatistics stats, IoStatistics? io)
    {
        BoardRun run;
        lock (Gate)
        {
            var previous = Runs.LastOrDefault(r => r.QueryId == queryId);
            var key = Squash(sql);
            var number = (LastNumber.TryGetValue(queryId, out var n) ? n : 0) + 1;
            LastNumber[queryId] = number;
            run = new BoardRun
            {
                QueryId = queryId,
                QueryName = queryName,
                Number = number,
                Sql = sql,
                SqlKey = key,
                SqlChanged = previous != null && previous.SqlKey != key,
                Stats = stats,
                Io = io
            };
            Runs.Add(run);
            if (Runs.Count > Capacity) Runs.RemoveAt(0);
        }
        Changed?.Invoke(null, EventArgs.Empty);
        return run;
    }

    public static void Remove(BoardRun run)
    {
        lock (Gate) Runs.Remove(run);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The tab of the query closed. Its runs stay, with the label "(closed)".</summary>
    public static void QueryClosed(int queryId)
    {
        lock (Gate)
        {
            // The board must keep only queries with runs on the board. Reset removes them.
            if (!Runs.Any(r => r.QueryId == queryId)) return;
            Closed.Add(queryId);
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Runs.Clear();
            LastNumber.Clear();
            Closed.Clear();
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The board by query: the current query first, then the other queries by their latest run.</summary>
    public static List<BoardGroup> Groups(int currentQueryId)
    {
        lock (Gate)
        {
            return Runs.GroupBy(r => r.QueryId)
                .Select(g => new BoardGroup(g.Key, g.Last().QueryName, g.Key == currentQueryId, Closed.Contains(g.Key), g.ToList()))
                .OrderByDescending(g => g.IsCurrent)
                .ThenByDescending(g => g.Runs[^1].Stats.At)
                .ToList();
        }
    }

    /// <summary>True if the SQL is the same. Whitespace differences are ignored (a new indent is not an edit).</summary>
    public static bool SameSql(string a, string b) => Squash(a) == Squash(b);

    internal static string Squash(string sql) => string.Join(" ", sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// The comparison rules of the board. They have no side effects. They tell which earlier run a run is compared with
/// (for ▲ / ▼), and which runs
/// the average of a query includes. <paramref name="acrossSqlChanges"/> is the Settings switch "Compare runs across SQL changes".
/// </summary>
public static class BoardRules
{
    /// <summary>
    /// The run that this run is compared with: the previous run of the query (the previous Detailed run for server
    /// numbers).
    /// </summary>
    public static BoardRun? ComparedWith(BoardGroup group, BoardRun run, bool acrossSqlChanges, bool serverNumbers)
    {
        var index = -1;
        for (var i = 0; i < group.Runs.Count; i++)
            if (ReferenceEquals(group.Runs[i], run)) { index = i; break; }
        for (var i = index - 1; i >= 0; i--)
        {
            var candidate = group.Runs[i];
            if (!acrossSqlChanges && candidate.SqlKey != run.SqlKey) return null; // a different query: no arrow
            if (!serverNumbers || candidate.IsDetailed) return candidate;
        }
        return null;
    }

    /// <summary>
    /// The runs that the average of a query includes: all runs, or (if the switch is off) the runs after the last
    /// change to its SQL.
    /// </summary>
    public static IReadOnlyList<BoardRun> Averaged(BoardGroup group, bool acrossSqlChanges)
    {
        if (acrossSqlChanges || group.Runs.Count == 0) return group.Runs;
        var latest = group.Runs[^1].SqlKey;
        var start = group.Runs.Count - 1;
        while (start > 0 && group.Runs[start - 1].SqlKey == latest) start--;
        return group.Runs.Skip(start).ToList();
    }

    /// <summary>▲ / ▼ if a number changed by more than 10% (and by an important quantity). If not, null.</summary>
    public static bool? Faster(double now, double before, double minimumChange)
    {
        if (before <= 0 || Math.Abs(now - before) < minimumChange || Math.Abs(now - before) / before <= 0.1) return null;
        return now < before;
    }
}
