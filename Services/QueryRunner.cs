using System.Data;
using System.Diagnostics;
using LeanSQL.Services.Plans;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

public sealed class QueryRunResult
{
    public List<ResultSet> ResultSets { get; } = new();
    public List<MessageLine> Messages { get; } = new();
    public bool HadErrors { get; set; }
    public bool Cancelled { get; set; }

    /// <summary>The number of results after the first <see cref="RunMessages.MaxResultSets"/>. They are not in <see cref="ResultSets"/>.</summary>
    public int DroppedResults { get; set; }

    /// <summary>The data that the Performance Analyzer found (plans, reads and time, client statistics). Null for a plain run.</summary>
    public RunAnalysis? Analysis { get; set; }

    /// <summary>The run did not get to the server (for example, the connection did not open).</summary>
    public static QueryRunResult Failed(string message)
    {
        var r = new QueryRunResult { HadErrors = true };
        r.Messages.Add(new MessageLine(message, true));
        return r;
    }

    public static QueryRunResult CancelledBeforeStart()
    {
        var r = new QueryRunResult { Cancelled = true };
        r.Messages.Add(new MessageLine(QueryRunner.CancelledText, true));
        return r;
    }
}

/// <summary>
/// Runs a script one batch at a time on an open connection. While it reads, it changes the rows to display
/// strings. It keeps only the first <c>maxRows</c> rows of each result set.
/// Run it on a background thread.
/// </summary>
public static class QueryRunner
{
    public const string CancelledText = "Query was cancelled by user.";

    /// <param name="onResultSet">The method calls this for each result set when the columns are known, before the rows come.</param>
    /// <param name="onMessage">The method calls this for each text of PRINT and RAISERROR, when it comes.</param>
    public static QueryRunResult Run(SqlConnection conn, string script, int lineOffset, int maxRows,
        IProgress<ResultSet> onResultSet, IProgress<string> onMessage, CancellationToken ct, RunMode mode = RunMode.Normal) =>
        new ScriptRun(conn, lineOffset, maxRows, onResultSet, onMessage, ct).Run(script, mode);

