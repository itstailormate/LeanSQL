using LeanSQL.Services;
using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>SmartAssist: the items that it underlines, and (equally important) the items that it never underlines.</summary>
public class SmartAssistTests
{
    private static readonly List<Metadata.ObjectInfo> Objects = new()
    {
        new("dbo", "Parcels"), new("dbo", "Departments")
    };

    private static readonly Dictionary<string, List<Metadata.ColumnInfo>> Columns = new()
    {
        ["Parcels"] = new() { Col("ParcelId"), Col("Barcode"), Col("Received"), Col("Status"), Col("DepartmentId") },
        ["Departments"] = new() { Col("DepartmentId"), Col("Name") }
    };

    private static Metadata.ColumnInfo Col(string name) => new(name, "int", false, false, false);

    private static Task<List<Issue>> Check(string sql, bool unreadable = false) =>
        SmartAssistCheck.CheckAsync(sql, "SalesDb",
            _ => Task.FromResult(unreadable ? null : Objects),
            (_, _, table) => Task.FromResult(Columns.GetValueOrDefault(table) ?? new List<Metadata.ColumnInfo>()),
            new CheckOptions(Syntax: true, Names: true, Ignored: new HashSet<string>()));

    [Fact]
    public async Task Unknown_table_and_column_with_suggestions()
    {
        var issues = await Check("SELECT s.ParcelId, s.Recieved FROM dbo.Parcles s;");
        var table = Assert.Single(issues, i => i.Kind == IssueKind.UnknownObject);
        Assert.Equal("dbo.Parcels", table.Suggestion);
        Assert.DoesNotContain(issues, i => i.Kind == IssueKind.UnknownColumn); // the table is unknown, so the app cannot check its columns

        issues = await Check("SELECT s.ParcelId, s.Recieved FROM dbo.Parcels s;");
        var column = Assert.Single(issues);
        Assert.Equal(IssueKind.UnknownColumn, column.Kind);
        Assert.Equal("Received", column.Suggestion);
        Assert.Equal("Recieved", "SELECT s.ParcelId, s.Recieved FROM dbo.Parcels s;".Substring(column.Offset, column.Length));
    }

