using LeanSQL.Builder;
using LeanSQL.Views.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>A sort stays if SQL Server permits it. If it must go, the canvas gives the reason.</summary>
public class SortLossTests
{
    private readonly Query _query = new();
    private readonly BuilderTable _orders;
    private readonly List<LostSort> _lost = new(); // the canvas collects them until the next redraw

    public SortLossTests()
    {
        _query.SortsLost += _lost.AddRange;
        _orders = Block.Table("Orders", "o", "Id", "Created", "Total");
        Tick("Id");
        Tick("Created");
        Block.UseTop = true;
        Block.TopValue = "10";
    }

    private QueryBlock Block => _query.Parts[0];
    private string Sql => ImportCheck.Flat(SqlGenerator.Generate(_query));
    private string? Note => BuilderNotes.LostSorts(_query, _lost);

    private void Tick(string column, bool selected = true) => Block.SetSelected(_orders, column, selected);

    private void SortBy(string column) =>
        _query.OrderBy.Add(new SortItem { Output = Block.OutputFor(_orders, column), Column = Block.IsSelected(_orders, column) ? null : new ColumnRef(_orders, column) });

    private void Distinct()
    {
        Block.Distinct = true;
        _query.NotifyChanged();
    }

    [Fact]
    public void Without_its_tick_a_column_can_still_sort()
    {
        SortBy("Created");
        Tick("Created", false);
        Assert.EndsWith("FROM dbo.Orders AS o ORDER BY o.Created;", Sql);
        Assert.Null(Note);
    }

    [Fact]
    public void A_sort_by_a_column_that_the_result_shows_stays_with_distinct()
    {
        SortBy("Created");
        Tick("Created", false);
        Tick("Created");
        Distinct();
        Assert.EndsWith("ORDER BY Created;", Sql);
        Assert.Null(Note);
    }

    [Fact]
    public void Distinct_tells_why_the_sort_goes()
    {
        SortBy("Total");
        Distinct();
        Assert.DoesNotContain("ORDER BY", Sql);
        Assert.Equal("The sort by o.Total is removed, because a DISTINCT query can only sort by what it returns. TOP now takes any rows.", Note);
    }

    [Fact]
    public void Without_the_tick_in_a_distinct_query_the_sort_goes()
    {
        SortBy("Created");
        Distinct();
        Assert.Null(Note);
        Tick("Created", false);
        Assert.StartsWith("The sort by Created is removed, because a DISTINCT query", Note);
    }

    [Fact]
    public void An_aggregate_tells_why_the_sort_goes()
    {
        SortBy("Total");
        Block.Outputs[0].Agg = Aggregate.Count;
        _query.NotifyChanged();
        Assert.StartsWith("The sort by o.Total is removed, because a grouped query can't sort by a column that it doesn't group by.", Note);
    }

    [Fact]
    public void A_second_part_tells_why_the_sort_goes()
    {
        SortBy("Total");
        _query.AddPart();
        Assert.Equal("The sort by o.Total is removed, because a query with more than one part can only sort by what it returns. " +
                     "TOP now takes any rows.", Note);
        Assert.Null(BuilderNotes.SortOfAllParts(_query));
    }

    [Fact]
    public void A_second_part_with_a_sort_that_stays_tells_about_top()
    {
        SortBy("Created");
        _query.AddPart();
        Assert.Null(Note);
        Assert.Equal("The sort is now for all parts. TOP of part 1 takes any rows.", BuilderNotes.SortOfAllParts(_query));
        Block.UseTop = false;
        Assert.Null(BuilderNotes.SortOfAllParts(_query));
    }

    [Fact]
    public void Without_top_there_is_no_text_about_top()
    {
        Block.UseTop = false;
        SortBy("Total");
        Distinct();
        Assert.EndsWith("what it returns.", Note);
    }

    [Fact]
    public void With_a_sort_that_stays_top_does_not_take_any_rows()
    {
        SortBy("Total");
        SortBy("Id");
        Distinct();
        Assert.EndsWith("ORDER BY Id;", Sql);
        Assert.EndsWith("what it returns.", Note);
    }

    [Fact]
    public void Two_changes_before_a_redraw_give_both_sorts()
    {
        SortBy("Total");
        SortBy("Created");
        Distinct();
        Tick("Created", false);
        Assert.StartsWith("The sort by o.Total, Created is removed, because a DISTINCT query", Note);
    }

    [Fact]
    public void A_column_or_a_formatted_text_that_is_gone_is_the_reason()
    {
        Block.Outputs[1].Steps.Add(new FormatStep { Kind = FormatKind.Convert, Type = "nvarchar(10)", Style = "104" });
        SortBy("Created");
        Tick("Created", false); // the order of the text is not the order of the column
        Assert.StartsWith("The sort by Created is removed, because that column is gone.", Note);

        _lost.Clear();
        SortBy("Total");
        Block.RemoveTable(_orders);
        Assert.StartsWith("The sort by o.Total is removed, because that column is gone.", Note);
    }
}
