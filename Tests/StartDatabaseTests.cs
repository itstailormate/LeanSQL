using LeanSQL.Models;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The database where a new query or an opened file starts. It is never a database name of a different server.</summary>
public class StartDatabaseTests
{
    private static readonly ServerSession Here = new(new ConnectionProfile { Server = "sqlserver01" }, null);
    private static readonly ServerSession Other = new(new ConnectionProfile { Server = "sqlserver02" }, null);

    [Fact]
    public void The_database_of_the_active_tab_is_first() =>
        Assert.Equal("SalesDb", StartDatabase.For(Here, (Here, "SalesDb"), (Here, "Archive")));

    [Fact]
    public void Without_a_tab_the_explorer_gives_the_database() => Assert.Equal("Archive", StartDatabase.For(Here, null, (Here, "Archive")));

    [Fact]
    public void An_empty_visual_query_does_not_count() => Assert.Equal("Archive", StartDatabase.For(Here, (Here, null), (Here, "Archive")));

    [Fact]
    public void A_database_of_a_different_server_does_not_count()
    {
        Assert.Null(StartDatabase.For(Here, null, (Other, "SalesDb")));
        Assert.Null(StartDatabase.For(Here, (Here, null), (Other, "SalesDb")));
        Assert.Null(StartDatabase.For(Here, (Other, "SalesDb"), null));
    }

    [Fact]
    public void Without_a_tab_and_a_selection_the_login_decides()
    {
        Assert.Null(StartDatabase.For(Here, null, null));
        Assert.Null(StartDatabase.For(Here, null, (Here, null))); // the server itself is selected
    }
}
