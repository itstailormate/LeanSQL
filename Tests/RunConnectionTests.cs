using LeanSQL.Models;
using LeanSQL.Services;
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

    [Fact]
    public void Dispose_can_occur_again()
    {
        var connection = Connection();
        connection.Dispose();
        connection.Dispose();
        Assert.Equal("Shop", connection.Database);
    }
}
