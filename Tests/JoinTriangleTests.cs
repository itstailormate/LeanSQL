using LeanSQL.Builder;
using LeanSQL.Views.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Three sources, each joined to the two others: the joins of the last source go into one ON clause, which has one type.</summary>
public class JoinTriangleTests
{
    private readonly Query _query = new();
    private readonly BuilderTable _a, _b, _c;

    public JoinTriangleTests()
    {
        _a = Block.Table("A", "a", "Id", "X", "Y");
        _b = Block.Table("B", "b", "Id", "X", "Y");
        _c = Block.Table("C", "c", "Id", "X", "Y");
        Block.Join(_a, _b, "Id");
        Block.Join(_a, _c, "X");
    }

    private QueryBlock Block => _query.Parts[0];
    private string From => ImportCheck.Flat(SqlGenerator.FromText(_query, Block));

    private static ColumnCondition Or(BuilderTable left, BuilderTable right) =>
        new() { Left = new ColumnRef(left, "Id"), RightColumn = new ColumnRef(right, "Id"), Connector = "OR" };

    // ───────────────────────────── OR in one of the joins ─────────────────────────────

    [Fact]
    public void An_or_in_the_first_join_stays_in_its_group()
    {
        Block.JoinBetween(_a, _c)!.Conditions.Add(Or(_c, _a));
        Block.Join(_b, _c, "Y");
        Assert.EndsWith("INNER JOIN dbo.C AS c ON ( c.X = a.X OR c.Id = a.Id ) AND c.Y = b.Y", From);
    }

    [Fact]
    public void An_or_in_the_second_join_stays_in_its_group()
    {
        Block.Join(_b, _c, "Y").Conditions.Add(Or(_c, _b));
        Assert.EndsWith("INNER JOIN dbo.C AS c ON c.X = a.X AND ( c.Y = b.Y OR c.Id = b.Id )", From);
    }

    [Fact]
    public void An_or_in_the_only_join_gets_no_brackets()
    {
        Block.JoinBetween(_a, _c)!.Conditions.Add(Or(_c, _a));
        Assert.EndsWith("INNER JOIN dbo.C AS c ON c.X = a.X OR c.Id = a.Id", From);
    }

    // ───────────────────────────── one type for one ON clause ─────────────────────────────

    /// <summary>The same as a click on a line, a new type, and Apply. Returns the message on the canvas.</summary>
    private string? Edit(BuilderTable first, BuilderTable second, JoinKind kind)
    {
        var join = Block.JoinBetween(first, second)!.Clone();
        join.Kind = kind;
        Block.SetJoin(join);
        return BuilderNotes.SameType(FromPlan.ShareKind(Block, join));
    }

    [Theory]
    [InlineData(JoinKind.Left, "LEFT")]
    [InlineData(JoinKind.Right, "RIGHT")]
    [InlineData(JoinKind.Full, "FULL")]
    public void The_type_of_an_edited_join_goes_into_the_sql(JoinKind kind, string text)
    {
        Block.Join(_b, _c, "Y");
        Assert.Equal($"The join between a and c is now {text} too, because both joins share one ON clause.", Edit(_b, _c, kind));
        Assert.EndsWith($"{text} JOIN dbo.C AS c ON c.X = a.X AND c.Y = b.Y", From);
        Assert.Equal(kind, Block.JoinBetween(_a, _c)!.Kind);

        Assert.NotNull(Edit(_a, _c, JoinKind.Inner));
        Assert.EndsWith("INNER JOIN dbo.C AS c ON c.Y = b.Y AND c.X = a.X", From);
        Assert.Equal(JoinKind.Inner, Block.JoinBetween(_b, _c)!.Kind);
    }

    [Fact]
    public void The_type_is_mirrored_if_the_later_source_is_the_first_one_of_the_join()
    {
        Block.Join(_c, _b, "Y");
        Assert.Contains("is now LEFT too", Edit(_c, _b, JoinKind.Right)); // all rows of b
        Assert.Contains("LEFT JOIN dbo.C AS c", From);
        Assert.Equal(JoinKind.Left, Block.JoinBetween(_a, _c)!.Kind); // all rows of a

        Edit(_a, _c, JoinKind.Right);
        Assert.Equal(JoinKind.Left, Block.JoinBetween(_b, _c)!.Kind); // all rows of c
    }

    [Fact]
    public void A_join_with_its_own_on_clause_changes_alone()
    {
        Block.Join(_b, _c, "Y");
        Assert.Null(Edit(_a, _b, JoinKind.Left));
        Assert.All(new[] { (_a, _c), (_b, _c) }, j => Assert.Equal(JoinKind.Inner, Block.JoinBetween(j.Item1, j.Item2)!.Kind));
    }

    [Fact]
    public void An_edit_that_keeps_the_type_gives_no_message()
    {
        Block.Join(_b, _c, "Y");
        Assert.Null(Edit(_b, _c, JoinKind.Inner));
    }

    [Theory]
    [InlineData(false, JoinKind.Left)]
    [InlineData(true, JoinKind.Right)]
    public void A_new_join_starts_with_the_type_of_the_on_clause_that_it_goes_to(bool laterFirst, JoinKind expected)
    {
        Edit(_a, _c, JoinKind.Left);
        var draft = laterFirst ? new Join { First = _c, Second = _b } : new Join { First = _b, Second = _c };
        draft.Conditions.Add(new ColumnCondition { Left = new ColumnRef(_c, "Y"), RightColumn = new ColumnRef(_b, "Y") });
        Assert.Equal(expected, FromPlan.KindForNew(Block, draft));
        Assert.Equal(2, Block.Joins.Count); // the user did not apply it
    }

    [Fact]
    public void A_new_join_with_its_own_on_clause_starts_as_inner()
    {
        Edit(_a, _c, JoinKind.Left);
        var d = Block.Table("D", "d", "Id");
        Assert.Equal(JoinKind.Inner, FromPlan.KindForNew(Block, new Join { First = _c, Second = d }));
    }
}