    /// <summary>One run. SQL Server can send an error at each moment, thus the run knows its batch and the result that it reads.</summary>
    private sealed class ScriptRun(SqlConnection conn, int lineOffset, int maxRows, IProgress<ResultSet> onResultSet,
        IProgress<string> onMessage, CancellationToken ct)
    {
        private readonly QueryRunResult _result = new();
        private SqlBatch? _batch;    // null before the script and after it
        private ResultSet? _reading; // the result whose rows come in now
        private bool _notAllRan;     // the connection closed before the last batch

        public QueryRunResult Run(string script, RunMode mode)
        {
            var sw = Stopwatch.StartNew();
            conn.InfoMessage += OnInfo;
            try
            {
                // The SET options and client statistics of the Performance Analyzer around the script. Dispose switches them off.
                using var analyzer = AnalyzerSession.Start(conn, mode, _result);
                var scriptTime = Stopwatch.StartNew(); // only the script, not the SETs around it
                if (analyzer.MayRun)
                {
                    // Most errors do not stop a batch. With this option they come as messages. An exception would stop the read, and
                    // the later results would be lost. The analyzer needs the exceptions, thus only the script has the option.
                    conn.FireInfoMessageEventOnUserErrors = true;
                    try { RunBatches(script, analyzer); }
                    finally
                    {
                        conn.FireInfoMessageEventOnUserErrors = false;
                        _batch = null;
                    }
                }
                analyzer.Finish(scriptTime.Elapsed);
            }
            finally
            {
                conn.InfoMessage -= OnInfo;
            }
            sw.Stop();

            if (_result.DroppedResults > 0) _result.Messages.Add(RunMessages.MoreResults(_result.ResultSets.Count + _result.DroppedResults));
            if (conn.State != ConnectionState.Open)
            {
                _result.HadErrors = true;
                _result.Messages.Add(RunMessages.ConnectionClosed(_notAllRan));
            }
            _result.Messages.Add(new MessageLine(
                _result.Cancelled ? CancelledText : $"Completion time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}   (elapsed {PlanFormat.Clock(sw.Elapsed)})",
                _result.Cancelled));
            return _result;
        }

        private void OnInfo(object? sender, SqlInfoMessageEventArgs e) => AddAll(e.Errors);

        private void AddAll(SqlErrorCollection errors)
        {
            foreach (SqlError err in errors)
            {
                if (err.Class <= 10)
                {
                    _result.Messages.Add(new MessageLine(err.Message, false));
                    if (RunMessages.IsFromScript(err.Number)) onMessage.Report(err.Message);
                    continue;
                }
                if (ct.IsCancellationRequested) continue; // the driver reports the cancel as an error
                _result.HadErrors = true;
                _reading?.MarkPartial();
                _result.Messages.Add(RunMessages.Error(
                    err.Number, err.Class, err.State, err.Procedure, err.LineNumber, err.Message, _batch, lineOffset));
            }
        }

        private void RunBatches(string script, AnalyzerSession analyzer)
        {
            foreach (var batch in BatchSplitter.Split(script))
            {
                if (batch.Repeat == 0) _result.Messages.Add(RunMessages.Skipped(batch, lineOffset));
                for (var n = 0; n < batch.Repeat; n++) // "GO n" means that the batch occurs n times
                {
                    if (ct.IsCancellationRequested) _result.Cancelled = true;
                    if (_result.Cancelled) return;
                    if (conn.State != ConnectionState.Open)
                    {
                        _notAllRan = true;
                        return;
                    }
                    _batch = batch;
                    RunBatch(batch, analyzer);
                }
            }
        }

        private void RunBatch(SqlBatch batch, AnalyzerSession analyzer)
        {
            using var cmd = new SqlCommand(batch.Text, conn) { CommandTimeout = 0 };
            cmd.StatementCompleted += (_, e) => analyzer.AddRowCount(e.RecordCount);

            using var reg = ct.Register(() => { try { cmd.Cancel(); } catch { /* best effort */ } });
            var sources = new List<ResultSource>(); // one for each result of this batch that goes to a grid
            var results = 0;                        // of this batch, also those that do not show
            try
            {
                using var reader = analyzer.WaitForServer(() => cmd.ExecuteReader());
                do
                {
                    if (reader.FieldCount == 0) continue;
                    if (analyzer.TryTakePlan(reader)) continue; // a plan result set: it goes to the plan tab, not to a grid

                    var source = new ResultSource(batch.Text, results++, conn.Database);
                    if (RunMessages.ShowsNext(_result.ResultSets.Count))
                    {
                        sources.Add(source);
                        ReadResult(reader, source);
                    }
                    else
                    {
                        while (reader.Read()) { /* the statements after this one must still run */ }
                        _result.DroppedResults++;
                    }
                }
                while (analyzer.WaitForServer(() => reader.NextResult()));

                // A cancel does not always give an exception. Then the last result can have only a part of its rows.
                if (ct.IsCancellationRequested) _result.Cancelled = true;
                else foreach (var source in sources) source.Total = results;
            }
            catch (SqlException ex)
            {
                // The severe errors (level 17 and more) and a lost connection.
                if (ct.IsCancellationRequested) _result.Cancelled = true;
                else AddAll(ex.Errors);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                _result.Cancelled = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
            {
                // Usually the connection stopped during a batch. The caller connects again on the next run.
                _result.HadErrors = true;
                _result.Messages.Add(new MessageLine(ex.Message, true));
            }
            finally
            {
                // Only after an exception: the result keeps the rows that it has.
                _reading?.MarkPartial();
                _reading?.Complete();
                _reading = null;
            }
        }

        private void ReadResult(SqlDataReader reader, ResultSource source)
        {
            var columns = new string[reader.FieldCount];
            for (var i = 0; i < columns.Length; i++)
            {
                var name = reader.GetName(i);
                columns[i] = string.IsNullOrEmpty(name) ? ResultSet.NoColumnName : name;
            }

            var rs = new ResultSet { Columns = columns, Source = source };
            _reading = rs;
            _result.ResultSets.Add(rs);
            onResultSet.Report(rs);
            var pools = columns.Select(_ => new StringPool()).ToArray();
            var format = columns.Select((_, i) => ValueFormat.For(reader, i)).ToArray(); // typed reads, selected one time

            while (reader.Read())
            {
                // Rows in memory share values that occur again. Rows after the limit go to the disk and do not share values.
                var inMemory = rs.KeptRows < maxRows;
                var row = new string?[columns.Length];
                for (var i = 0; i < row.Length; i++)
                    row[i] = inMemory ? pools[i].Share(format[i](reader, i)) : format[i](reader, i);
                rs.Add(row, maxRows);
            }
            if (ct.IsCancellationRequested) rs.MarkPartial();
            rs.Complete();
            _reading = null;

            var number = _result.ResultSets.Count;
            if (rs.OverflowFailed)
            {
                _result.HadErrors = true;
                _result.Messages.Add(RunMessages.NotAllSaved(number, maxRows));
            }
            else if (rs.Truncated)
            {
                _result.Messages.Add(new MessageLine(
                    $"Result set {number}: {rs.TotalRows:N0} rows. The grid shows the first {maxRows:N0} (change this in Settings); " +
                    "Export CSV includes all of them.", false));
            }
        }
    }
}
