using System.Collections.ObjectModel;
using LeanSQL.Models;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>A server that the user is connected to. It gives the connections for each database.</summary>
public sealed class ServerSession
{
    private readonly string? _password;
    private readonly Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>>? _entraToken;

    public ConnectionProfile Profile { get; }
    public string ProductLabel { get; private set; } = "";
    public string DefaultDatabase { get; private set; } = "master";

    /// <summary>
    /// A query can read from a different database of the server with a three-part name (SalesDb.dbo.Orders). Azure SQL Database cannot.
    /// </summary>
    public bool ReadsOtherDatabases { get; private set; } = true;
    public ObservableCollection<string> DatabaseNames { get; } = new();

    public ServerSession(ConnectionProfile profile, string? password)
    {
        Profile = profile;
        _password = password;
        // One callback for each session. SqlClient makes a separate connection pool for each callback instance.
        if (profile.Auth == AuthKind.EntraMfa) _entraToken = EntraAuth.CreateTokenCallback(profile.UserName);
    }

    public string Server => Profile.Server;

    /// <summary>
    /// The safety options that are different in <paramref name="wanted"/>, as text for the user ("Encryption, Password"). Null if there are
    /// none. If there are some, the app must not use this session for it: the user would think that the new options are active.
    /// </summary>
    public string? DifferencesFrom(ConnectionProfile wanted, string? password)
    {
        var bothStrict = Profile.Encryption == EncryptMode.Strict && wanted.Encryption == EncryptMode.Strict; // always validates
        var names = new List<string>();
        if (Profile.Encryption != wanted.Encryption) names.Add("Encryption");
        if (Profile.TrustServerCertificate != wanted.TrustServerCertificate && !bothStrict) names.Add("Trust server certificate");
        if (Profile.AlwaysEncrypted != wanted.AlwaysEncrypted) names.Add("Always Encrypted");
        if (wanted.NeedsPassword && (_password ?? "") != (password ?? "")) names.Add("Password");
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    public string UserLabel => Profile.Auth switch
    {
        AuthKind.Windows => $"{Environment.UserDomainName}\\{Environment.UserName}",
        _ when !string.IsNullOrWhiteSpace(Profile.UserName) => Profile.UserName,
        _ => "Entra account"
    };

    /// <summary>
    /// SQL Server error 40508: Azure SQL Database does not let USE (or SqlConnection.ChangeDatabase) change the database.
    /// You must open a connection for a different database with that database.
    /// </summary>
    public static bool CannotSwitchDatabase(SqlException ex) => ex.Number == 40508;

    /// <summary>A pooled connection for the queries of the app itself, which leave nothing open.</summary>
    public SqlConnection CreateConnection(string? database = null) => Create(database, pooled: true);

    /// <summary>
    /// The connection for the scripts of one tab. It is not from the pool. The pool keeps a closed connection for some minutes, together
    /// with an open transaction, its locks and its #temp tables. This one really closes with its tab, and SQL Server rolls back.
    /// </summary>
    public SqlConnection CreateTabConnection(string database) => Create(database, pooled: false);

    private SqlConnection Create(string? database, bool pooled)
    {
        var conn = new SqlConnection(Profile.BuildConnectionString(_password, database, pooled));
        if (_entraToken != null) conn.AccessTokenCallback = _entraToken;
        return conn;
    }

    /// <summary>
    /// Runs one catalog query on a pooled connection, and reads each row with <paramref name="read"/>. The query can use
    /// <paramref name="name"/> as @name.
    /// </summary>
    public async Task<List<T>> QueryAsync<T>(string? database, string sql, Func<SqlDataReader, T> read, string? name = null)
    {
        var list = new List<T>();
        await using var conn = CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        if (name != null) cmd.Parameters.AddWithValue("@name", name);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(read(r));
        return list;
    }

    /// <summary>Opens a first connection (the Entra sign-in occurs here) and loads the list of databases.</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await using (var conn = CreateConnection())
        {
            await conn.OpenAsync(ct);
            DefaultDatabase = conn.Database;

            await using var cmd = new SqlCommand("SELECT CAST(SERVERPROPERTY('EngineEdition') AS int);", conn);
            var edition = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            ProductLabel = DescribeProduct(conn.ServerVersion, edition);
            ReadsOtherDatabases = edition != 5;
        }

        await RefreshDatabasesAsync();
    }

    public async Task RefreshDatabasesAsync()
    {
        try { SetDatabases(await Metadata.GetDatabasesAsync(this)); }
        catch (SqlException) { SetDatabases(new[] { new Metadata.DatabaseInfo(DefaultDatabase, false, "ONLINE") }); }
    }

    /// <summary>
    /// Updates the list of databases in place (adds new databases, removes dropped databases). Thus, the database selected
    /// in the toolbar stays selected. The explorer calls this each time that it shows a list of databases.
    /// </summary>
    public void SetDatabases(IEnumerable<Metadata.DatabaseInfo> databases)
    {
        var online = databases.Where(d => d.State == "ONLINE").Select(d => d.Name).ToList();
        foreach (var gone in DatabaseNames.Except(online).ToList()) DatabaseNames.Remove(gone);
        for (var i = 0; i < online.Count; i++)
            if (!DatabaseNames.Contains(online[i])) DatabaseNames.Insert(Math.Min(i, DatabaseNames.Count), online[i]);
    }

    private string DescribeProduct(string version, int edition)
    {
        var auth = Profile.Auth switch
        {
            AuthKind.Windows => "Windows",
            AuthKind.SqlLogin => "SQL login",
            _ => "Entra"
        };

        string product = edition switch
        {
            5 => "Azure SQL Database",
            8 => "Azure SQL Managed Instance",
            _ => int.TryParse(version.Split('.')[0], out var major)
                ? major switch
                {
                    17 => "SQL Server 2025",
                    16 => "SQL Server 2022",
                    15 => "SQL Server 2019",
                    14 => "SQL Server 2017",
                    13 => "SQL Server 2016",
                    12 => "SQL Server 2014",
                    _ => $"SQL Server {version}"
                }
                : $"SQL Server {version}"
        };

        return $"{product} · {auth}";
    }
}
