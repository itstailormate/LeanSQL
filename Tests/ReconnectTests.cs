using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Connect again to a server that is already connected: does a new query open, and in which database?</summary>
public class ReconnectTests
{
    [Theory]
    [InlineData("SalesDb")]
    [InlineData(null)] // a different server is active, or a tab without a database
    public void A_different_database_opens_a_new_query(string? active) =>
        Assert.Equal("SalesDb_Test", StartDatabase.AfterReconnect(true, "SalesDb_Test", "SalesDb", hasTab: true, active));

    [Theory]
    [InlineData("SalesDb_Test")]
    [InlineData("salesdb_test")]
    public void A_query_that_is_already_in_the_database_stays(string active) =>
        Assert.Null(StartDatabase.AfterReconnect(true, "SalesDb_Test", "SalesDb", hasTab: true, active));

    [Fact]
    public void A_favourite_without_a_database_opens_nothing_if_there_is_a_tab() =>
        Assert.Null(StartDatabase.AfterReconnect(true, "", "SalesDb", hasTab: true, "SalesDb"));

    [Theory]
    [InlineData("SalesDb_Test", "SalesDb_Test")]
    [InlineData("", "SalesDb")] // the database of the open connection
    [InlineData(" ", "SalesDb")]
    public void A_server_without_a_tab_gets_a_query(string requested, string database) =>
        Assert.Equal(database, StartDatabase.AfterReconnect(true, requested, "SalesDb", hasTab: false, null));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_organizer_and_the_history_open_their_own_tab(bool hasTab) =>
        Assert.Null(StartDatabase.AfterReconnect(false, "SalesDb_Test", "SalesDb", hasTab, null));
}
