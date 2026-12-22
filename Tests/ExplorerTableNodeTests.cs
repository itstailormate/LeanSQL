using LeanSQL.Explorer;
using LeanSQL.Models;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The app can build the table node of the explorer from names only (the Table Organizer does this).</summary>
public class ExplorerTableNodeTests
{
    [Fact]
    public void TableNode_CarriesNames()
    {
        var session = new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null);
        var node = ExplorerBuilder.TableNode(session, "SalesDb", "dbo", "Result");
        Assert.Equal(NodeKind.Table, node.Kind);
        Assert.Equal("SalesDb", node.Database);
        Assert.Equal("dbo", node.Schema);
        Assert.Equal("Result", node.ObjectName);
        Assert.Equal("dbo.Result", node.Name);
        Assert.Equal("[dbo].[Result]", node.QualifiedName);
        Assert.Same(session, node.Session);
    }

    [Fact]
    public async Task EnsureLoaded_WhileLoading_WaitsForTheSameLoad()
    {
        // Show in Servers view opens nodes that can already be in a load (for example, Databases immediately after a connection).
        var session = new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null);
        var gate = new TaskCompletionSource<IEnumerable<ExplorerNode>>();
        var calls = 0;
        var node = new ExplorerNode(NodeKind.Folder, "Databases", session, _ => { calls++; return gate.Task; });

        var first = node.EnsureLoadedAsync();
        var second = node.EnsureLoadedAsync();
        Assert.False(second.IsCompleted);

        gate.SetResult(new[] { new ExplorerNode(NodeKind.Database, "SalesDb", session) });
        await Task.WhenAll(first, second);
        Assert.Equal(1, calls);
        Assert.Equal("SalesDb", node.Children.Single().Name);
    }

    [Fact]
    public async Task Refresh_AfterALoad_LoadsAgain()
    {
        var session = new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null);
        var calls = 0;
        var node = new ExplorerNode(NodeKind.Folder, "Databases", session,
            _ => { calls++; return Task.FromResult<IEnumerable<ExplorerNode>>(new[] { new ExplorerNode(NodeKind.Database, "Db" + calls, session) }); })
        { IsExpanded = true };
        await node.EnsureLoadedAsync();
        await node.RefreshAsync();
        Assert.Equal(2, calls);
        Assert.Equal("Db2", node.Children.Single().Name);
    }

    [Fact]
    public void OfflineDatabase_IsOffline()
    {
        // The app shows database analysis only for online databases.
        var session = new ServerSession(new ConnectionProfile { Server = "sqlserver01" }, null);
        Assert.True(ExplorerBuilder.Database(session, new Metadata.DatabaseInfo("Old", false, "RESTORING")).IsOffline);
        Assert.False(ExplorerBuilder.Database(session, new Metadata.DatabaseInfo("SalesDb", false, "ONLINE")).IsOffline);
    }
}
