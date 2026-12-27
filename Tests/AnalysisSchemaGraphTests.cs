using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The groups, names, layers and Around a table of the schema map.</summary>
public class AnalysisSchemaGraphTests
{
    /// <summary>Tables with the given letters or words as names, with IDs 1..n in that sequence. Links are "Child>Parent".</summary>
    private static DatabasePicture P(string tables, params string[] links) => P(tables.Split(' '), links, null);

    private static DatabasePicture P(string[] names, string[] links, Dictionary<string, long>? rows)
    {
        var tables = names.Select((n, i) => new AnalysedTable(i + 1, "dbo", n, n, rows?.GetValueOrDefault(n) ?? 0, 0, 0,
            [new AnalysedColumn(1, "Id", "int", 4, false, true)])).ToList();
        int Id(string n) => tables.First(t => t.Name == n).ObjectId;
        var fks = links.Select((l, i) =>
        {
            var parts = l.Split('>');
            return new AnalysedForeignKey($"FK{i}", Id(parts[0]), Id(parts[1]), [(1, 1)], false, false, false, false);
        }).ToList();
        return new DatabasePicture("srv", "db", tables, fks, []);
    }

    private static string N(DatabasePicture p, int id) => p.Table(id)!.Name;

    private static IEnumerable<string> Names(DatabasePicture p, IEnumerable<int> ids) => ids.Select(id => N(p, id)).Order();

    private static Dictionary<int, (int Layer, int Pos)> Positions(SchemaLayout l)
    {
        var pos = new Dictionary<int, (int, int)>();
        foreach (var g in l.Groups)
            for (var li = 0; li < g.Layers.Count; li++)
                for (var pi = 0; pi < g.Layers[li].Count; pi++) pos[g.Layers[li][pi]] = (li, pi);
        return pos;
    }

    [Fact]
    public void Whole_GroupsAreConnectedComponents()
    {
        var p = P("A B C D E", "A>B", "C>B", "D>E");
        var l = SchemaGraph.Whole(p);
        Assert.Equal(2, l.Groups.Count);
        Assert.Equal(new[] { "A", "B", "C" }, Names(p, l.Groups[0].Layers.SelectMany(x => x)));
        Assert.Equal(new[] { "D", "E" }, Names(p, l.Groups[1].Layers.SelectMany(x => x)));
    }

    [Fact]
    public void Whole_TablesWithoutFks_GoToNoLinks()
    {
        var p = P("A B Lonely", "A>B");
        Assert.Equal(new[] { "Lonely" }, Names(p, SchemaGraph.Whole(p).NoLinks));
    }

    [Fact]
    public void Whole_SelfReferenceOnly_GoesToNoLinks()
    {
        var p = P("A B Tree", "A>B", "Tree>Tree");
        Assert.Equal(new[] { "Tree" }, Names(p, SchemaGraph.Whole(p).NoLinks));
    }

    [Fact]
    public void Group_Name_MostIncoming_ThenRows_ThenName()
    {
        var p = P(["A", "B", "C", "D"], ["C>A", "D>A", "C>B", "D>B"], new() { ["A"] = 5, ["B"] = 9 });
        Assert.Equal("dbo.B", Assert.Single(SchemaGraph.Whole(p).Groups).Name);

        var tie = P("A B C D", "C>A", "D>A", "C>B", "D>B");
        Assert.Equal("dbo.A", Assert.Single(SchemaGraph.Whole(tie).Groups).Name);
    }

    [Fact]
    public void Groups_OrderedLargestFirst_ThenName()
    {
        var p = P("A B X Y Z P Q", "A>B", "X>Y", "Y>Z", "P>Q");
        var names = SchemaGraph.Whole(p).Groups.Select(g => g.Name).ToList();
        Assert.Equal(new[] { "dbo.Y", "dbo.B", "dbo.Q" }, names); // Y and Z have the same values (1 incoming, 0 rows): the name decides
    }

    [Fact]
    public void Layers_ReferencedTablesToTheRight()
    {
        var p = P("Customer WebOrder Parcel Result", "Parcel>WebOrder", "WebOrder>Customer", "Parcel>Customer", "Result>Parcel");
        var pos = Positions(SchemaGraph.Whole(p));
        foreach (var fk in p.ForeignKeys) Assert.True(pos[fk.ParentId].Layer > pos[fk.ChildId].Layer, fk.Name);
    }

