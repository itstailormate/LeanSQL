using LeanSQL.Services;
using LeanSQL.Services.Analysis;
using LeanSQL.Views.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>
/// The decisions about the mode and the centre of the map. This includes the rule for large databases (more than 400
/// linked tables).
/// </summary>
public class AnalysisMapPlanTests
{
    /// <summary>A chain T1 → T2 → … → Tn, and a hub that all tables refer to (thus, it is the table with the most references).</summary>
    private static DatabasePicture Chain(int n)
    {
        var tables = Enumerable.Range(1, n + 1).Select(i => new AnalysedTable(i, "dbo", i == n + 1 ? "Hub" : "T" + i, "T", 0, 0, 0,
            [new AnalysedColumn(1, "Id", "int", 4, false, true)])).ToList();
        var fks = Enumerable.Range(1, n - 1).Select(i => new AnalysedForeignKey($"FK{i}", i, i + 1, [(1, 1)], false, false, false, false))
            .Concat(Enumerable.Range(1, n).Select(i => new AnalysedForeignKey($"FKH{i}", i, n + 1, [(1, 1)], false, false, false, false)))
            .ToList();
        return new DatabasePicture("srv", "db", tables, fks, []);
    }

    private static MapRequest Ask(MapMode mode = MapMode.Whole, int? centre = null, bool userChoseWhole = false, bool firstLook = true) =>
        new(mode, centre, 1, MapColumns.NamesOnly, false, userChoseWhole, firstLook);

    [Fact]
    public void FirstLook_TooBig_OpensAroundTheMostReferenced_WithANote()
    {
        var plan = MapPlan.Compute(Chain(400), Ask(), []); // 401 linked tables
        Assert.Equal(MapMode.Around, plan.Mode);
        Assert.Equal(401, plan.Centre);
        Assert.Contains("401 linked tables", plan.Note);
    }

    [Fact]
    public void FirstLook_SmallEnough_StaysWhole_NoNote()
    {
        var plan = MapPlan.Compute(Chain(399), Ask(), []); // 400 linked tables
        Assert.Equal(MapMode.Whole, plan.Mode);
        Assert.Null(plan.Note);
    }

    [Fact]
    public void UserChoseWhole_StaysWhole()
    {
        Assert.Equal(MapMode.Whole, MapPlan.Compute(Chain(400), Ask(userChoseWhole: true), []).Mode);
    }

    [Fact]
    public void NotAFirstLook_NoSwitch()
    {
        Assert.Equal(MapMode.Whole, MapPlan.Compute(Chain(400), Ask(firstLook: false), []).Mode);
    }

    [Fact]
    public void Around_WithoutCentre_UsesTheMostReferenced()
    {
        var plan = MapPlan.Compute(Chain(5), Ask(MapMode.Around), []);
        Assert.Equal(6, plan.Centre);
    }

    [Fact]
    public void Around_CentreWithoutLinks_StillShowsIt()
    {
        var p = new DatabasePicture("srv", "db", [new AnalysedTable(1, "dbo", "Alone", "Alone", 0, 0, 0, [new AnalysedColumn(1, "Id", "int", 4, false, true)])], [], []);
        var plan = MapPlan.Compute(p, Ask(MapMode.Around, centre: 1), []);
        Assert.Single(plan.Scene.Boxes);
    }

    /// <summary>Three tables and no foreign keys. Orders ← OrderLine and Orders ← Invoice are only guessed links.</summary>
    private static (DatabasePicture, IReadOnlyList<GuessedLink>) NoForeignKeys()
    {
        var p = new DatabasePicture("srv", "db",
            Enumerable.Range(1, 3).Select(i => new AnalysedTable(i, "sales", new[] { "Orders", "OrderLine", "Invoice" }[i - 1], "x", 0, 0, 0,
                [new AnalysedColumn(1, "ID", "int", 4, false, true), new AnalysedColumn(2, "ORDERID", "int", 4, false, false)])).ToList(),
            [], []);
        return (p, [new GuessedLink(2, 2, 1, 1, 80, "why"), new GuessedLink(3, 2, 1, 1, 80, "why")]);
    }

    [Fact]
    public void Around_WithGuesses_BringsTablesIn()
    {
        var (p, guesses) = NoForeignKeys();
        var plan = MapPlan.Compute(p, Ask(MapMode.Around, centre: 1) with { GuessIn = GuessLinksIn.Both }, guesses);
        Assert.Equal(new[] { 1, 2, 3 }, plan.Scene.Boxes.Select(b => b.Id).Order());
        Assert.Equal(2, plan.Scene.Lines.Count(l => l.Guess != null));
    }

    [Fact]
    public void Whole_WithGuesses_GroupsByThem()
    {
        var (p, guesses) = NoForeignKeys();
        var plan = MapPlan.Compute(p, Ask() with { GuessIn = GuessLinksIn.WholeDatabase }, guesses);
        Assert.Equal(3, Assert.Single(plan.Layout.Groups).Count);
    }

    [Fact]
    public void GuessesOnlyInAround_WholeMapNeitherCountsNorDrawsThem()
    {
        var (p, guesses) = NoForeignKeys();
        var plan = MapPlan.Compute(p, Ask() with { GuessIn = GuessLinksIn.AroundATable, ShowNoLinks = true }, guesses);
        Assert.Empty(plan.Layout.Groups);
        Assert.Empty(plan.Scene.Lines);
    }

    [Fact]
    public void ShowsIn_EachSetting()
    {
        Assert.True(MapPlan.ShowsIn(GuessLinksIn.Both, MapMode.Whole) && MapPlan.ShowsIn(GuessLinksIn.Both, MapMode.Around));
        Assert.True(MapPlan.ShowsIn(GuessLinksIn.AroundATable, MapMode.Around) && !MapPlan.ShowsIn(GuessLinksIn.AroundATable, MapMode.Whole));
        Assert.True(MapPlan.ShowsIn(GuessLinksIn.WholeDatabase, MapMode.Whole) && !MapPlan.ShowsIn(GuessLinksIn.WholeDatabase, MapMode.Around));
    }
}
