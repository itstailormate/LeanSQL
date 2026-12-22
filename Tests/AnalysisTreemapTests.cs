using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The squarified treemap layout for the data volume picture of the Overview.</summary>
public class AnalysisTreemapTests
{
    private static IReadOnlyList<TreemapRect<int>> Lay(double w, double h, params double[] weights) =>
        Treemap.Squarify(weights.Select((v, i) => new TreemapItem<int>(i, v)).ToList(), 0, 0, w, h);

    [Fact]
    public void Squarify_ZeroTotal_NoRects()
    {
        Assert.Empty(Lay(10, 10));
        Assert.Empty(Lay(10, 10, 0, 0));
        Assert.Empty(Lay(0, 10, 1, 2));
    }

    [Fact]
    public void Squarify_ZeroWeights_Skipped()
    {
        var rects = Lay(10, 10, 3, 0, 1);
        Assert.Equal(new[] { 0, 2 }, rects.Select(r => r.Item).Order());
    }

    [Fact]
    public void Squarify_SingleItem_FillsBounds()
    {
        var r = Assert.Single(Treemap.Squarify<string>([new TreemapItem<string>("a", 5)], 2, 3, 40, 20));
        Assert.Equal((2.0, 3.0, 40.0, 20.0), (r.X, r.Y, r.W, r.H));
    }

    [Fact]
    public void Squarify_AreasProportionalToWeight()
    {
        double[] weights = [6, 6, 4, 3, 2, 2, 1];
        var rects = Lay(6, 4, weights);
        Assert.Equal(weights.Length, rects.Count);
        foreach (var r in rects) Assert.Equal(24 * weights[r.Item] / 24, r.W * r.H, 6);
    }

    [Fact]
    public void Squarify_RectsInsideBounds_NoOverlap()
    {
        var rects = Lay(300, 170, 50, 31, 17, 9, 9, 4, 2, 1, 1, 0.5);
        foreach (var r in rects)
        {
            Assert.True(r.X >= -1e-9 && r.Y >= -1e-9 && r.X + r.W <= 300 + 1e-9 && r.Y + r.H <= 170 + 1e-9);
            Assert.True(r.W >= 0 && r.H >= 0);
        }
        for (var i = 0; i < rects.Count; i++)
        for (var j = i + 1; j < rects.Count; j++)
        {
            var a = rects[i]; var b = rects[j];
            var ox = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
            var oy = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
            Assert.True(ox <= 1e-6 || oy <= 1e-6 || ox * oy < 1e-6, $"{a} overlaps {b}");
        }
    }

    [Fact]
    public void Squarify_AspectRatios_Reasonable()
    {
        var worst = Lay(6, 4, 6, 6, 4, 3, 2, 2, 1).Max(r => Math.Max(r.W / r.H, r.H / r.W));
        Assert.True(worst <= 3, $"worst aspect ratio {worst}");
    }
}
