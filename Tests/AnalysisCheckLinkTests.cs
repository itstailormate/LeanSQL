using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Check this link: the only analysis query that reads table data. It runs only when the user clicks it.</summary>
public class AnalysisCheckLinkTests
{
    private static (DatabasePicture, GuessedLink) Fixture(string childSchema = "shop", string childTable = "Parcel",
        string childColumn = "OrderID", string type = "int")
    {
        var p = new DatabasePicture("srv", "db",
        [
            new AnalysedTable(1, "dbo", "Orders", "Orders", 0, 0, 0, [new AnalysedColumn(1, "ID", type, 4, false, true)]),
            new AnalysedTable(2, childSchema, childTable, childTable, 0, 0, 0,
                [new AnalysedColumn(1, "ParcelId", "int", 4, false, true), new AnalysedColumn(2, childColumn, type, 4, true, false)]),
        ], [], []);
        return (p, new GuessedLink(2, 2, 1, 1, 85, "why"));
    }

    [Fact]
    public void CheckLinkSql_QuotesBrackets()
    {
        var (p, link) = Fixture("we]ird", "Sam ple", "Order]ID");
        var sql = CheckLink.Sql(p, link);
        Assert.Contains("[we]]ird].[Sam ple]", sql);
        Assert.Contains("[Order]]ID]", sql);
        Assert.Contains("[dbo].[Orders]", sql);
    }

    [Fact]
    public void CheckLinkSql_Top1000_NotDistinct()
    {
        var (p, link) = Fixture();
        var sql = CheckLink.Sql(p, link);
        Assert.Contains("TOP (1000)", sql);
        Assert.Contains("IS NOT NULL", sql);
        Assert.DoesNotContain("DISTINCT", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Describe_FormatsThousandsAndPercent()
    {
        var (p, link) = Fixture();
        Assert.Equal("987 of the first 1,000 values found in Orders.ID · 98.7%", CheckLink.Describe(p, link, new CheckLinkResult(1000, 987)));
        Assert.Equal("12 of the first 12 values found in Orders.ID · 100.0%", CheckLink.Describe(p, link, new CheckLinkResult(12, 12)));
    }

    [Fact]
    public void Describe_NoValues()
    {
        var (p, link) = Fixture();
        Assert.Equal("No non-NULL values in Parcel.OrderID", CheckLink.Describe(p, link, new CheckLinkResult(0, 0)));
        Assert.Equal(0, new CheckLinkResult(0, 0).Percent);
    }

    [Fact]
    public void CheckLinkSql_TextColumns_CompareInTheDatabaseCollation()
    {
        var (p, link) = Fixture(type: "varchar");
        Assert.Contains("COLLATE DATABASE_DEFAULT", CheckLink.Sql(p, link));
        var (q, intLink) = Fixture();
        Assert.DoesNotContain("COLLATE", CheckLink.Sql(q, intLink)); // COLLATE on a number causes an error
    }

    [Fact]
    public void CheckLinkSql_NoSubqueryInsideAnAggregate()
    {
        // SQL Server error 130: "Cannot perform an aggregate function on an expression containing an aggregate or a subquery."
        var (p, link) = Fixture();
        var sql = CheckLink.Sql(p, link);
        Assert.DoesNotContain("SUM(", sql);
        Assert.DoesNotContain("EXISTS", sql);
        Assert.Contains("OUTER APPLY (SELECT TOP (1) 1 AS found", sql);
        Assert.Contains("COUNT(hit.found)", sql);
    }
}
