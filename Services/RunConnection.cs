using System.Data;
using LeanSQL.Services.Plans;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>
/// The connection of one results panel. It stays open between runs, the same as in SSMS. Thus, #temp tables and SET options
/// stay. If it closes (an error, a server that stopped), the next run opens a new one.
/// </summary>
public sealed class RunConnection : IDisposable
{
    private readonly OpenTransactions _transactions = new();
    private SqlConnection? _conn;

    public RunConnection(ServerSession session, string database)
    {
        Session = session;
        Database = database;
    }

    public ServerSession Session { get; }

    /// <summary>The database of the next run. It follows the USE statements of the scripts.</summary>
    public string Database { get; private set; }

    /// <summary>A transaction was open after the last run. If the connection closes, the server rolls it back.</summary>
    public bool HasOpenTransaction => _transactions.Count > 0;

    /// <summary>
    /// Runs a script on a background thread, in <paramref name="database"/> if given. SQL errors of the script are in the
    /// result. If the connection does not open, or for an unexpected failure, the method throws an exception. Then the
    /// connection closes, because its state is unknown.
    /// </summary>
    public async Task<QueryRunResult> RunAsync(string script, int lineOffset, string? database, RunMode mode, int maxRows,
        IProgress<ResultSet> onResultSet, IProgress<string> onMessage, CancellationToken ct)
    {
        try
        {
            if (database != null) await UseDatabaseAsync(database, ct);
            var conn = await OpenAsync(ct);
            var result = await Task.Run(() => QueryRunner.Run(conn, script, lineOffset, maxRows, onResultSet, onMessage, ct, mode));

            await Task.Run(() => CountTransactions(conn, script));
            if (conn.State == ConnectionState.Open) Database = conn.Database; // gets the changes of USE statements
            else Close();                                                     // connect again cleanly on the next run
            SqlCatalog.ForgetIfChanged(Session, script);                      // new or dropped tables show in autocomplete
            return result;
        }
        catch
        {
            Close();
            throw;
        }
    }

    private void CountTransactions(SqlConnection conn, string script)
    {
        if (conn.State != ConnectionState.Open || !_transactions.MustCheck(script)) return;
        try
        {
            using var command = new SqlCommand("SELECT @@TRANCOUNT", conn) { CommandTimeout = 2 };
            _transactions.Count = (int)command.ExecuteScalar();
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            _transactions.Count = 0; // a problem here must not change the result of the run
        }
    }

    /// <summary>
    /// The only location that sets the database before a run. If there is no open connection, only the name changes, and the
    /// next connection opens in that database. An open connection changes the database (and keeps its #temp tables). If the
    /// server does not permit that (Azure SQL Database), the connection closes, and the next one opens in the new database.
    /// </summary>
    public async Task UseDatabaseAsync(string database, CancellationToken ct)
    {
        if (_conn is { State: ConnectionState.Open } conn && !string.Equals(conn.Database, database, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Task.Run(() => conn.ChangeDatabase(database), ct);
            }
            catch (SqlException ex) when (ServerSession.CannotSwitchDatabase(ex))
            {
                Close();
            }
        }
        Database = database;
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        if (_conn is { State: ConnectionState.Open }) return _conn;
        Close();
        var conn = Session.CreateTabConnection(Database);
        try
        {
            await conn.OpenAsync(ct);
            ct.ThrowIfCancellationRequested(); // the tab can close while the connection opens. Then nothing would close it.
        }
        catch
        {
            conn.Dispose();
            throw;
        }
        _conn = conn;
        return conn;
    }

    /// <summary>The next run opens a new connection, in the same database.</summary>
    private void Close()
    {
        _conn?.Dispose();
        _conn = null;
        _transactions.Reset();
    }

    /// <summary>
    /// The tab closes. During a run, the connection closes only after the server rolled back, and that can take minutes. Thus, this occurs
    /// in the background. If the app ends before that, Windows closes the connection.
    /// </summary>
    public void Dispose()
    {
        if (_conn is { } conn) _ = Task.Run(conn.Dispose);
        _conn = null;
        _transactions.Reset();
    }
}
