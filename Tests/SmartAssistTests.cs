using LeanSQL.Services;
using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>SmartAssist: the items that it underlines, and (equally important) the items that it never underlines.</summary>
public class SmartAssistTests
{
    private static readonly List<Metadata.ObjectInfo> Objects = new()
    {
        new("dbo", "Samples"), new("dbo", "Departments")
    };

    private static readonly Dictionary<string, List<Metadata.ColumnInfo>> Columns = new()
    {
        ["Samples"] = new() { Col("SampleId"), Col("Barcode"), Col("Received"), Col("Status"), Col("DepartmentId") },
        ["Departments"] = new() { Col("DepartmentId"), Col("Name") }
    };

    private static Metadata.ColumnInfo Col(string name) => new(name, "int", false, false, false);

    private static Task<List<Issue>> Check(string sql, bool unreadable = false) =>
        SmartAssistCheck.CheckAsync(sql, "LabData",
            _ => Task.FromResult(unreadable ? null : Objects),
            (_, _, table) => Task.FromResult(Columns.GetValueOrDefault(table) ?? new List<Metadata.ColumnInfo>()),
            new CheckOptions(Syntax: true, Names: true, Ignored: new HashSet<string>()));

    [Fact]
    public async Task Unknown_table_and_column_with_suggestions()
    {
        var issues = await Check("SELECT s.SampleId, s.Recieved FROM dbo.Sampels s;");
        var table = Assert.Single(issues, i => i.Kind == IssueKind.UnknownObject);
        Assert.Equal("dbo.Samples", table.Suggestion);
        Assert.DoesNotContain(issues, i => i.Kind == IssueKind.UnknownColumn); // the table is unknown, so the app cannot check its columns

        issues = await Check("SELECT s.SampleId, s.Recieved FROM dbo.Samples s;");
        var column = Assert.Single(issues);
        Assert.Equal(IssueKind.UnknownColumn, column.Kind);
        Assert.Equal("Received", column.Suggestion);
        Assert.Equal("Recieved", "SELECT s.SampleId, s.Recieved FROM dbo.Samples s;".Substring(column.Offset, column.Length));
    }

    [Fact]
    public async Task Syntax_errors_are_yellow()
    {
        var issues = await Check("SELECT * FROM dbo.Samples WHERE Status = 'x' AND");
        Assert.Contains(issues, i => i.Kind == IssueKind.Syntax);
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT x.a, x.nothing FROM x;")]                         // CTE
    [InlineData("SELECT * FROM #temp t WHERE t.anything = 1;")]                                      // temp table
    [InlineData("CREATE TABLE dbo.NewOne (a int); SELECT a FROM dbo.NewOne;")]                       // created in the script
    [InlineData("SELECT name FROM sys.objects;")]                                                    // system views
    [InlineData("SELECT DATEADD(day, 1, Received) AS Later FROM dbo.Samples ORDER BY Later;")]       // datepart, select alias
    [InlineData("SELECT d.Name FROM dbo.Departments d WHERE EXISTS (SELECT 1 FROM dbo.Samples s WHERE s.DepartmentId = d.DepartmentId);")]
    [InlineData("SELECT q.x FROM (SELECT 1 AS x) q;")]                                               // subselect
    [InlineData("SELECT * FROM otherserver.db.dbo.Whatever;")]                                       // linked server
    public async Task Never_flagged(string sql) => Assert.Empty(await Check(sql));

    [Fact]
    public async Task Nothing_is_flagged_when_the_catalog_cant_be_read() =>
        Assert.Empty(await Check("SELECT * FROM dbo.Sampels;", unreadable: true));

    [Fact]
    public async Task Ignored_names_stay_quiet()
    {
        var issues = await SmartAssistCheck.CheckAsync("SELECT * FROM dbo.Sampels;", "LabData",
            _ => Task.FromResult<List<Metadata.ObjectInfo>?>(Objects), (_, _, _) => Task.FromResult(new List<Metadata.ColumnInfo>()),
            new CheckOptions(true, true, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sampels" }));
        Assert.Empty(issues);
    }

    [Fact]
    public void Security_scripts()
    {
        Assert.Equal("ALTER ROLE [db_datareader] ADD MEMBER [CONTOSO\\report_reader];",
            SecurityScript.AddMember(SecurityScope.Database, "db_datareader", "CONTOSO\\report_reader"));
        Assert.Equal("ALTER SERVER ROLE [sysadmin] DROP MEMBER [bob];", SecurityScript.DropMember(SecurityScope.Server, "sysadmin", "bob"));
        Assert.Equal("USE [LabData];\nSET XACT_ABORT ON;\nBEGIN TRANSACTION;\n    ALTER LOGIN [bob] DISABLE;\nCOMMIT TRANSACTION;\n",
            SecurityScript.Transaction(new[] { SecurityScript.EnableLogin("bob", false) }, "LabData"));
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.Orders (Id int)")]
    [InlineData("create or alter view dbo.v as select 1 as x")]
    [InlineData("DROP TABLE IF EXISTS dbo.Old")]
    [InlineData("ALTER FUNCTION dbo.F (@Id int) RETURNS TABLE AS RETURN SELECT 1 AS A")]
    [InlineData("ALTER TABLE dbo.Samples ADD Note nvarchar(50)")]
    [InlineData("EXEC sp_rename 'dbo.A', 'B'")]
    [InlineData("SELECT * INTO dbo.Copy FROM dbo.Samples")]
    [InlineData("SELECT * INTO [Archive].[dbo].[Copy] FROM dbo.Samples")]
    public void Catalog_is_forgotten_after_scripts_that_change_tables(string script) =>
        Assert.True(SqlCatalog.ChangesObjects(script));

    [Theory]
    [InlineData("SELECT * FROM dbo.Samples")]
    [InlineData("SELECT * INTO #work FROM dbo.Samples")]
    [InlineData("INSERT INTO dbo.Samples (Barcode) VALUES ('x')")]
    [InlineData("INSERT INTO dbo.Samples SELECT * FROM dbo.Old")]
    [InlineData("CREATE INDEX IX_A ON dbo.Samples (Barcode)")]
    public void Catalog_is_kept_after_ordinary_scripts(string script) =>
        Assert.False(SqlCatalog.ChangesObjects(script));
}
