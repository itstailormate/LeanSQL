using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services.Plans;

/// <summary>
/// Everything the Performance Analyzer does around one run, on the run's connection: switches its SET options
/// on (after checking the SHOWPLAN permission) and off again, takes the plan result sets out of the stream,
/// times the waits for the server, counts client statistics, and in <see cref="Finish"/> puts it all together as
/// the run's <see cref="RunAnalysis"/>. A plain run gets the same object, which then only times and finds nothing,
/// so the runner has no "is the analyzer on?" branches.
/// </summary>
public sealed class AnalyzerSession : IDisposable
{
    private readonly SqlConnection _conn;
    private readonly RunMode _mode;
    private readonly DateTime _started = DateTime.Now;
    private const int MaxPlans = 100;
    private readonly List<string> _plans = new();
    private bool _plansCapped;
    private TimeSpan _serverWait;
    private string[] _off = Array.Empty<string>();
    private bool _finished;

    private AnalyzerSession(SqlConnection conn, RunMode mode)
    {
        _conn = conn;
        _mode = mode;
    }

    /// <summary>False when the script must not run: an estimated plan that couldn't be switched on.</summary>
    public bool MayRun { get; private set; } = true;

    /// <summary>Switches the mode's options on; problems (no SHOWPLAN) are explained in the run's Messages.</summary>
    public static AnalyzerSession Start(SqlConnection conn, RunMode mode, QueryRunResult result)
    {
        var session = new AnalyzerSession(conn, mode);
        var (on, off) = Options(mode);
        if (on.Length > 0)
        {
            string? error = null;
            if (session.CanShowPlan() && session.TrySet(on, out error)) session._off = off;
            else
            {
                session.NoPlan(result, error);
                session.MayRun = mode != RunMode.EstimatedPlan; // an estimated plan never runs the script
            }
        }
        if (mode.ShowsStatistics()) session.StartStatistics(); // after the SETs, so only the script's own traffic counts
        return session;
    }

    /// <summary>Calls the server (ExecuteReader, NextResult), counting the time as waiting on the server.</summary>
    public T WaitForServer<T>(Func<T> call)
    {
        var waiting = Stopwatch.StartNew();
        try { return call(); }
        finally { _serverWait += waiting.Elapsed; }
    }

