using LeanSQL.Services.Analysis;
using LeanSQL.Views.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The positions of the boxes and lines on the schema map (the screen and the SVG export use them).</summary>
public class AnalysisMapSceneTests
{
    private static DatabasePicture Picture(bool notTrusted = false) => new("srv", "db",
    [
        new AnalysedTable(1, "dbo", "Customer", "Customer", 0, 0, 0, [new AnalysedColumn(1, "CustomerId", "int", 4, false, true), new AnalysedColumn(2, "Name", "nvarchar", 100, true, false)]),
        new AnalysedTable(2, "shop", "Parcel<&>", "Parcel<&>", 0, 0, 0, [new AnalysedColumn(1, "ParcelId", "int", 4, false, true), new AnalysedColumn(2, "CustomerId", "int", 4, false, false), new AnalysedColumn(3, "Note", "nvarchar", -1, true, false)]),
        new AnalysedTable(3, "dbo", "Lonely", "Lonely", 0, 0, 0, [new AnalysedColumn(1, "Id", "int", 4, false, false)]),
    ],
    [new AnalysedForeignKey("FK_Parcel_Customer", 2, 1, [(2, 1)], notTrusted, false, false, false)],
    [new AnalysedIndex(1, "PK_Customer", [1], true, true, false), new AnalysedIndex(2, "PK_Parcel", [1], true, true, false)]);

    private static MapScene Build(MapColumns columns = MapColumns.Keys, bool noLinks = false, bool notTrusted = false)
    {
        var p = Picture(notTrusted);
        return MapScene.Build(p, SchemaGraph.Whole(p), columns, [], noLinks);
    }

    [Fact]
    public void Build_ParentRightOfChild_LineFromChildRightToParentLeft()
    {
        var s = Build();
        var child = s.Boxes.Single(b => b.Id == 2);
        var parent = s.Boxes.Single(b => b.Id == 1);
        Assert.True(parent.Rect.X > child.Rect.X);
        var line = Assert.Single(s.Lines);
        Assert.Equal(child.Rect.Right, line.Start.X);
        Assert.Equal(parent.Rect.Left, line.End.X);
        Assert.Equal(MapScene.RowY(child, 2), line.Start.Y);
        Assert.Equal(MapLineKind.Real, line.Kind);
    }

    [Fact]
    public void Build_NotTrusted_IsDashed() => Assert.Equal(MapLineKind.Dashed, Assert.Single(Build(notTrusted: true).Lines).Kind);

    [Fact]
    public void Build_KeysMode_ShowsKeyAndFkColumnsOnly()
    {
        var parcel = Build().Boxes.Single(b => b.Id == 2);
        Assert.Equal(new[] { "ParcelId", "CustomerId" }, parcel.Rows.Select(r => r.Name));
        Assert.Equal(new[] { "PK", "FK" }, parcel.Rows.Select(r => r.Marks));
    }

    [Fact]
    public void Build_NamesOnly_LineAnchorsAtHeader()
    {
        var s = Build(MapColumns.NamesOnly);
        var child = s.Boxes.Single(b => b.Id == 2);
        Assert.Empty(child.Rows);
        Assert.Equal(child.Rect.Y + MapScene.HeaderHeight / 2, Assert.Single(s.Lines).Start.Y);
    }

    [Fact]
    public void Build_NoLinks_OnlyWhenAsked()
    {
        Assert.DoesNotContain(Build().Boxes, b => b.Id == 3);
        Assert.Contains(Build(noLinks: true).Boxes, b => b.Id == 3);
    }

    [Fact]
    public void Build_BoxesDontOverlap()
    {
        var boxes = Build(MapColumns.All, noLinks: true).Boxes;
        foreach (var a in boxes)
        foreach (var b in boxes.Where(b => b.Id != a.Id))
            Assert.False(a.Rect.IntersectsWith(b.Rect) && System.Windows.Rect.Intersect(a.Rect, b.Rect).Width * System.Windows.Rect.Intersect(a.Rect, b.Rect).Height > 0,
                $"{a.Title} overlaps {b.Title}");
    }

    [Fact]
    public void ToSvg_EscapesNames()
    {
        var svg = Build().ToSvg();
        Assert.Contains("shop.Parcel&lt;&amp;&gt;", svg);
        Assert.DoesNotContain("Parcel<&>", svg);
        Assert.StartsWith("<svg", svg);
    }

    [Fact]
    public void Empty_Picture_EmptyScene()
    {
        var p = new DatabasePicture("srv", "db", [], [], []);
        var s = MapScene.Build(p, SchemaGraph.Whole(p), MapColumns.All, [], true);
        Assert.Empty(s.Boxes);
        Assert.Empty(s.Lines);
    }

    [Fact]
    public void PngScale_FitsWithinPixelAndSideLimits()
    {
        Assert.Equal(1, MapScene.PngScale(new System.Windows.Size(3000, 2000)));
        var huge = new System.Windows.Size(20000, 20000);
        var s = MapScene.PngScale(huge);
        Assert.True(huge.Width * s * huge.Height * s <= MapScene.MaxPngPixels * 1.0001);
        var wide = new System.Windows.Size(40000, 500);
        Assert.True(wide.Width * MapScene.PngScale(wide) <= MapScene.MaxPngSide + 0.001);
    }

    [Fact]
    public void Build_Marks_PkFromThePrimaryKey_UqForOtherUniqueKeys()
    {
        var p = new DatabasePicture("srv", "db",
            [new AnalysedTable(1, "dbo", "Person", "Person", 0, 0, 0,
                [new AnalysedColumn(1, "PersonId", "int", 4, false, true), new AnalysedColumn(2, "Email", "nvarchar", 200, false, true)])],
            [], [new AnalysedIndex(1, "PK_Person", [1], true, true, false), new AnalysedIndex(1, "UQ_Email", [2], false, true, false)]);
        var box = Assert.Single(MapScene.Build(p, SchemaGraph.Whole(p), MapColumns.Keys, [], true).Boxes);
        Assert.Equal(new[] { "PK", "UQ" }, box.Rows.Select(r => r.Marks));
    }
}
