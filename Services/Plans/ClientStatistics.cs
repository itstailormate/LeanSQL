using System.Collections;

namespace LeanSQL.Services.Plans;

/// <summary>
/// The client statistics of one run. Rows, result sets and times are the counts of LeanSQL (only the script, not the
/// SET statements of the analyzer). Round trips, bytes and packets come from SqlClient (<c>RetrieveStatistics</c>).
/// There is no additional query and no permission is necessary. <see cref="ServerWait"/> is the time of the wait for
/// the answers of the server.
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
    /// <summary>The time on this side: the app reads rows from the network and gives them to the grids.</summary>
    public TimeSpan Client => Total > ServerWait ? Total - ServerWait : TimeSpan.Zero;

    /// <summary>The counts of the run and the network counters of SqlClient (missing keys count as 0).</summary>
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
