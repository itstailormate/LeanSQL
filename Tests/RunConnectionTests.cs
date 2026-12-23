using LeanSQL.Models;
using LeanSQL.Services;
using Microsoft.Data.SqlClient;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The connection of a results panel, without a server: the database of the next run.</summary>
public class RunConnectionTests
{
    private static RunConnection Connection() =>
        new(new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null), "Shop");

    [Fact]
    public async Task Without_an_open_connection_only_the_name_of_the_database_changes()
    {
        using var connection = Connection();
        Assert.Equal("Shop", connection.Database);
        await connection.UseDatabaseAsync("Sales", CancellationToken.None);
        Assert.Equal("Sales", connection.Database);
    }

    /// <summary>The pool would keep the open transaction and the #temp tables of a closed tab.</summary>
    [Fact]
    public void The_connection_of_a_tab_is_not_from_the_pool()
    {
        var session = new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null);
        using var tab = session.CreateTabConnection("Shop");
        using var app = session.CreateConnection("Shop");
        Assert.False(new SqlConnectionStringBuilder(tab.ConnectionString).Pooling);
        Assert.True(new SqlConnectionStringBuilder(app.ConnectionString).Pooling);
    }

    [Fact]
    public void Dispose_can_occur_again()
    {
        var connection = Connection();
        connection.Dispose();
        connection.Dispose();
        Assert.Equal("Shop", connection.Database);
    }
}
