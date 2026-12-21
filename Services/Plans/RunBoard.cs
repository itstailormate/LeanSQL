namespace LeanSQL.Services.Plans;

/// <summary>One Performance Analyzer run on the board.</summary>
public sealed class BoardRun
{
    public required int QueryId { get; init; }
    public required string QueryName { get; init; }

    /// <summary>1, 2, 3 … per query.</summary>
    public required int Number { get; init; }

    public required string Sql { get; init; }

    /// <summary><see cref="Sql"/> with whitespace squashed: computed once, compared often (every cell of every redraw).</summary>
    public required string SqlKey { get; init; }

    /// <summary>The SQL differs from the query's previous run on the board.</summary>
    public required bool SqlChanged { get; init; }

    public required ClientStatistics Stats { get; init; }

    /// <summary>STATISTICS IO / TIME (Detailed runs only).</summary>
    public IoStatistics? Io { get; init; }

    public RunMode Mode => Stats.Mode;
    public bool IsDetailed => Io != null;

    /// <summary>Total logical reads over all tables (Detailed runs only).</summary>
    public long? LogicalReads => Io?.Tables.Sum(t => t.LogicalReads + t.LobLogicalReads);
}

/// <summary>A query's runs on the board, as the Client statistics tab shows them (oldest → newest).</summary>
public sealed record BoardGroup(int QueryId, string Name, bool IsCurrent, bool IsClosed, IReadOnlyList<BoardRun> Runs);

/// <summary>
/// The Client statistics board: Performance Analyzer runs from every tab, for the session (not saved). Each tab
/// is a "query", its runs numbered from 1. Holds the last <see cref="Capacity"/> runs; the oldest go first.
/// </summary>
public static class RunBoard
{
    public const int Capacity = 20;

    private static readonly List<BoardRun> Runs = new();
    private static readonly HashSet<int> Closed = new();
    private static readonly Dictionary<int, int> LastNumber = new(); // numbering survives runs falling off the board
    private static readonly object Gate = new();
    private static int _nextQueryId;

    /// <summary>A run was added or removed, a query closed, or the board was reset (raised on the caller's thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>An id for a new query (a results panel); its runs are grouped under it.</summary>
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

    /// <summary>The query's tab closed: its runs stay, labelled "(closed)".</summary>
    public static void QueryClosed(int queryId)
    {
        lock (Gate)
        {
            // Only queries with runs on the board need remembering; Reset forgets them.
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

    /// <summary>The board by query: the current query first, then the others by their latest run.</summary>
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

    /// <summary>Same SQL, ignoring whitespace differences (re-indenting isn't an edit).</summary>
    public static bool SameSql(string a, string b) => Squash(a) == Squash(b);

    internal static string Squash(string sql) => string.Join(" ", sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// The board's comparison rules, pure: which earlier run a run is compared with (for ▲ / ▼), and which runs a
/// query's average covers. <paramref name="acrossSqlChanges"/> is the Settings switch "Compare runs across SQL changes".
/// </summary>
public static class BoardRules
{
    /// <summary>The run this one is compared with: the query's previous run (the previous Detailed one for server numbers).</summary>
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

    /// <summary>The runs a query's average covers: all of them, or (switch off) those since its SQL last changed.</summary>
    public static IReadOnlyList<BoardRun> Averaged(BoardGroup group, bool acrossSqlChanges)
    {
        if (acrossSqlChanges || group.Runs.Count == 0) return group.Runs;
        var latest = group.Runs[^1].SqlKey;
        var start = group.Runs.Count - 1;
        while (start > 0 && group.Runs[start - 1].SqlKey == latest) start--;
        return group.Runs.Skip(start).ToList();
    }

    /// <summary>▲ / ▼ when a number moved by more than 10% (and by a meaningful amount); null otherwise.</summary>
    public static bool? Faster(double now, double before, double minimumChange)
    {
        if (before <= 0 || Math.Abs(now - before) < minimumChange || Math.Abs(now - before) / before <= 0.1) return null;
        return now < before;
    }
}
