using LeanSQL.Models;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>One connection for each server and login: when a new connection is the same as an open connection.</summary>
public class ConnectionTests
{
    private static ConnectionProfile P(string server, AuthKind auth = AuthKind.Windows, string user = "") =>
        new() { Server = server, Auth = auth, UserName = user };

    [Theory]
    [InlineData("SQL-PROD-01", "sql-prod-01")]
    [InlineData("tcp:sql-prod-01,1433", "sql-prod-01")]
    [InlineData(".", "localhost")]
    [InlineData("(local)\\SQLEXPRESS", "localhost\\sqlexpress")]
    public void Same_server_written_differently(string a, string b) => Assert.True(P(a).SameConnectionAs(P(b)));

    [Fact]
    public void Another_login_or_port_is_another_connection()
    {
        Assert.False(P("db1", AuthKind.SqlLogin, "reader").SameConnectionAs(P("db1", AuthKind.SqlLogin, "admin")));
        Assert.False(P("db1").SameConnectionAs(P("db1", AuthKind.SqlLogin, "reader")));
        Assert.False(P("db1,14330").SameConnectionAs(P("db1")));
        Assert.True(P("db1", AuthKind.SqlLogin, "Reader ").SameConnectionAs(P("DB1", AuthKind.SqlLogin, "reader")));
    }
}
