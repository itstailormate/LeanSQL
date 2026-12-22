using LeanSQL.Builder;
using Xunit;
using static LeanSQL.Tests.ApplySamples;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>The FROM clause with APPLY: the text, and the sequence of the sources.</summary>
public class ApplySqlTests
{
    private readonly Query _query = new();

    private QueryBlock Block => _query.Parts[0];

    private string From() => Flat(SqlGenerator.FromText(_query, Block));

    [Theory]
    [InlineData(ApplyKind.Cross, "CROSS APPLY")]
    [InlineData(ApplyKind.Outer, "OUTER APPLY")]
    public void Cross_and_outer_apply(ApplyKind kind, string keyword)
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var call = new SourceCall("STRING_SPLIT",
            new CallPart[] { new("STRING_SPLIT("), new("o.Tags", new ColumnRef(o, "Tags")), new(", ',')") }, Array.Empty<string>());
        Block.RenameAlias(Block.AddApply(kind, call, All(Col("value", "nvarchar")), 0, 0), "t");
        Assert.Equal($"FROM dbo.Orders AS o {keyword} STRING_SPLIT(o.Tags, ',') AS t", From());
    }

    [Fact]
    public void Apply_with_column_names()
    {
        var o = Block.Table("Orders", "o", "A", "B");
        var call = new SourceCall("VALUES", new CallPart[]
        {
            new("(VALUES ("), new("o.A", new ColumnRef(o, "A")), new("), ("), new("o.B", new ColumnRef(o, "B")), new("))")
        }, new[] { "Amount" });
        Block.RenameAlias(Block.AddApply(ApplyKind.Cross, call, All(Col("Amount", "")), 0, 0), "v");
        Assert.Equal("FROM dbo.Orders AS o CROSS APPLY (VALUES (o.A), (o.B)) AS v (Amount)", From());
    }

    [Fact]
    public void Apply_of_a_subselect()
    {
        Block.Table("Orders", "o", "Id");
        var sub = _query.NewSubquery(Block);
        sub.RawSql = "SELECT TOP 1 l.Price FROM dbo.Lines l WHERE l.OrderId = o.Id ORDER BY l.Price";
        var source = Block.AddSource(sub, 0, 0);
        source.Apply = ApplyKind.Outer;
        Block.RenameAlias(source, "l");
        Assert.Equal($"FROM dbo.Orders AS o OUTER APPLY ( {sub.RawSql} ) AS l", From());
    }

    [Fact]
    public void Chain_follows_what_it_reads()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var b = Block.Apply("OPENJSON", "b", o, "Tags", columns: new[] { "Code" });
        var a = Block.Apply("OPENJSON", "a", o, "Tags", columns: new[] { "Items" });
        b.SetCall(Call("OPENJSON", new ColumnRef(a, "Items")), SourceColumns.All(b.Columns)); // now b reads the source after it
        Assert.Equal("FROM dbo.Orders AS o CROSS APPLY OPENJSON(o.Tags) AS a CROSS APPLY OPENJSON(a.Items) AS b", From());
    }

    [Fact]
    public void Full_join_order_stays()
    {
        var a = Block.Table("A", "a", "Id", "J");
        var b = Block.Table("B", "b", "Id");
        Block.Apply("OPENJSON", "f", a, "J");
        var c = Block.Table("C", "c", "Id");
        Block.Join(a, b, "Id", JoinKind.Full);
        Block.Join(a, c, "Id", JoinKind.Left);
        Assert.Equal("FROM dbo.A AS a FULL JOIN dbo.B AS b ON b.Id = a.Id CROSS APPLY OPENJSON(a.J) AS f " +
                     "LEFT JOIN dbo.C AS c ON c.Id = a.Id", From());
    }

    [Fact]
    public void Full_join_order_stays_after_an_apply()
    {
        var a = Block.Table("A", "a", "Id", "J");
        Block.Apply("OPENJSON", "f", a, "J");
        var b = Block.Table("B", "b", "Id");
        Block.Join(a, b, "Id", JoinKind.Full);
        Assert.Equal("FROM dbo.A AS a CROSS APPLY OPENJSON(a.J) AS f FULL JOIN dbo.B AS b ON b.Id = a.Id", From());
    }

    [Fact]
    public void Full_join_order_stays_after_a_cross_join()
    {
        var a = Block.Table("A", "a", "Id");
        var b = Block.Table("B", "b", "J");
        Block.Apply("OPENJSON", "f", b, "J");
        var c = Block.Table("C", "c", "Id");
        Block.Join(a, c, "Id", JoinKind.Full);
        Assert.Equal("FROM dbo.A AS a CROSS JOIN dbo.B AS b CROSS APPLY OPENJSON(b.J) AS f FULL JOIN dbo.C AS c ON c.Id = a.Id", From());
    }

    [Fact]
    public void Table_joined_to_apply_comes_after_it()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var p = Block.Table("Prices", "p", "Code");
        var r = Block.Apply("OPENJSON", "r", o, "Tags", columns: new[] { "Code" });
        Block.Join(r, p, "Code");
        Assert.Equal("FROM dbo.Orders AS o CROSS APPLY OPENJSON(o.Tags) AS r INNER JOIN dbo.Prices AS p ON p.Code = r.Code", From());
    }

    [Fact]
    public void Earlier_table_joined_to_apply_waits_for_it()
    {
        var a = Block.Table("A", "a", "Id", "J");
        var c = Block.Table("C", "c", "Id", "Code");
        var f = Block.Apply("OPENJSON", "f", a, "J", columns: new[] { "Code" });
        Block.Join(a, c, "Id");
        Block.Join(f, c, "Code");
        Assert.Equal("FROM dbo.A AS a CROSS APPLY OPENJSON(a.J) AS f INNER JOIN dbo.C AS c ON c.Id = a.Id AND c.Code = f.Code", From());
        Assert.Empty(FromPlan.For(Block).NotWritten);
    }

    [Fact]
    public void A_source_that_only_a_later_join_reaches_is_not_a_cross_join()
    {
        var a = Block.Table("A", "a", "Id");
        var b = Block.Table("B", "b", "Id", "J");
        var f = Block.Apply("OPENJSON", "f", b, "J");
        var t = Block.Table("T", "t", "Id");
        Block.Join(a, t, "Id");
        Block.Join(t, b, "Id");
        Assert.Equal(new[] { t, b, f }, FromPlan.For(Block).Steps.Select(s => s.Table));
    }

    [Fact]
    public void A_join_that_cannot_be_written_is_reported()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var r = Block.Apply("OPENJSON", "r", o, "Tags", columns: new[] { "Id" });
        var join = Block.Join(o, r, "Id");
        Assert.Equal(new[] { join }, FromPlan.For(Block).NotWritten);
        Assert.Equal("FROM dbo.Orders AS o CROSS APPLY OPENJSON(o.Tags) AS r", From());
    }

    [Fact]
    public void A_call_that_reads_a_later_subselect_comes_after_it()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var f = Block.Apply("OPENJSON", "f", o, "Tags", columns: new[] { "Code" });
        var s = Block.AddSource(_query.NewSubquery(Block), 0, 0);
        s.Apply = ApplyKind.Outer;
        _query.UpdateApply(Block, f, ApplyKind.Cross, Call("OPENJSON", new ColumnRef(s, "Items")), SourceColumns.All(f.Columns));
        Assert.Equal(new[] { s, f }, FromPlan.For(Block).Steps.Select(x => x.Table));
    }

    [Fact]
    public void A_subselect_between_a_call_and_the_subselect_that_it_reads_does_not_stop_the_plan()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var f = Block.Apply("OPENJSON", "f", o, "Tags", columns: new[] { "Code" });
        var s1 = Block.AddSource(_query.NewSubquery(Block), 0, 0);
        s1.Apply = ApplyKind.Cross;
        var s2 = Block.AddSource(_query.NewSubquery(Block), 0, 0);
        s2.Apply = ApplyKind.Cross;
        _query.UpdateApply(Block, f, ApplyKind.Cross, Call("OPENJSON", new ColumnRef(s2, "Items")), SourceColumns.All(f.Columns));
        Assert.Equal(new[] { s1, s2, f }, FromPlan.For(Block).Steps.Select(x => x.Table));
    }

    [Fact]
    public void A_new_apply_goes_after_the_joins_that_are_there()
    {
        var a = Block.Table("A", "a", "Id", "J");
        var b = Block.Table("B", "b", "Id");
        var c = Block.Table("C", "c", "Id");
        Block.Join(a, c, "Id", JoinKind.Full);
        Block.Join(c, b, "Id", JoinKind.Left);
        var before = From();
        Block.Apply("OPENJSON", "f", a, "J");
        Assert.Equal(before + " CROSS APPLY OPENJSON(a.J) AS f", From());
    }

    [Fact]
    public void Column_list_is_written()
    {
        var cte = _query.AddCte();
        _query.Rename(cte, "src");
        cte.RawSql = "SELECT Id, Id FROM dbo.Orders";
        cte.ColumnList = new[] { "Id", "Id2" };
        Block.AddSource(cte, 0, 0);
        Assert.StartsWith("WITH src (Id, Id2) AS ( SELECT Id, Id FROM dbo.Orders ) SELECT", Flat(SqlGenerator.Generate(_query)));
        Assert.StartsWith("src (Id, Id2) AS (", SqlGenerator.StepText(_query, FlowStage.Cte, cte));
    }
}
