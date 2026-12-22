using LeanSQL.Explorer;
using LeanSQL.Models;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>"Show in Servers view": finds the node of a table, and opens each level of the tree on the way.</summary>
public class ExplorerPathTests
{
    private static readonly ServerSession S = new(new ConnectionProfile { Server = "sqlserver01" }, null);

    private static ExplorerNode Node(NodeKind kind, string name, params ExplorerNode[] children) =>
        new(kind, name, S, _ => Task.FromResult<IEnumerable<ExplorerNode>>(children));

    private static ExplorerNode Server()
    {
        var result = ExplorerBuilder.TableNode(S, "SalesDb", "dbo", "Result");
        var salesDb = Node(NodeKind.Database, "SalesDb", Node(NodeKind.Folder, ExplorerPath.Tables, result));
        var job = ExplorerBuilder.TableNode(S, "msdb", "dbo", "sysjobs");
        var msdb = Node(NodeKind.Database, "msdb", Node(NodeKind.Folder, ExplorerPath.Tables, job));
        var databases = Node(NodeKind.Folder, ExplorerPath.Databases, Node(NodeKind.Folder, ExplorerPath.SystemDatabases, msdb), salesDb);
        return Node(NodeKind.Server, "sqlserver01", databases);
    }

    [Fact]
    public async Task FindsTheTable_OpeningEachLevel()
    {
        var path = await ExplorerPath.FindTableAsync(Server(), "salesdb", "DBO", "result");
        Assert.NotNull(path);
        Assert.Equal(new[] { "sqlserver01", "Databases", "SalesDb", "Tables", "dbo.Result" }, path!.Select(n => n.Name));
        Assert.All(path.Take(4), n => Assert.True(n.IsExpanded));
    }

    [Fact]
    public async Task FindsATableInASystemDatabase()
    {
        var path = await ExplorerPath.FindTableAsync(Server(), "msdb", "dbo", "sysjobs");
        Assert.Equal(new[] { "sqlserver01", "Databases", "System databases", "msdb", "Tables", "dbo.sysjobs" }, path!.Select(n => n.Name));
    }

    [Fact]
    public async Task MissingTableOrDatabase_IsNull()
    {
        Assert.Null(await ExplorerPath.FindTableAsync(Server(), "SalesDb", "dbo", "OldOrders"));
        Assert.Null(await ExplorerPath.FindTableAsync(Server(), "Gone", "dbo", "Result"));
    }
}
