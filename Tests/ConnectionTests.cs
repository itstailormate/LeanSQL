using LeanSQL.Models;
using LeanSQL.Services;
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

    // ───────────────────────────── the open connection has other options ─────────────────────────────

    private static ConnectionProfile Safe(Action<ConnectionProfile>? change = null)
    {
        var p = P("db1", AuthKind.SqlLogin, "reader");
        change?.Invoke(p);
        return p;
    }

    private static string? Differences(Action<ConnectionProfile> change, string? password = "abc") =>
        new ServerSession(Safe(), "abc").DifferencesFrom(Safe(change), password);

    [Fact]
    public void The_open_connection_is_used_again_if_nothing_differs() => Assert.Null(Differences(_ => { }));

    /// <summary>These values do not make the connection less safe. The app can change them in a favourite while the server is open.</summary>
    [Fact]
    public void Name_database_and_packet_size_do_not_count() =>
        Assert.Null(Differences(p => { p.Name = "Sales"; p.Database = "SalesDb"; p.PacketSize = 16_384; }));

    [Fact]
    public void Each_different_safety_option_is_named()
    {
        Assert.Equal("Encryption", Differences(p => p.Encryption = EncryptMode.Strict));
        Assert.Equal("Trust server certificate", Differences(p => p.TrustServerCertificate = true));
        Assert.Equal("Always Encrypted", Differences(p => p.AlwaysEncrypted = true));
        Assert.Equal("Password", Differences(_ => { }, "ABC"));
        Assert.Equal("Encryption, Always Encrypted, Password",
            Differences(p => { p.Encryption = EncryptMode.Optional; p.AlwaysEncrypted = true; }, ""));
    }

    /// <summary>Strict always validates the certificate, so the tick has no effect there.</summary>
    [Fact]
    public void Trust_does_not_count_if_both_are_strict()
    {
        var open = new ServerSession(Safe(p => p.Encryption = EncryptMode.Strict), "abc");
        Assert.Null(open.DifferencesFrom(Safe(p => { p.Encryption = EncryptMode.Strict; p.TrustServerCertificate = true; }), "abc"));
    }

    [Fact]
    public void Windows_sign_in_has_no_password_to_compare() =>
        Assert.Null(new ServerSession(P("db1"), null).DifferencesFrom(P("DB1"), null));
}
