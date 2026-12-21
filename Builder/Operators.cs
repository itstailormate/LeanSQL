namespace LeanSQL.Builder;

/// <summary>A comparison operator as offered in the builder's dropdowns.</summary>
public sealed record OperatorChoice(CompareOp Op, string Text);

/// <summary>An aggregate as offered in the builder's dropdowns.</summary>
public sealed record AggregateChoice(Aggregate Agg, string Text);

public static class Operators
{
    /// <summary>Column compared with a column (join conditions).</summary>
    public static IReadOnlyList<OperatorChoice> ForColumns { get; } = new[]
    {
        new OperatorChoice(CompareOp.Equal, "="),
        new OperatorChoice(CompareOp.NotEqual, "≠"),
        new OperatorChoice(CompareOp.Less, "<"),
        new OperatorChoice(CompareOp.LessOrEqual, "≤"),
        new OperatorChoice(CompareOp.Greater, ">"),
        new OperatorChoice(CompareOp.GreaterOrEqual, "≥")
    };

    /// <summary>Column compared with a value (value conditions in joins, HAVING).</summary>
    public static IReadOnlyList<OperatorChoice> ForValues { get; } = ForColumns.Concat(new[]
    {
        new OperatorChoice(CompareOp.Like, "LIKE"),
        new OperatorChoice(CompareOp.NotLike, "NOT LIKE"),
        new OperatorChoice(CompareOp.In, "IN (list)"),
        new OperatorChoice(CompareOp.NotIn, "NOT IN (list)"),
        new OperatorChoice(CompareOp.Between, "BETWEEN"),
        new OperatorChoice(CompareOp.IsNull, "IS NULL"),
        new OperatorChoice(CompareOp.IsNotNull, "IS NOT NULL")
    }).ToArray();

    /// <summary>WHERE filters: values, plus a subquery.</summary>
    public static IReadOnlyList<OperatorChoice> ForFilters { get; } = ForValues.Concat(new[]
    {
        new OperatorChoice(CompareOp.InSubquery, "IN (subselect)"),
        new OperatorChoice(CompareOp.NotInSubquery, "NOT IN (subselect)"),
        new OperatorChoice(CompareOp.Exists, "EXISTS (subselect)"),
        new OperatorChoice(CompareOp.NotExists, "NOT EXISTS (subselect)")
    }).ToArray();

    private static readonly AggregateChoice[] Functions =
    {
        new(Aggregate.Count, "COUNT"),
        new(Aggregate.CountDistinct, "COUNT DISTINCT"),
        new(Aggregate.Sum, "SUM"),
        new(Aggregate.Avg, "AVG"),
        new(Aggregate.Min, "MIN"),
        new(Aggregate.Max, "MAX")
    };

    private static readonly IReadOnlyList<AggregateChoice> Ungrouped = Functions.Prepend(new AggregateChoice(Aggregate.None, "—")).ToArray();
    private static readonly IReadOnlyList<AggregateChoice> Grouped = Functions.Prepend(new AggregateChoice(Aggregate.None, "Group")).ToArray();

    /// <summary>Output columns: once anything is aggregated, the other columns are grouped on.</summary>
    public static IReadOnlyList<AggregateChoice> ForOutputs(bool grouped) => grouped ? Grouped : Ungrouped;

    /// <summary>HAVING: an aggregate of the column, or the (grouped) column itself.</summary>
    public static IReadOnlyList<AggregateChoice> ForHaving { get; } = Functions.Append(new AggregateChoice(Aggregate.None, "value")).ToArray();

    public static string AggregateText(Aggregate agg) => Functions.FirstOrDefault(f => f.Agg == agg)?.Text ?? "";
}
