using System.IO;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The effective permissions of the Security tab: the two queries for a database, and the meaning of the fixed roles.</summary>
public class SecurityCatalogTests
{
    /// <summary>
    /// A user in report_users, where report_users is in db_datareader, can read all tables. Thus, the query for the fixed roles must also
    /// follow a role in a role: a CTE that reads itself.
    /// </summary>
    [Theory]
    [InlineData(SecurityCatalog.WrittenPermissionsSql)]
    [InlineData(SecurityCatalog.FixedRolesSql)]
    public void Both_queries_follow_a_role_in_a_role(string sql)
    {
        var tree = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        Assert.Empty(errors);

        var chain = new FindChain();
        tree.Accept(chain);
        Assert.NotNull(chain.Found);
        var itself = new CountTable("chain");
        chain.Found!.QueryExpression.Accept(itself);
        Assert.Equal(1, itself.Count);
    }

    [Fact]
    public void A_fixed_role_shows_where_it_comes_from()
    {
        Assert.Equal(new PermissionRow("(all tables and views)", "SELECT", "GRANT", "db_datareader"),
            Assert.Single(SecurityCatalog.FixedRolePermissions("db_datareader", "db_datareader")));
        Assert.Equal("direct", Assert.Single(SecurityCatalog.FixedRolePermissions("db_owner", "direct")).Via); // the page of db_owner itself
        Assert.Empty(SecurityCatalog.FixedRolePermissions("report_users", "report_users"));
    }

    private sealed class FindChain : TSqlFragmentVisitor
    {
        public CommonTableExpression? Found { get; private set; }
        public override void Visit(CommonTableExpression node) { if (node.ExpressionName.Value == "chain") Found = node; }
    }

    private sealed class CountTable(string name) : TSqlFragmentVisitor
    {
        public int Count { get; private set; }
        public override void Visit(NamedTableReference node) { if (node.SchemaObject.BaseIdentifier.Value == name) Count++; }
    }
}
