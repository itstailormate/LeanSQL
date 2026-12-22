using LeanSQL.Services;
using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Leave out: the schemas that the database analysis window hides. The app keeps them for each server and database.</summary>
public class AnalysisLeaveOutTests
{
    private static AnalysedTable T(int id, string schema) =>
        new(id, schema, "T" + id, "T" + id, 0, 0, 0, [new AnalysedColumn(1, "c", "int", 4, false, false)]);

    private static DatabasePicture Picture() => new("srv", "db",
        [T(1, "dbo"), T(2, "etl"), T(3, "dbo")],
        [
            new AnalysedForeignKey("FK_1_2", 1, 2, [(1, 1)], false, false, false, false),
            new AnalysedForeignKey("FK_3_1", 3, 1, [(1, 1)], false, false, false, false),
        ],
        [new AnalysedIndex(2, "IX", [1], false, false, false), new AnalysedIndex(1, "PK", [1], true, true, false)]);

    [Fact]
    public void For_NothingStored_LeavesNothingOut()
    {
        Assert.Empty(LeaveOut.For(new AppSettings(), "srv", "db"));
    }

    [Fact]
    public void For_StoredEmptyList_ReturnsEmpty()
    {
        var s = new AppSettings();
        LeaveOut.Store(s, "srv", "db", []);
        Assert.Empty(LeaveOut.For(s, "srv", "db"));
    }

    [Fact]
    public void Store_ThenFor_RoundTrips_OtherDatabaseKeepsDefault()
    {
        var s = new AppSettings();
        LeaveOut.Store(s, "srv", "db", ["etl"]);
        Assert.Equal(new[] { "etl" }, LeaveOut.For(s, "srv", "db"));
        Assert.Equal(LeaveOut.Default, LeaveOut.For(s, "srv", "other"));
    }

    [Fact]
    public void Key_ServerCaseAndSpacesIgnored()
    {
        Assert.Equal(LeaveOut.Key("SQLSERVER01 ", "db"), LeaveOut.Key("sqlserver01", "db"));
        Assert.Equal(LeaveOut.Key("tcp:sqlserver01,1433", "db"), LeaveOut.Key("sqlserver01", "db"));
    }

    [Fact]
    public void Apply_DropsTablesAndTheirFks_CaseInsensitive()
    {
        var p = LeaveOut.Apply(Picture(), ["ETL"]);
        Assert.Equal(new[] { 1, 3 }, p.Tables.Select(t => t.ObjectId));
        Assert.Equal("FK_3_1", Assert.Single(p.ForeignKeys).Name);
        Assert.Equal("PK", Assert.Single(p.Indexes).Name);
    }

    [Fact]
    public void Apply_NoSchemas_ReturnsSamePicture()
    {
        var original = Picture();
        Assert.Same(original, LeaveOut.Apply(original, []));
    }
}
