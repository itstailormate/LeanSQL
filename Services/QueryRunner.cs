using System.Data;
using System.Diagnostics;
using System.Globalization;
using LeanSQL.Services.Plans;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

public sealed record MessageLine(string Text, bool IsError);

public sealed class QueryRunResult
{
    public List<ResultSet> ResultSets { get; } = new();
    public List<MessageLine> Messages { get; } = new();
    public bool HadErrors { get; set; }
    public bool Cancelled { get; set; }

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
    public static QueryRunResult Run(SqlConnection conn, string script, int lineOffset, int maxRows,
        IProgress<ResultSet> onResultSet, CancellationToken ct, RunMode mode = RunMode.Normal)
    {
        var result = new QueryRunResult();
        var sw = Stopwatch.StartNew();

        void OnInfo(object? _, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError err in e.Errors)
                result.Messages.Add(new MessageLine(err.Message, false));
        }

        conn.InfoMessage += OnInfo;
        try
        {
            // The SET options and client statistics of the Performance Analyzer around the script. Dispose switches them off.
            using var analyzer = AnalyzerSession.Start(conn, mode, result);
            var scriptTime = Stopwatch.StartNew(); // only the script, not the SETs around it
            if (analyzer.MayRun)
            {
                // "GO n" means that the batch occurs n times.
                foreach (var batch in BatchSplitter.Split(script).SelectMany(b => Enumerable.Repeat(b, b.Repeat)))
                {
                    if (ct.IsCancellationRequested) result.Cancelled = true;
                    if (result.Cancelled || conn.State != ConnectionState.Open) break;
                    RunBatch(conn, batch, lineOffset, maxRows, result, onResultSet, analyzer, ct);
                }
            }
            analyzer.Finish(scriptTime.Elapsed, result);
        }
        finally
        {
            conn.InfoMessage -= OnInfo;
        }

        sw.Stop();
        result.Messages.Add(new MessageLine(
            result.Cancelled ? CancelledText : $"Completion time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}   (elapsed {sw.Elapsed:hh\\:mm\\:ss\\.fff})",
            result.Cancelled));
        return result;
    }

    private static void RunBatch(SqlConnection conn, SqlBatch batch, int lineOffset, int maxRows,
        QueryRunResult result, IProgress<ResultSet> onResultSet, AnalyzerSession analyzer, CancellationToken ct)
    {
        using var cmd = new SqlCommand(batch.Text, conn) { CommandTimeout = 0 };
        cmd.StatementCompleted += (_, e) =>
            result.Messages.Add(new MessageLine($"({e.RecordCount:N0} row{(e.RecordCount == 1 ? "" : "s")} affected)", false));

        using var reg = ct.Register(() => { try { cmd.Cancel(); } catch { /* best effort */ } });
        var sources = new List<ResultSource>(); // one for each result of this batch that goes to a grid
        ResultSet? current = null; // the finally block completes it. Thus, a read that is cancelled or that fails keeps its rows.
        try
        {
            using var reader = analyzer.WaitForServer(() => cmd.ExecuteReader());
            do
            {
                if (reader.FieldCount == 0) continue;
                if (analyzer.TryTakePlan(reader, result)) continue; // a plan result set: it goes to the plan tab, not to a grid

                var columns = new string[reader.FieldCount];
                for (var i = 0; i < columns.Length; i++)
                {
                    var name = reader.GetName(i);
                    columns[i] = string.IsNullOrEmpty(name) ? ResultSet.NoColumnName : name;
                }

                var source = new ResultSource(batch.Text, sources.Count, conn.Database);
                sources.Add(source);
                var rs = new ResultSet { Columns = columns, Source = source };
                current = rs;
                result.ResultSets.Add(rs);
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
                rs.Complete();
                current = null;

                var number = result.ResultSets.Count;
                if (rs.OverflowFailed)
                {
                    result.HadErrors = true;
                    result.Messages.Add(new MessageLine(
                        $"Result set {number}: rows after the first {maxRows:N0} could not be written to the temp folder, so Export CSV will be incomplete.", true));
                }
                else if (rs.Truncated)
                {
                    result.Messages.Add(new MessageLine(
                        $"Result set {number}: {rs.TotalRows:N0} rows. The grid shows the first {maxRows:N0} (change this in Settings); Export CSV includes all of them.", false));
                }
            }
            while (analyzer.WaitForServer(() => reader.NextResult()));
            foreach (var source in sources) source.Total = sources.Count;
        }
        catch (SqlException) when (ct.IsCancellationRequested)
        {
            result.Cancelled = true;
        }
        catch (SqlException ex)
        {
            foreach (SqlError err in ex.Errors)
            {
                if (err.Class <= 10)
                {
                    result.Messages.Add(new MessageLine(err.Message, false));
                    continue;
                }
                result.HadErrors = true;
                var line = err.LineNumber > 0 ? err.LineNumber + batch.StartLine + lineOffset : 0;
                result.Messages.Add(new MessageLine(
                    $"Msg {err.Number}, Level {err.Class}, State {err.State}, Line {line}\n{err.Message}", true));
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            result.Cancelled = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
        {
            // Usually the connection stopped during a batch. The caller connects again on the next run.
            result.HadErrors = true;
            result.Messages.Add(new MessageLine(ex.Message, true));
        }
        finally
        {
            current?.Complete();
        }
    }
}
