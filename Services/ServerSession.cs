using System.Collections.ObjectModel;
using LeanSQL.Models;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>A server the user is connected to. Hands out pooled connections per database.</summary>
public sealed class ServerSession
{
    private readonly string? _password;
    private readonly Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>>? _entraToken;

    public ConnectionProfile Profile { get; }
    public string ProductLabel { get; private set; } = "";
    public string DefaultDatabase { get; private set; } = "master";
    public ObservableCollection<string> DatabaseNames { get; } = new();

    public ServerSession(ConnectionProfile profile, string? password)
    {
        Profile = profile;
        _password = password;
        // One callback per session: SqlClient pools connections per callback instance.
        if (profile.Auth == AuthKind.EntraMfa) _entraToken = EntraAuth.CreateTokenCallback(profile.UserName);
    }

    public string Server => Profile.Server;

    public string UserLabel => Profile.Auth switch
    {
        AuthKind.Windows => $"{Environment.UserDomainName}\\{Environment.UserName}",
        _ when !string.IsNullOrWhiteSpace(Profile.UserName) => Profile.UserName,
        _ => "Entra account"
    };

    /// <summary>
    /// SQL Server error 40508: Azure SQL Database doesn't allow USE (or SqlConnection.ChangeDatabase) to switch databases.
    /// A connection for another database has to be opened with that database instead.
    /// </summary>
    public static bool CannotSwitchDatabase(SqlException ex) => ex.Number == 40508;

    public SqlConnection CreateConnection(string? database = null)
    {
        var conn = new SqlConnection(Profile.BuildConnectionString(_password, database));
        if (_entraToken != null) conn.AccessTokenCallback = _entraToken;
        return conn;
    }

    /// <summary>Opens a first connection (this is where Entra sign-in happens) and loads the database list.</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await using (var conn = CreateConnection())
        {
            await conn.OpenAsync(ct);
            DefaultDatabase = conn.Database;

            await using var cmd = new SqlCommand("SELECT CAST(SERVERPROPERTY('EngineEdition') AS int);", conn);
            var edition = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            ProductLabel = DescribeProduct(conn.ServerVersion, edition);
        }

        await RefreshDatabasesAsync();
    }

    public async Task RefreshDatabasesAsync()
    {
        try { SetDatabases(await Metadata.GetDatabasesAsync(this)); }
        catch (SqlException) { SetDatabases(new[] { new Metadata.DatabaseInfo(DefaultDatabase, false, "ONLINE") }); }
    }

    /// <summary>
    /// Updates the database list in place (adds new, removes dropped), so a database picked
    /// in the toolbar stays selected. The explorer calls this whenever it lists databases.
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
