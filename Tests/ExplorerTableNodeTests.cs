using LeanSQL.Explorer;
using LeanSQL.Models;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The nodes of the explorer load one time, and again after a refresh.</summary>
public class ExplorerTableNodeTests
{
    private static readonly ServerSession Session = new(new ConnectionProfile { Server = "sqlserver01" }, null);

    [Fact]
    public async Task EnsureLoaded_WhileLoading_WaitsForTheSameLoad()
    {
        // Show in Servers view opens nodes that can already be in a load (for example, Databases immediately after a connection).
        var gate = new TaskCompletionSource<IEnumerable<ExplorerNode>>();
        var calls = 0;
        var node = new ExplorerNode(NodeKind.Folder, "Databases", Session, _ => { calls++; return gate.Task; });

        var first = node.EnsureLoadedAsync();
        var second = node.EnsureLoadedAsync();
        Assert.False(second.IsCompleted);

        gate.SetResult(new[] { new ExplorerNode(NodeKind.Database, "SalesDb", Session) });
        await Task.WhenAll(first, second);
        Assert.Equal(1, calls);
        Assert.Equal("SalesDb", node.Children.Single().Name);
    }

    [Fact]
    public async Task Refresh_AfterALoad_LoadsAgain()
    {
        var calls = 0;
        var node = new ExplorerNode(NodeKind.Folder, "Databases", Session,
            _ => { calls++; return Task.FromResult<IEnumerable<ExplorerNode>>(new[] { new ExplorerNode(NodeKind.Database, "Db" + calls, Session) }); })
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
        Assert.True(ExplorerBuilder.Database(Session, new Metadata.DatabaseInfo("Old", false, "RESTORING")).IsOffline);
        Assert.False(ExplorerBuilder.Database(Session, new Metadata.DatabaseInfo("SalesDb", false, "ONLINE")).IsOffline);
    }
}