    [Fact]
    public async Task Syntax_errors_are_yellow()
    {
        var issues = await Check("SELECT * FROM dbo.Parcels WHERE Status = 'x' AND");
        Assert.Contains(issues, i => i.Kind == IssueKind.Syntax);
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT x.a, x.nothing FROM x;")]                         // CTE
    [InlineData("SELECT * FROM #temp t WHERE t.anything = 1;")]                                      // temp table
    [InlineData("CREATE TABLE dbo.NewOne (a int); SELECT a FROM dbo.NewOne;")]                       // created in the script
    [InlineData("SELECT name FROM sys.objects;")]                                                    // system views
    [InlineData("SELECT DATEADD(day, 1, Received) AS Later FROM dbo.Parcels ORDER BY Later;")]       // datepart, select alias
    [InlineData("SELECT DATEDIFF(day, Received, Received), DATEDIFF_BIG(ms, Received, Received), DATENAME(month, Received), DATEPART(year, Received), " +
                "DATETRUNC(hour, Received), DATE_BUCKET(week, 1, Received) FROM dbo.Parcels;")]
    [InlineData("SELECT d.Name FROM dbo.Departments d WHERE EXISTS (SELECT 1 FROM dbo.Parcels s WHERE s.DepartmentId = d.DepartmentId);")]
    [InlineData("SELECT q.x FROM (SELECT 1 AS x) q;")]                                               // subselect
    [InlineData("SELECT * FROM otherserver.db.dbo.Whatever;")]                                       // linked server
    [InlineData("UPDATE s SET Status = 1 FROM dbo.Parcels s;")]                                      // the target is an alias
    [InlineData("DELETE s FROM dbo.Parcels s JOIN dbo.Departments d ON d.DepartmentId = s.DepartmentId;")]
    [InlineData("DELETE FROM s FROM (dbo.Parcels s JOIN dbo.Departments d ON d.DepartmentId = s.DepartmentId);")]
    [InlineData("UPDATE q SET Status = 1 FROM (SELECT TOP 5 * FROM dbo.Parcels) q;")]
    [InlineData("UPDATE dbo.Departments SET Name = (SELECT MAX(Barcode) FROM dbo.Parcels WHERE Name = 'x');")] // a column of the target
    [InlineData("MERGE dbo.Departments d USING dbo.Parcels s ON 1 = 1 WHEN MATCHED THEN UPDATE SET Name = (SELECT MAX(Barcode) FROM dbo.Parcels WHERE Name = 'x');")]
    [InlineData("CREATE TRIGGER dbo.T ON dbo.Parcels AFTER UPDATE AS SELECT i.ParcelId FROM inserted i JOIN deleted d ON d.ParcelId = i.ParcelId;")]
    [InlineData("CREATE OR ALTER TRIGGER dbo.T ON dbo.Parcels AFTER UPDATE AS SELECT Anything FROM inserted;")]
    [InlineData("CREATE VIEW dbo.NewView AS SELECT ParcelId FROM dbo.Parcels;\nGO\nSELECT ParcelId FROM dbo.NewView;")]
    [InlineData("CREATE OR ALTER VIEW dbo.NewView AS SELECT ParcelId FROM dbo.Parcels;\nGO\nSELECT ParcelId FROM dbo.NewView;")]
    [InlineData("CREATE SYNONYM dbo.NewName FOR dbo.Parcels;\nSELECT * FROM dbo.NewName;")]
    public async Task Never_flagged(string sql) => Assert.Empty(await Check(sql));

    [Theory]
    [InlineData("UPDATE dbo.Parcles SET Status = 1;", "Parcles")]
    [InlineData("UPDATE Parcles SET Status = 1 FROM dbo.Parcels s;", "Parcles")] // not an alias
    [InlineData("DELETE dbo.s FROM dbo.Parcels s;", "s")]                          // an alias has no schema
    [InlineData("SELECT * FROM inserted;", "inserted")]                            // not in a trigger
    public async Task A_wrong_target_is_flagged(string sql, string name) => Assert.Equal(name, Assert.Single(await Check(sql)).Name);

    [Fact]
    public async Task Nothing_is_flagged_when_the_catalog_cant_be_read() =>
        Assert.Empty(await Check("SELECT * FROM dbo.Parcles;", unreadable: true));

    [Fact]
    public async Task Ignored_names_stay_quiet()
    {
        var issues = await SmartAssistCheck.CheckAsync("SELECT * FROM dbo.Parcles;", "SalesDb",
            _ => Task.FromResult<List<Metadata.ObjectInfo>?>(Objects), (_, _, _) => Task.FromResult(new List<Metadata.ColumnInfo>()),
            new CheckOptions(true, true, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "parcles" }));
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.Orders (Id int)")]
    [InlineData("create or alter view dbo.v as select 1 as x")]
    [InlineData("DROP TABLE IF EXISTS dbo.Old")]
    [InlineData("ALTER FUNCTION dbo.F (@Id int) RETURNS TABLE AS RETURN SELECT 1 AS A")]
    [InlineData("ALTER TABLE dbo.Parcels ADD Note nvarchar(50)")]
    [InlineData("EXEC sp_rename 'dbo.A', 'B'")]
    [InlineData("SELECT * INTO dbo.Copy FROM dbo.Parcels")]
    [InlineData("SELECT * INTO [Archive].[dbo].[Copy] FROM dbo.Parcels")]
    [InlineData("DROP TABLE #a, dbo.Old")]
    [InlineData("DROP TABLE IF EXISTS #a , [#b],\n  dbo.Old")]
    [InlineData("DROP TABLE #a /* and */, dbo.Old")]
    [InlineData("CREATE TABLE #a (Id int); CREATE TABLE dbo.Orders (Id int)")]
    public void Catalog_is_forgotten_after_scripts_that_change_tables(string script) =>
        Assert.True(SqlCatalog.ChangesObjects(script));

    [Theory]
    [InlineData("SELECT * FROM dbo.Parcels")]
    [InlineData("SELECT * INTO #work FROM dbo.Parcels")]
    [InlineData("INSERT INTO dbo.Parcels (Barcode) VALUES ('x')")]
    [InlineData("INSERT INTO dbo.Parcels SELECT * FROM dbo.Old")]
    [InlineData("CREATE INDEX IX_A ON dbo.Parcels (Barcode)")]
    [InlineData("CREATE TABLE  #work (Id int)")]
    [InlineData("CREATE TABLE ##shared (Id int)")]
    [InlineData("create table [#work] (Id int)")]
    [InlineData("ALTER TABLE #work ADD Note nvarchar(50)")]
    [InlineData("DROP TABLE #work;")]
    [InlineData("DROP TABLE IF EXISTS  #work")]
    [InlineData("DROP TABLE IF EXISTS #a, #b; SELECT 1 AS A")]
    [InlineData("DROP TABLE tempdb..#work")]
    public void Catalog_is_kept_after_ordinary_scripts(string script) =>
        Assert.False(SqlCatalog.ChangesObjects(script));
}
