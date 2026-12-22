using LeanSQL.Explorer;
using LeanSQL.Models;
using LeanSQL.Services;
using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>If you drop a table or column on the query editor, the editor inserts its name, quoted for SQL.</summary>
public class EditorDropTests
{
    private static readonly ServerSession Session = new(new ConnectionProfile { Server = "sqlserver01" }, null);

    [Fact]
    public void Table_IsSchemaQualified_AndQuoted() =>
        Assert.Equal("[dbo].[Odd]]Name]", EditorDrop.TextFor(ExplorerBuilder.TableNode(Session, "SalesDb", "dbo", "Odd]Name")));

    [Fact]
    public void Column_IsItsQuotedName() =>
        Assert.Equal("[Order Date]", EditorDrop.TextFor(new ExplorerNode(NodeKind.Column, "Order Date", Session) { Database = "SalesDb" }));

    [Fact]
    public void OtherNodes_InsertNothing() =>
        Assert.Null(EditorDrop.TextFor(new ExplorerNode(NodeKind.Database, "SalesDb", Session) { Database = "SalesDb" }));
}
