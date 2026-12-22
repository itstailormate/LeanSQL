namespace LeanSQL.Builder;

/// <summary>How a source is in the FROM clause: joined (None), CROSS APPLY, or OUTER APPLY.</summary>
public enum ApplyKind { None, Cross, Outer }

/// <summary>
/// A part of the text of a call. If <paramref name="Column"/> is set, the part is a column of a different source, and the
/// SQL uses the current alias of that source. If not, the part is SQL as written.
/// </summary>
public sealed record CallPart(string Sql, ColumnRef? Column = null);

/// <summary>
/// The right side of an APPLY that is not a subselect: OPENJSON(…) WITH (…), STRING_SPLIT(…), a table function, or VALUES.
/// The text stays as written, but its column references follow the sources on the canvas.
/// </summary>
/// <param name="Name">The name for the box, for example "OPENJSON" or "dbo.LinesOf".</param>
/// <param name="AliasColumns">The column names after the alias: AS v (Kind, Amount). Empty if there are no names.</param>
public sealed record SourceCall(string Name, IReadOnlyList<CallPart> Parts, IReadOnlyList<string> AliasColumns)
{
    /// <summary>The sources that the call reads. Each source is in the list one time.</summary>
    public IEnumerable<BuilderTable> Reads => Parts.Where(p => p.Column != null).Select(p => p.Column!.Table).Distinct();

    /// <summary>The SQL of the call, without its alias.</summary>
    public string Text() => string.Concat(Parts.Select(p => p.Column is { } column ? SqlGenerator.Column(column) : p.Sql));
}
