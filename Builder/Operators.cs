namespace LeanSQL.Builder;

/// <summary>A comparison operator that the dropdowns of the builder show.</summary>
public sealed record OperatorChoice(CompareOp Op, string Text);

/// <summary>An aggregate that the dropdowns of the builder show.</summary>
public sealed record AggregateChoice(Aggregate Agg, string Text);

public static class Operators
{
    /// <summary>True for the operators of a <see cref="SubqueryCondition"/>.</summary>
    public static bool NeedsSubquery(this CompareOp op) =>
        op is CompareOp.InSubquery or CompareOp.NotInSubquery or CompareOp.Exists or CompareOp.NotExists;

    /// <summary>A column compared with a column (join conditions).</summary>
    public static IReadOnlyList<OperatorChoice> ForColumns { get; } = new[]
    {
        new OperatorChoice(CompareOp.Equal, "="),
        new OperatorChoice(CompareOp.NotEqual, "≠"),
        new OperatorChoice(CompareOp.Less, "<"),
        new OperatorChoice(CompareOp.LessOrEqual, "≤"),
        new OperatorChoice(CompareOp.Greater, ">"),
        new OperatorChoice(CompareOp.GreaterOrEqual, "≥")
    };

    /// <summary>A column compared with a value (value conditions in joins, HAVING).</summary>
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

    /// <summary>WHERE filters: values, and also a subquery.</summary>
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

    /// <summary>Output columns. If one column has an aggregate, the query groups on all other columns.</summary>
    public static IReadOnlyList<AggregateChoice> ForOutputs(bool grouped) => grouped ? Grouped : Ungrouped;

    /// <summary>HAVING: an aggregate of the column, or the column itself (grouped).</summary>
    public static IReadOnlyList<AggregateChoice> ForHaving { get; } = Functions.Append(new AggregateChoice(Aggregate.None, "value")).ToArray();

    public static string AggregateText(Aggregate agg) => Functions.FirstOrDefault(f => f.Agg == agg)?.Text ?? "";
}
