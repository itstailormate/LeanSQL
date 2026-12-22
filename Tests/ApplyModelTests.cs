using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Views.Builder;
using Xunit;
using static LeanSQL.Tests.ApplySamples;

namespace LeanSQL.Tests;

/// <summary>An APPLY in the model: what it reads, what goes with it, and what it can join to.</summary>
public class ApplyModelTests
{
    private readonly Query _query = new();

    private QueryBlock Block => _query.Parts[0];

    [Fact]
    public void Rename_of_a_source_changes_the_call()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var t = Block.Apply("OPENJSON", "t", o, "Tags");
        Assert.True(Block.RenameAlias(o, "ord"));
        Assert.Equal("OPENJSON(ord.Tags)", t.Call!.Text());
        Assert.Equal(SourceKind.Function, t.Kind);
        Assert.Equal("OPENJSON", t.DisplayName);
    }

    [Fact]
    public void Remove_of_a_source_removes_the_calls_that_read_it()
    {
        var c = Block.Table("Customers", "c", "Id");
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var a = Block.Apply("OPENJSON", "a", o, "Tags", columns: new[] { "Items" });
        var b = Block.Apply("OPENJSON", "b", a, "Items", columns: new[] { "Code" });
        Block.SetSelected(c, "Id", true);
        Block.SetSelected(b, "Code", true);
        Block.Filters.Add(new ColumnCondition { Left = new ColumnRef(a, "Items"), Op = CompareOp.IsNotNull });

        Assert.Equal(new[] { a, b }, Block.RemoveTable(o));
        Assert.Equal(new[] { c }, Block.Tables);
        Assert.Equal(c, Assert.Single(Block.Outputs).Ref!.Table);
        Assert.Empty(Block.Filters);
    }

    [Fact]
    public void Removing_a_call_leaves_its_source()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var a = Block.Apply("OPENJSON", "a", o, "Tags");
        Assert.Empty(Block.RemoveTable(a));
        Assert.Equal(new[] { o }, Block.Tables);
    }

    [Fact]
    public void A_call_cannot_join_to_a_source_that_it_reads()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var a = Block.Apply("OPENJSON", "a", o, "Tags", columns: new[] { "Items" });
        var b = Block.Apply("OPENJSON", "b", a, "Items", columns: new[] { "Code" });
        var p = Block.Table("Prices", "p", "Code");
        Assert.False(Block.CanJoin(a, o));
        Assert.False(Block.CanJoin(o, b)); // through a
        Assert.False(Block.CanJoin(a, b));
        Assert.True(Block.CanJoin(b, p));
        Assert.True(Block.CanJoin(o, p));
    }

    [Fact]
    public void A_subselect_with_apply_joins_only_to_the_sources_after_it()
    {
        var o = Block.Table("Orders", "o", "Id");
        var s = Block.AddSource(_query.NewSubquery(Block), 0, 0);
        s.Apply = ApplyKind.Outer;
        var p = Block.Table("Prices", "p", "Id");
        Assert.False(Block.CanJoin(o, s));
        Assert.True(Block.CanJoin(s, p));
    }

    [Fact]
    public void Column_list_names_the_columns_of_a_cte()
    {
        var cte = _query.AddCte();
        cte.RawSql = "SELECT Id, Id FROM dbo.Orders";
        cte.ColumnList = new[] { "A", "B" };
        Assert.Equal(new[] { "A", "B" }, cte.ResultColumns().Select(c => c.Name));
    }

    // ───────────────────────────── edits ─────────────────────────────

    [Fact]
    public void An_edit_keeps_the_items_on_columns_that_still_exist()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var r = Block.Apply("OPENJSON", "r", o, "Tags", columns: new[] { "Code", "Price", "Items" });
        var i = Block.Apply("OPENJSON", "i", r, "Items");
        var p = Block.Table("Prices", "p", "Code", "Price");
        Block.SetSelected(r, "Code", true);
        Block.SetSelected(r, "Price", true);
        Block.Filters.Add(new ColumnCondition { Left = new ColumnRef(r, "Price"), Op = CompareOp.IsNotNull });
        Block.Join(r, p, "Price");

        var change = _query.UpdateApply(Block, r, ApplyKind.Outer, r.Call!, All(Col("Code")));
        Assert.Equal(3, change.Removed);
        Assert.Equal(new[] { i }, change.Broken);
        Assert.Equal("Code", Assert.Single(Block.Outputs).Ref!.Column);
        Assert.Empty(Block.Filters);
        Assert.Empty(Block.Joins);
        Assert.Equal(ApplyKind.Outer, r.Apply);
    }

    [Fact]
    public void An_edit_removes_the_sorts_on_columns_that_are_gone()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var r = Block.Apply("dbo.F", "r", o, "Tags", columns: new[] { "Code", "Price" });
        _query.OrderBy.Add(new SortItem { Column = new ColumnRef(r, "Price") });
        _query.OrderBy.Add(new SortItem { Column = new ColumnRef(r, "Code") });

        _query.UpdateApply(Block, r, ApplyKind.Cross, r.Call!, SourceColumns.Some(Array.Empty<BuilderColumn>()));
        Assert.Equal(2, _query.OrderBy.Count); // not known: all of them stay

        _query.UpdateApply(Block, r, ApplyKind.Cross, r.Call!, All(Col("Code")));
        Assert.Equal("Code", Assert.Single(_query.OrderBy).Column!.Column);
    }

    [Fact]
    public void An_edit_without_known_columns_removes_nothing()
    {
        var o = Block.Table("Orders", "o", "Id", "Tags");
        var r = Block.Apply("dbo.F", "r", o, "Tags", columns: new[] { "Code" });
        Block.SetSelected(r, "Code", true);
        Assert.Equal(0, _query.UpdateApply(Block, r, ApplyKind.Cross, r.Call!, SourceColumns.Some(Array.Empty<BuilderColumn>())).Removed);
        Assert.Single(Block.Outputs);
    }

    [Fact]
    public void A_subselect_that_becomes_an_apply_loses_its_joins_and_goes_last()
    {
        var s = Block.AddSource(_query.NewSubquery(Block), 0, 0);
        var o = Block.Table("Orders", "o", "Id");
        Block.Join(s, o, "Id");
        Block.SetApply(s, ApplyKind.Cross);
        Assert.Empty(Block.Joins);
        Assert.Equal(new[] { o, s }, Block.Tables);

        var p = Block.Table("Prices", "p", "Id");
        Block.Join(s, p, "Id");
        Block.SetApply(s, ApplyKind.Outer); // only the type of the APPLY changes
        Assert.Single(Block.Joins);
        Assert.Equal(new[] { o, s, p }, Block.Tables);
    }

    [Theory]
    [InlineData("SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = o.Id", true)]
    [InlineData("SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = [o].Id", true)]
    [InlineData("SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = foo.Id", false)]
    [InlineData("SELECT o.Id FROM dbo.Orders AS o WHERE o.Id = 1", false)] // its own source
    [InlineData("SELECT o.* FROM dbo.Lines l", true)]
    [InlineData("SELECT t.c.value('.', 'int') AS V FROM o.Payload.nodes('/a') AS t (c)", true)]
    [InlineData("SELECT l.Id, 'o.Id' AS T FROM dbo.Lines l -- not o.Id", false)] // text and comments do not count
    [InlineData("SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = o.", false)] // not complete
    public void Alias_in_the_text_of_a_subselect(string sql, bool uses) => Assert.Equal(uses, AliasUse.Uses(sql, "o"));

    // ───────────────────────────── removals and their notes ─────────────────────────────

    [Fact]
    public void A_removed_cte_names_the_calls_and_the_subselects_that_used_it()
    {
        var cte = _query.AddCte();
        _query.Rename(cte, "src");
        cte.RawSql = "SELECT 1 AS Id, '[]' AS Payload";
        cte.RawColumns = new[] { Col("Id"), Col("Payload") };
        var o = Block.Table("Orders", "o", "Id");
        var src = Block.AddSource(cte, 0, 0);
        Block.RenameAlias(src, "src");
        Block.Apply("OPENJSON", "r", src, "Payload");
        var sub = _query.NewSubquery(Block);
        _query.Rename(sub, "l");
        sub.RawSql = "SELECT TOP 1 x.Id FROM dbo.Lines x WHERE x.OrderId = src.Id ORDER BY x.Id";
        Block.AddSource(sub, 0, 0).Apply = ApplyKind.Outer;

        var removal = _query.RemoveCte(cte);
        Assert.Equal("Also removed: r, because it reads from src.", BuilderNotes.Removed(removal));
        Assert.Equal("l still uses src, which is no longer there.", BuilderNotes.StillUsed(_query, removal));
        Assert.Equal(o, Block.Tables[0]);
    }

    [Fact]
    public void A_removal_without_effects_has_no_note()
    {
        Block.Table("Orders", "o", "Id");
        var removal = _query.RemoveSource(Block, Block.Table("Customers", "c", "Id"));
        Assert.Null(BuilderNotes.Join(BuilderNotes.Removed(removal), BuilderNotes.StillUsed(_query, removal)));
    }

    [Fact]
    public void A_removed_source_also_goes_from_the_joins_of_other_sources()
    {
        var a = Block.Table("A", "a", "Id");
        var b = Block.Table("B", "b", "Id");
        var c = Block.Table("C", "c", "Id");
        Block.Join(a, b, "Id");
        Block.Join(a, c, "Id").Conditions.Add(new ColumnCondition { Left = new ColumnRef(c, "Id"), RightColumn = new ColumnRef(b, "Id") });
        Block.RemoveTable(b);
        Assert.Single(Assert.Single(Block.Joins).Conditions);
    }
}
