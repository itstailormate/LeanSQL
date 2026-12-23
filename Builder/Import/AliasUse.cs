using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// Finds the subselects that use the alias of an outer source in their SQL. The builder does not change that SQL when the
/// user renames or removes the source. Thus, the app tells the user.
/// </summary>
public static class AliasUse
{
    /// <summary>The names of the subselects with APPLY in <paramref name="block"/> that use <paramref name="alias"/>.</summary>
    public static IReadOnlyList<string> InSubselects(Query q, QueryBlock block, string alias) =>
        block.Tables
            .Where(t => t.Apply != ApplyKind.None && t.Block != null && Uses(SqlGenerator.Block(q, t.Block), alias))
            .Select(t => t.Name)
            .ToList();

    /// <summary>
    /// True if the SQL uses a column of <paramref name="alias"/>, and has no source of its own with that name. False if the SQL does
    /// not parse, for example because the user did not complete it.
    /// </summary>
    public static bool Uses(string sql, string alias) => ColumnOf(sql, alias) != null;

    /// <summary>The first column of <paramref name="alias"/> that the SQL uses, for example "o.Total". Null if there is none.</summary>
    public static string? ColumnOf(string sql, string alias)
    {
        var names = new Names();
        try { SqlImport.Parse(sql).Accept(names); }
        catch (ImportException) { return null; }
        return names.Own.Contains(alias) ? null : names.Used.GetValueOrDefault(alias);
    }

    private sealed class Names : TSqlFragmentVisitor
    {
        /// <summary>The names in front of the columns ("o" of o.Id, o.* and o.Payload.nodes(…)), with the first column of each.</summary>
        public Dictionary<string, string> Used { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The names of the sources in the SQL.</summary>
        public HashSet<string> Own { get; } = new(StringComparer.OrdinalIgnoreCase);

        private void Use(MultiPartIdentifier? name, int fromEnd)
        {
            if (name == null || name.Identifiers.Count < fromEnd) return;
            var source = name.Identifiers[^fromEnd].Value;
            Used.TryAdd(source, $"{source}.{(fromEnd == 1 ? "*" : name.Identifiers[^(fromEnd - 1)].Value)}");
        }

        public override void Visit(ColumnReferenceExpression node) => Use(node.MultiPartIdentifier, 2);
        public override void Visit(SelectStarExpression node) => Use(node.Qualifier, 1);
        public override void Visit(MultiPartIdentifierCallTarget node) => Use(node.MultiPartIdentifier, 2);

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (CallReader.IsXmlNodes(node.SchemaObject)) Use(node.SchemaObject, 3);
            base.Visit(node);
        }

        public override void Visit(NamedTableReference node)
        {
            if (node.Alias == null) Own.Add(node.SchemaObject.BaseIdentifier.Value);
            base.Visit(node);
        }

        public override void Visit(TableReferenceWithAlias node)
        {
            if (node.Alias != null) Own.Add(node.Alias.Value);
        }
    }
}