    /// <summary>
    /// If the reader is on a plan result set (STATISTICS XML / SHOWPLAN_XML), keeps the plan and says so.
    /// A loop can produce one per iteration: the first <see cref="MaxPlans"/> are kept, and Messages says so once.
    /// </summary>
    public bool TryTakePlan(SqlDataReader reader, QueryRunResult result)
    {
        if (!ShowPlan.IsPlanResult(reader)) return false;
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            if (_plans.Count < MaxPlans) _plans.Add(reader.GetString(0));
            else if (!_plansCapped)
            {
                _plansCapped = true;
                result.Messages.Add(new MessageLine($"Only the first {MaxPlans} execution plans are kept (the script ran more statements than that, e.g. in a loop).", false));
            }
        }
        return true;
    }

    /// <summary>
    /// Once the script is done: reads the client statistics, switches the options off, and for an analyzer run
    /// puts the plans, reads and time, and statistics together as <see cref="QueryRunResult.Analysis"/>.
    /// <see cref="Dispose"/> does the switching off if the run never gets here.
    /// </summary>
    public void Finish(TimeSpan total, QueryRunResult result)
    {
        ClientStatistics? stats = null;
        try
        {
            if (_conn.StatisticsEnabled)
                stats = ClientStatistics.From(_conn.RetrieveStatistics(), _started, _mode, total, _serverWait, result);
            _conn.StatisticsEnabled = false;
        }
        catch (InvalidOperationException) { /* connection gone: no statistics */ }
        SwitchOff();

        if (!_mode.WantsPlan()) return;
        if (_mode == RunMode.EstimatedPlan) ExplainTempTables(result);
        result.Analysis = new RunAnalysis(
            _plans.SelectMany(ShowPlan.Parse).ToList(),
            _mode == RunMode.Detailed ? IoStatistics.Parse(result.Messages.Select(m => m.Text)) : null,
            stats);
    }

    /// <summary>
    /// An estimated plan runs nothing, so a #temp table the script creates doesn't exist when a later statement
    /// is compiled: SQL Server reports "Invalid object name '#…'". Say why, once.
    /// </summary>
    private static void ExplainTempTables(QueryRunResult result)
    {
        if (!result.Messages.Any(m => m.IsError && m.Text.Contains("Invalid object name '#", StringComparison.OrdinalIgnoreCase))) return;
        result.Messages.Add(new MessageLine(
            "An estimated plan doesn't run the script, so #temp tables it creates don't exist yet when later statements are planned. " +
            "Use Execute with Performance Analyzer to see their plans.", false));
    }

    public void Dispose() => SwitchOff();

    private void SwitchOff()
    {
        if (_finished) return;
        _finished = true;
        TrySet(_off, out _); // failures ignored: the connection may be gone, and the next run starts clean anyway
    }

    /// <summary>The SET statements a mode switches on before the script and off after it.</summary>
    private static (string[] On, string[] Off) Options(RunMode mode) => mode switch
    {
        RunMode.Analyzer => (new[] { "SET STATISTICS XML ON;" }, new[] { "SET STATISTICS XML OFF;" }),
        RunMode.Detailed => (new[] { "SET STATISTICS XML ON;", "SET STATISTICS IO, TIME ON;" },
                             new[] { "SET STATISTICS XML OFF;", "SET STATISTICS IO, TIME OFF;" }),
        // SHOWPLAN_XML must be the only statement in its batch; while it's on, nothing is run.
        RunMode.EstimatedPlan => (new[] { "SET SHOWPLAN_XML ON;" }, new[] { "SET SHOWPLAN_XML OFF;" }),
        _ => (Array.Empty<string>(), Array.Empty<string>())
    };

    /// <summary>
    /// Plans need the SHOWPLAN permission. Without it STATISTICS XML would make the script itself fail, so it's
    /// checked first (in the connection's current database). When it can't be checked, the SET will tell.
    /// </summary>
    private bool CanShowPlan()
    {
        try
        {
            using var cmd = new SqlCommand("SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'SHOWPLAN');", _conn) { CommandTimeout = 30 };
            // NULL (DBNull) means SQL Server couldn't tell: try, and let the SET report what's wrong.
            return cmd.ExecuteScalar() is not int allowed || allowed == 1;
        }
        catch (SqlException)
        {
            return true;
        }
    }

    /// <summary>Runs each SET on its own; stops at the first failure.</summary>
    private bool TrySet(string[] statements, out string? error)
    {
        error = null;
        foreach (var sql in statements)
        {
            try
            {
                if (_conn.State != ConnectionState.Open) return false;
                using var cmd = new SqlCommand(sql, _conn) { CommandTimeout = 30 };
                cmd.ExecuteNonQuery();
            }
            catch (SqlException ex)
            {
                error = ex.Message;
                return false;
            }
        }
        return true;
    }

    private void NoPlan(QueryRunResult result, string? error)
    {
        var estimated = _mode == RunMode.EstimatedPlan;
        if (error != null) result.Messages.Add(new MessageLine(error, estimated));
        result.Messages.Add(new MessageLine(estimated
            ? "No estimated plan: it needs the SHOWPLAN permission in this database. The query was not run."
            : "No execution plan: it needs the SHOWPLAN permission in this database. The query ran without one.", estimated));
        if (estimated) result.HadErrors = true; // nothing ran: show it as failed
    }

    private void StartStatistics()
    {
        try
        {
            _conn.StatisticsEnabled = true;
            _conn.ResetStatistics();
        }
        catch (InvalidOperationException) { /* not available: the run goes on without them */ }
    }
}
