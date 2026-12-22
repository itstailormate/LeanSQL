using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// The sources that a piece of SQL can use, by alias. This is the only place that matches a column reference to its source: for the
/// import, and for a call that the user types.
/// </summary>
internal sealed class Scope(QueryBlock block)
{
    private readonly Dictionary<string, BuilderTable> _byAlias = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<BuilderTable> _sources = new();

    public QueryBlock Block { get; } = block;

    public void Add(string alias, BuilderTable table)
    {
        _byAlias[alias] = table;
        _sources.Add(table);
    }

    public BuilderTable? Table(string alias) => _byAlias.GetValueOrDefault(alias);

    /// <summary>
    /// A column reference as a column of a source: by alias, or by the only source that has the column.
    /// A column with COLLATE is not the plain column (the COLLATE must stay). But if the caller
    /// keeps the COLLATE in a different way (<paramref name="ignoreCollation"/>), it is the plain column.
    /// </summary>
    public ColumnRef? Column(ScalarExpression e, bool ignoreCollation = false)
    {
        while (e is ParenthesisExpression p) e = p.Expression;
        if (e is not ColumnReferenceExpression { ColumnType: ColumnType.Regular, MultiPartIdentifier.Identifiers: { Count: > 0 } ids } reference)
            return null;
        if (reference.Collation != null && !ignoreCollation) return null;

        var name = ids[^1].Value;
        var source = ids.Count >= 2 ? Table(ids[^2].Value) : SourceWith(name);
        return source == null ? null : new ColumnRef(source, source.FindColumn(name)?.Name ?? name);
    }

    /// <summary>
    /// The source of a column without an alias. If no source has it, it can be a column of the only source, but only if the app
    /// could not read the columns of that source. If not, it can be a column of an outer query. Then the result is null.
    /// </summary>
    private BuilderTable? SourceWith(string column)
    {
        var having = _sources.Where(t => t.FindColumn(column) != null).ToList();
        if (having.Count > 0) return having.Count == 1 ? having[0] : null;
        return _sources is [var only] && !only.HasAllColumns ? only : null;
    }
}
