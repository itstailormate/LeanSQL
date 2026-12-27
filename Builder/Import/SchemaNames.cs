using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The schema of a column in the SQL. <paramref name="Source"/> is the position of its table in the FROM clause.</summary>
internal readonly record struct SchemaText(int Start, int End, int Source);

/// <summary>
/// The columns of one SELECT, and of the SELECTs in it, that have the schema of their table: dbo.Orders.Id. The builder gives each
/// source an alias, and then SQL Server does not accept the schema. Thus, the import removes it, but not in a text that also has the
/// FROM clause of that table.
/// </summary>
internal sealed class SchemaNames : ColumnUses
{
    private readonly List<(string Name, SchemaObjectName? Table, int At)> _sources = new(); // the table is null if the source has an alias
    private readonly List<(int Start, int End)> _selects = new();
    private readonly List<IReadOnlyList<Identifier>> _stars = new();

    private SchemaNames() { }

    public static SchemaNames In(QuerySpecification select)
    {
        var names = new SchemaNames();
        select.Accept(names);
        return names;
    }

    /// <summary>The names of the tables before the columns, if they have more than one part.</summary>
    private IEnumerable<IReadOnlyList<Identifier>> Uses => Found.Where(c => c.MultiPartIdentifier != null)
        .Select(c => (IReadOnlyList<Identifier>)c.MultiPartIdentifier.Identifiers.SkipLast(1).ToList())
        .Concat(_stars).Where(ids => ids.Count > 1);

    /// <summary>The text to remove, and the position of its table: the "dbo." of each dbo.Orders.Id.</summary>
    public IEnumerable<SchemaText> Schemas => Uses.Select(ids => new SchemaText(ids[0].StartOffset, ids[^1].StartOffset, SourceOf(ids)));

    /// <summary>The position of the table that the name means: the one of the nearest SELECT around it. If there is none, it is -1.</summary>
    private int SourceOf(IReadOnlyList<Identifier> ids)
    {
        var at = ids[0].StartOffset;
        return _sources.Where(s => s.Name.IsSameName(ids[^1].Value))
            .Select(s => (s.At, Select: SelectAt(s.At)))
            .Where(s => s.Select.Start <= at && at < s.Select.End)
            .OrderByDescending(s => s.Select.Start).Select(s => s.At).FirstOrDefault(-1);
    }

    private (int Start, int End) SelectAt(int position) => _selects.Where(s => s.Start <= position && position < s.End).MaxBy(s => s.Start);

    /// <summary>True if a column needs its schema, because a different source has the same name.</summary>
    public bool AreNecessary => Uses.Any(ids =>
    {
        var same = _sources.Where(s => s.Name.IsSameName(ids[^1].Value)).ToList();
        return same.Any(s => !Fits(s.Table, ids)) || same.Select(s => FullName(s.Table!)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
    });

    /// <summary>True if the name can be the name of this table. A part that the FROM clause does not give can be all things.</summary>
    private static bool Fits(SchemaObjectName? table, IReadOnlyList<Identifier> ids) =>
        table != null && IsSame(table.SchemaIdentifier, ids[^2]) && (ids.Count < 3 || IsSame(table.DatabaseIdentifier, ids[^3]));

    private static bool IsSame(Identifier? a, Identifier b) => string.IsNullOrEmpty(a?.Value) || b.Value.Length == 0 || a.Value.IsSameName(b.Value);

    private static string FullName(SchemaObjectName table) => string.Join(".", table.Identifiers.Select(i => i.Value));

    public override void Visit(QuerySpecification node) => _selects.Add((node.StartOffset, node.StartOffset + node.FragmentLength));

    public override void Visit(TableReferenceWithAlias node)
    {
        if (node.Alias != null) _sources.Add((node.Alias.Value, null, node.StartOffset));
        else if (node is NamedTableReference { SchemaObject: { BaseIdentifier: { } name } table }) _sources.Add((name.Value, table, node.StartOffset));
    }

    public override void Visit(SelectStarExpression node)
    {
        if (node.Qualifier != null) _stars.Add(node.Qualifier.Identifiers.ToList());
    }
}
