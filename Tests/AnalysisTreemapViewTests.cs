using System.Windows;
using LeanSQL.Services.Analysis;
using LeanSQL.Views.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>
/// The cells of the Overview treemap, and the target of a click (the name strip of a group sets a filter; a table is
/// selected).
/// </summary>
public class AnalysisTreemapViewTests
{
    private static DatabasePicture Picture() => new("srv", "db",
    [
        new AnalysedTable(1, "dbo", "Big", "Big", 10, 0, 6000, [new AnalysedColumn(1, "Id", "int", 4, false, true)]),
        new AnalysedTable(2, "dbo", "Small", "Small", 10, 0, 2000, [new AnalysedColumn(1, "Id", "int", 4, false, true)]),
        new AnalysedTable(3, "etl", "Load", "Load", 10, 0, 2000, [new AnalysedColumn(1, "Id", "int", 4, false, true)]),
    ], [], []);

    [Fact]
    public void Cells_BigGroup_HasANameStrip_TablesBelowIt()
    {
        var cells = TreemapView.Cells(Picture(), GroupBy.Schema, new Size(600, 300));
        var dbo = cells.Single(c => c.Table == null && c.Group == "dbo");
        Assert.NotNull(dbo.Label);
        var strip = dbo.Label!.Value;
        Assert.All(cells.Where(c => c.Group == "dbo" && c.Table != null), t => Assert.True(t.Rect.Top >= strip.Bottom - 1e-9));
    }

    [Fact]
    public void Hit_NameStrip_IsTheGroup_TableArea_IsTheTable()
    {
        var cells = TreemapView.Cells(Picture(), GroupBy.Schema, new Size(600, 300));
        var dbo = cells.Single(c => c.Table == null && c.Group == "dbo");
        var strip = dbo.Label!.Value;
        var onStrip = TreemapView.Hit(cells, new Point(strip.X + strip.Width / 2, strip.Y + strip.Height / 2));
        Assert.Same(dbo, onStrip);

        var big = cells.Single(c => c.Table?.Name == "Big");
        var onTable = TreemapView.Hit(cells, new Point(big.Rect.X + big.Rect.Width / 2, big.Rect.Y + big.Rect.Height / 2));
        Assert.Same(big, onTable);
    }

    [Fact]
    public void Cells_TinyGroup_NoStrip()
    {
        var cells = TreemapView.Cells(Picture(), GroupBy.Schema, new Size(80, 50));
        Assert.All(cells.Where(c => c.Table == null && (c.Rect.Width <= 60 || c.Rect.Height <= 40)), c => Assert.Null(c.Label));
    }
}
