using System.Collections;

namespace LeanSQL.Services.Plans;

/// <summary>
/// One run's client statistics. Rows, result sets and times are LeanSQL's own counts (the script alone, not the
/// analyzer's SET statements); round trips, bytes and packets come from SqlClient (<c>RetrieveStatistics</c>).
/// No extra query, no permission. <see cref="ServerWait"/> is the time spent waiting for the server's answers.
/// </summary>
public sealed record ClientStatistics(
    DateTime At,
    RunMode Mode,
    long RowsReturned,
    long ResultSets,
    long RoundTrips,
    long BytesSent,
    long BytesReceived,
    long PacketsReceived,
    TimeSpan Total,
    TimeSpan ServerWait)
{
    /// <summary>Time spent on this side: reading rows off the network and handing them to the grids.</summary>
    public TimeSpan Client => Total > ServerWait ? Total - ServerWait : TimeSpan.Zero;

    /// <summary>The run's own counts plus SqlClient's network counters (missing keys count as 0).</summary>
    public static ClientStatistics From(IDictionary stats, DateTime at, RunMode mode, TimeSpan total, TimeSpan serverWait, QueryRunResult run)
    {
        long Get(string key) => stats.Contains(key) && stats[key] is { } v ? Convert.ToInt64(v) : 0;
        return new ClientStatistics(
            at, mode,
            RowsReturned: run.ResultSets.Sum(r => r.TotalRows),
            ResultSets: run.ResultSets.Count,
            RoundTrips: Get("ServerRoundtrips"),
            BytesSent: Get("BytesSent"),
            BytesReceived: Get("BytesReceived"),
            PacketsReceived: Get("BuffersReceived"),
            Total: total,
            ServerWait: serverWait < total ? serverWait : total);
    }
}