    [Fact]
    public void Layers_Cycle_Terminates()
    {
        var p = P("A B C", "A>B", "B>C", "C>A");
        var ids = SchemaGraph.Whole(p).Groups.SelectMany(g => g.Layers.SelectMany(x => x)).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, ids.Order());
    }

    [Fact]
    public void Layers_Barycentre_ReducesCrossings()
    {
        // A sort by name puts C above D on the right, and A>D crosses B>C. The layout must prevent this.
        var p = P("A B C D", "A>C", "A>D", "B>C");
        var l = SchemaGraph.Whole(p);
        var pos = Positions(l);
        var edges = p.ForeignKeys.Select(f => (From: pos[f.ChildId], To: pos[f.ParentId])).ToList();
        var crossings = 0;
        for (var i = 0; i < edges.Count; i++)
        for (var j = i + 1; j < edges.Count; j++)
        {
            var (a, b) = (edges[i], edges[j]);
            if (a.From.Layer == b.From.Layer && a.To.Layer == b.To.Layer &&
                (a.From.Pos - b.From.Pos) * (a.To.Pos - b.To.Pos) < 0) crossings++;
        }
        Assert.Equal(0, crossings);
    }

    [Fact]
    public void Around_DirectionsSeparate_NoSharedDimensionLeak()
    {
        var p = P("Fact1 Fact2 Date Product Category", "Fact1>Date", "Fact2>Date", "Fact1>Product", "Product>Category");
        Assert.Equal(new[] { "Category", "Date", "Fact1", "Product" }, Names(p, SchemaGraph.Around(p, 1, 2)));
        Assert.Equal(new[] { "Date", "Fact1", "Product" }, Names(p, SchemaGraph.Around(p, 1, 1)));
    }

    [Fact]
    public void Around_Incoming_FollowsReferencersOfReferencers()
    {
        var p = P("Dim Fact Bridge X", "Fact>Dim", "Bridge>Fact", "X>Bridge");
        Assert.Equal(new[] { "Bridge", "Dim", "Fact" }, Names(p, SchemaGraph.Around(p, 1, 2)));
        Assert.Equal(new[] { "Bridge", "Dim", "Fact", "X" }, Names(p, SchemaGraph.Around(p, 1, 3)));
    }

    [Fact]
    public void Around_SelfReference_IncludesCentreOnce()
    {
        var p = P("Tree Other", "Tree>Tree", "Other>Tree");
        var set = SchemaGraph.Around(p, 1, 3);
        Assert.Equal(new[] { "Other", "Tree" }, Names(p, set));
    }

    [Fact]
    public void Layout_Only_KeepsLinksInsideTheSet()
    {
        var p = P("Fact1 Fact2 Date", "Fact1>Date", "Fact2>Date");
        var l = SchemaGraph.Layout(p, SchemaGraph.Around(p, 1, 1));
        Assert.Equal(new[] { "Date", "Fact1" }, Names(p, l.Groups.SelectMany(g => g.Layers.SelectMany(x => x))));
        Assert.Empty(l.NoLinks);
    }

    [Fact]
    public void Whole_TooBig_WhenLinkedTablesOver400()
    {
        DatabasePicture Chain(int n) => P(Enumerable.Range(1, n).Select(i => "T" + i).ToArray(),
            Enumerable.Range(1, n - 1).Select(i => $"T{i}>T{i + 1}").ToArray(), null);
        Assert.True(SchemaGraph.Whole(Chain(401)).TooBig);
        Assert.False(SchemaGraph.Whole(Chain(400)).TooBig);
    }

    [Fact]
    public void MostReferenced_CountsIncoming_SkipsSelfAndUnreferenced()
    {
        var p = P(["A", "B", "C", "D"], ["C>A", "D>A", "D>B", "B>B"], new() { ["B"] = 100 });
        var top = SchemaGraph.MostReferenced(p);
        Assert.Equal(new[] { (1, 2), (2, 1) }, top);
    }
}
