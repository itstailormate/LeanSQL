using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services.Plans;

/// <summary>
/// All work that the Performance Analyzer does around one run, on the connection of the run. It switches on the SET options
/// (after a check of the SHOWPLAN permission) and switches them off again. It removes the plan result sets from the stream.
/// It also switches the row limit of a preview on and off.
/// It measures the wait time for the server and counts client statistics. <see cref="Finish"/> puts all the data together as
/// the <see cref="RunAnalysis"/> of the run. A plain run gets the same object, but the object only measures time and finds nothing.
/// Thus, the runner does not need to examine if the analyzer is on.
/// </summary>
public sealed class AnalyzerSession : IDisposable
{
    private readonly SqlConnection _conn;
    private readonly RunMode _mode;
    private readonly QueryRunResult _result; // of this run: its Messages, and at the end its Analysis
    private readonly DateTime _started = DateTime.Now;
    private const int MaxPlans = 100;
    private const int InvalidObjectName = 208; // the number of the error
    private readonly List<string> _plans = new();
    private bool _plansCapped;
    private bool _planRowDue; // the next row count can be the row of a plan
    private TimeSpan _serverWait;
    private string[] _off = Array.Empty<string>();
    private bool _finished;

    private AnalyzerSession(SqlConnection conn, RunMode mode, QueryRunResult result)
    {
        _conn = conn;
        _mode = mode;
        _result = result;
    }

    /// <summary>False if the script must not run: an estimated plan or a preview that the method could not switch on.</summary>
    public bool MayRun { get; private set; } = true;

    /// <summary>Switches on the options of the mode. The Messages of the run explain problems (for example, no SHOWPLAN).</summary>
    public static AnalyzerSession Start(SqlConnection conn, RunMode mode, QueryRunResult result)
    {
        var session = new AnalyzerSession(conn, mode, result);
        var (on, off) = mode.SetOptions();
        if (on.Length > 0)
        {
            string? error = null;
            if ((!mode.WantsPlan() || session.CanShowPlan()) && session.TrySet(on, out error)) session._off = off;
            else
            {
                session.NotSwitchedOn(error);
                // An estimated plan never runs the script. A preview never runs without its limit.
                session.MayRun = mode.ShowsStatistics();
            }
        }
        if (mode.ShowsStatistics()) session.StartStatistics(); // after the SETs, so that only the traffic of the script counts
        return session;
    }

    /// <summary>Calls the server (ExecuteReader, NextResult). The time counts as wait time on the server.</summary>
    public T WaitForServer<T>(Func<T> call)
    {
        var waiting = Stopwatch.StartNew();
        try { return call(); }
        finally { _serverWait += waiting.Elapsed; }
    }

