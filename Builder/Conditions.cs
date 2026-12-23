namespace LeanSQL.Builder;

public enum CompareOp
{
    Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual, Like, NotLike, In, NotIn, Between, IsNull, IsNotNull,
    InSubquery, NotInSubquery, Exists, NotExists
}

/// <summary>
/// A condition in the ON clause of a join, in WHERE, in HAVING, or in a WHEN part of a CASE column. There are three types:
/// a column comparison, a subquery (IN / EXISTS), and SQL as written.
/// </summary>
public abstract class Condition
{
    /// <summary>AND or OR before this condition. The first condition ignores this value.</summary>
    public string Connector { get; set; } = "AND";

    /// <summary>
    /// The columns that the condition uses. If one of them goes (for example, because the user removes its table), the condition
    /// also goes.
    /// </summary>
    public abstract IEnumerable<ColumnRef> UsedColumns { get; }

    public abstract Condition Clone();
}

/// <summary>A column (or its aggregate) compared with a value or with a different column.</summary>
public sealed class ColumnCondition : Condition
{
    public required ColumnRef Left { get; set; }

    /// <summary>Only for HAVING: compare an aggregate of <see cref="Left"/>, for example COUNT(a.Id) &gt; 10.</summary>
    public Aggregate Agg { get; set; }

    /// <summary>The operator. The operators with a subselect are not permitted here: refer to <see cref="SubqueryCondition"/>.</summary>
    public CompareOp Op { get; set; } = CompareOp.Equal;

    /// <summary>Compare with a different column. If this is null, the comparison uses <see cref="Value"/>.</summary>
    public ColumnRef? RightColumn { get; set; }

    /// <summary>A literal (the column type sets the quotes), a comma list for IN, or "=expression" for raw SQL.</summary>
    public string Value { get; set; } = "";

    /// <summary>The upper limit for BETWEEN.</summary>
    public string Value2 { get; set; } = "";

    /// <summary>COLLATE for a comparison of two columns. The SQL puts it after the right column. Empty if there is no collation.</summary>
    public string Collation { get; set; } = "";

    public bool ComparesColumns => RightColumn != null;

    public override IEnumerable<ColumnRef> UsedColumns => RightColumn is { } right ? new[] { Left, right } : new[] { Left };

    public override ColumnCondition Clone() => (ColumnCondition)MemberwiseClone();
}

/// <summary>"column IN (SELECT …)" or "EXISTS (SELECT …)", with or without NOT. Only for WHERE.</summary>
public sealed class SubqueryCondition : Condition
{
    /// <summary>The column that IN compares. Null for EXISTS, which does not compare a column.</summary>
    public ColumnRef? Column { get; set; }

    public bool Not { get; init; }

    public required QueryBlock Subquery { get; init; }

    public CompareOp Op => Column == null
        ? Not ? CompareOp.NotExists : CompareOp.Exists
        : Not ? CompareOp.NotInSubquery : CompareOp.InSubquery;

    public override IEnumerable<ColumnRef> UsedColumns => Column is { } column ? new[] { column } : Array.Empty<ColumnRef>();

    public override SubqueryCondition Clone() => (SubqueryCondition)MemberwiseClone();
}

/// <summary>
/// A condition as SQL, used without a change. The user typed it, or the import kept it because the builder cannot show
/// it (for example, a function on the left side, or an OR group in parentheses).
/// </summary>
public sealed class SqlCondition : Condition
{
    public required string Sql { get; set; }

    /// <summary>
    /// Always empty: the builder does not read the SQL. Thus, the condition stays when the user removes a table, and the
    /// user decides what to do with it.
    /// </summary>
    public override IEnumerable<ColumnRef> UsedColumns => Array.Empty<ColumnRef>();

    public override SqlCondition Clone() => (SqlCondition)MemberwiseClone();
}
