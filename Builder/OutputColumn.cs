namespace LeanSQL.Builder;

public enum Aggregate { None, Count, CountDistinct, Sum, Avg, Min, Max }

/// <summary>One "WHEN conditions THEN result" part of a CASE column.</summary>
public sealed class CaseLeg
{
    /// <summary>The AND or OR of each condition joins the conditions. The app ignores the AND or OR of the first condition.</summary>
    public List<ColumnCondition> When { get; init; } = new();

    /// <summary>
    /// The result. Type it the same as a filter value: the app puts text in quotes, numbers and NULL stay as typed, and
    /// "=expr" is SQL.
    /// </summary>
    public string Then { get; set; } = "";

    public CaseLeg Clone() => new() { When = When.Select(c => c.Clone()).ToList(), Then = Then };
}

/// <summary>CASE WHEN … THEN … [WHEN …] [ELSE …] END.</summary>
public sealed class CaseExpression
{
    public List<CaseLeg> Legs { get; init; } = new();

    /// <summary>The result if no part matches. If this is empty, there is no ELSE (the result is NULL).</summary>
    public string Else { get; set; } = "";

    public CaseExpression Clone() => new() { Legs = Legs.Select(l => l.Clone()).ToList(), Else = Else };
}

/// <summary>
/// A column in the SELECT list, in the order of the display. It is a source column (<see cref="Ref"/>), a CASE
/// column (<see cref="Case"/>), or a calculated expression (<see cref="Expression"/>).
/// </summary>
public sealed class OutputColumn
{
    /// <summary>The source column. Null for CASE columns and calculated columns.</summary>
    public ColumnRef? Ref { get; init; }

    /// <summary>A CASE column. The user edits it in a separate dialog.</summary>
    public CaseExpression? Case { get; set; }

    /// <summary>The SQL that the user typed for a calculated column, for example ISNULL(r.FirstName, '').</summary>
    public string Expression { get; set; } = "";

    public Aggregate Agg { get; set; }

    /// <summary>The formatting steps (CONVERT, COALESCE, YEAR, …). The app applies them to the value before an aggregate.</summary>
    public List<FormatStep> Steps { get; init; } = new();

    /// <summary>The optional "AS" name that the user typed.</summary>
    public string? Alias { get; set; }

    public bool IsCalculated => Ref == null && Case == null;

    /// <summary>The kind of a calculated column. The app needs it many times for each edit, thus it keeps the last answer.</summary>
    internal ExpressionKind Kind
    {
        get
        {
            if (_kind.Expression != Expression) _kind = (Expression, ExpressionKinds.Of(Expression));
            return _kind.Kind;
        }
    }

    private (string? Expression, ExpressionKind Kind) _kind;

    /// <summary>The column is an aggregate, or its SQL has one.</summary>
    public bool IsAggregate => Agg != Aggregate.None || (IsCalculated && Kind == ExpressionKind.Aggregate);

    /// <summary>A grouped query must have the column in its GROUP BY.</summary>
    public bool IsGroupKey => Agg == Aggregate.None && (!IsCalculated || Kind == ExpressionKind.Value);

    /// <summary>A source column without an aggregate and without formatting. Only such an output sorts the same as its source column.</summary>
    public bool IsPlainColumn => Ref != null && Agg == Aggregate.None && Steps.Count == 0;
}