    /// <summary>
    /// If the reader is on a plan result set (STATISTICS XML / SHOWPLAN_XML), the method keeps the plan and returns true.
    /// A loop can make one plan for each iteration. The method keeps the first <see cref="MaxPlans"/> plans, and
    /// Messages tells this one time.
    /// </summary>
    public bool TryTakePlan(SqlDataReader reader)
    {
        _planRowDue = ShowPlan.IsPlanResult(reader); // before the read, because the count can come during the read
        if (!_planRowDue) return false;
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            if (_plans.Count < MaxPlans) _plans.Add(reader.GetString(0));
            else if (!_plansCapped)
            {
                _plansCapped = true;
                _result.Messages.Add(new MessageLine($"Only the first {MaxPlans} execution plans are kept (the script ran more statements than that, e.g. in a loop).", false));
            }
        }
        return true;
    }

    /// <summary>
    /// Adds a row count of SQL Server to Messages. The first count after a plan result set, if it is one row, is the count of
    /// the plan. It gets a label.
    /// </summary>
    public void AddRowCount(int rows)
    {
        _result.Messages.Add(new MessageLine(AnalyzerMessages.RowCount(rows, isPlanRow: _planRowDue && rows == 1), false));
        _planRowDue = false;
    }

    /// <summary>
    /// After the script is complete: reads the client statistics and switches off the options. For an analyzer run, it
    /// puts the plans, the reads and time, and the statistics together as <see cref="QueryRunResult.Analysis"/>.
    /// If the run does not get to this point, <see cref="Dispose"/> switches off the options.
    /// </summary>
    public void Finish(TimeSpan total)
    {
        ClientStatistics? stats = null;
        try
        {
            if (_conn.StatisticsEnabled)
                stats = ClientStatistics.From(_conn.RetrieveStatistics(), _started, _mode, total, _serverWait, _result);
            _conn.StatisticsEnabled = false;
        }
        catch (InvalidOperationException) { /* the connection is closed: no statistics */ }
        SwitchOff();

        if (!_mode.WantsPlan()) return;
        if (_mode == RunMode.EstimatedPlan) ExplainTempTables();
        _result.Analysis = new RunAnalysis(
            _plans.SelectMany(ShowPlan.Parse).ToList(),
            _mode == RunMode.Detailed ? AnalyzerMessages.TakeStatistics(_result.Messages) : null,
            stats);
    }

    /// <summary>
    /// An estimated plan runs nothing. Thus, a #temp table that the script creates does not exist when SQL Server
    /// compiles a later statement.
    /// SQL Server gives "Invalid object name '#…'", in its own language. Tell the reason one time.
    /// </summary>
    private void ExplainTempTables()
    {
        if (!_result.Messages.Any(m => m.Error is { Number: InvalidObjectName } e && e.Message.Contains("'#"))) return;
        _result.Messages.Add(new MessageLine(
            "An estimated plan doesn't run the script, so #temp tables it creates don't exist yet when later statements are planned. " +
            "Use Execute with Performance Analyzer to see their plans.", false));
    }

    public void Dispose() => SwitchOff();

    private void SwitchOff()
    {
        if (_finished) return;
        _finished = true;
        // An option that stays on changes the next runs without a message (for example, the row limit of a preview).
        // Thus, if the options do not switch off, close the connection. The next run opens a new connection.
        if (!TrySet(_off, out _)) _conn.Close();
    }

    /// <summary>
    /// Plans need the SHOWPLAN permission. Without it, STATISTICS XML causes the script itself to fail. Thus, the method
    /// examines the permission first (in the current database of the connection). If it cannot examine it, the SET gives the error.
    /// </summary>
    private bool CanShowPlan()
    {
        try
        {
            using var cmd = new SqlCommand("SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'SHOWPLAN');", _conn) { CommandTimeout = 30 };
            // NULL (DBNull) means that SQL Server could not tell. Try, and let the SET tell the problem.
            return cmd.ExecuteScalar() is not int allowed || allowed == 1;
        }
        catch (SqlException)
        {
            return true;
        }
    }

    /// <summary>Runs each SET separately. Stops at the first failure.</summary>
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

    private void NotSwitchedOn(string? error)
    {
        if (_mode == RunMode.Preview)
        {
            if (error != null) _result.Messages.Add(new MessageLine(error, true));
            _result.Messages.Add(new MessageLine("No preview: the row limit (SET ROWCOUNT) could not be set. The query was not run.", true));
            _result.HadErrors = true;
            return;
        }

        var estimated = _mode == RunMode.EstimatedPlan;
        if (error != null) _result.Messages.Add(new MessageLine(error, estimated));
        _result.Messages.Add(new MessageLine(estimated
            ? "No estimated plan: it needs the SHOWPLAN permission in this database. The query was not run."
            : "No execution plan: it needs the SHOWPLAN permission in this database. The query ran without one.", estimated));
        if (estimated) _result.HadErrors = true; // no statement ran: show it as failed
    }

    private void StartStatistics()
    {
        try
        {
            _conn.StatisticsEnabled = true;
            _conn.ResetStatistics();
        }
        catch (InvalidOperationException) { /* not available: the run continues without them */ }
    }
}
