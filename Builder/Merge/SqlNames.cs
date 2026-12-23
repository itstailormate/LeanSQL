using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>The new names for typed SQL.</summary>
/// <param name="Ctes">The CTEs that get a new name: old name, new name.</param>
/// <param name="Database">The database of the query.</param>
/// <param name="AddDatabase">True if all names must tell their database, because the SQL goes to a different one.</param>
/// <param name="Tables">Tables without a schema that must tell their database in all cases, because the other query has a CTE with that name.</param>
/// <param name="Schemas">The names that are certainly schemas: <see cref="DatabaseNames.SchemasIn"/>.</param>
internal sealed record NameRules(IReadOnlyDictionary<string, string> Ctes, string? Database, bool AddDatabase, IReadOnlySet<string> Tables,
    IReadOnlySet<string> Schemas);

/// <summary>
/// Changes the names of CTEs, tables and functions in the SQL that the user typed. It uses the positions from the T-SQL parser. Thus,
/// comments, texts in quotes and other names stay. A text that cannot contain one of the names is not parsed. Pure.
/// </summary>
internal static class SqlNames
{
    /// <summary>Changes all typed texts of the query. The names of the CTEs themselves stay, so call this before they change.</summary>
    /// <exception cref="ImportException">A text does not parse.</exception>
    public static void Rewrite(Query q, NameRules rules)
    {
        if (rules.Ctes.Count == 0 && !rules.AddDatabase && rules.Tables.Count == 0) return;

        var none = new HashSet<string>();
        var setup = SqlEdits.Apply(q.Variables.Setup, Edits(q.Variables.Setup, "", "", none, rules));
        if (setup != q.Variables.Setup) q.Variables.ChangeSetup(setup, q.Variables.LeftOutInSetup);

        foreach (var text in QueryTexts.Of(q).Where(t => t.IsWritten && t.Shape is not (SqlShape.CallPart or SqlShape.End)).ToList())
        {
            var visible = text.Block is { } block ? VisibleCtes(q, block) : none;
            SqlEdits.Change(text, (sql, before) => Edits(sql, before, "", visible, rules));
        }

        foreach (var block in q.AllBlocks().ToList())
            foreach (var table in block.Tables.Where(t => t.Call != null))
                RewriteCall(table, VisibleCtes(q, block), rules);
    }

    /// <summary>The CTEs that a block can read. A recursive CTE also reads itself.</summary>
    private static IReadOnlySet<string> VisibleCtes(Query q, QueryBlock block)
    {
        var top = Query.TopLevel(block);
        var ctes = top.Role == BlockRole.Cte ? q.CtesUsableIn(block).Append(top) : q.CtesUsableIn(block);
        return ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A call has parts that are columns of the boxes. The parser reads the full call, and each change goes to its own part.</summary>
    private static void RewriteCall(BuilderTable table, IReadOnlySet<string> visible, NameRules rules)
    {
        var call = table.Call!;
        var columns = call.AliasColumns.Count == 0 ? "" : $" ({string.Join(", ", call.AliasColumns.Select(SqlGenerator.Name))})";
        var edits = Edits(call.Text(), "SELECT 1 FROM ", $"\n AS x{columns}", visible, rules);
        if (edits.Count == 0) return;

        var start = 0;
        for (var i = 0; i < call.Parts.Count; i++)
        {
            var part = call.Parts[i];
            var length = part.Column is { } column ? SqlGenerator.Column(column).Length : part.Sql.Length;
            var own = edits.Where(e => e.Offset >= start && e.Offset + e.Length <= start + length)
                .Select(e => e with { Offset = e.Offset - start }).ToList();
            if (part.Column == null && own.Count > 0) table.RewriteCall(i, SqlEdits.Apply(part.Sql, own));
            start += length;
        }
    }

    // ───────────────────────────── positions ─────────────────────────────

    private static IReadOnlyList<SqlEdit> Edits(string sql, string before, string after, IReadOnlySet<string> visible, NameRules rules)
    {
        if (!CanContain(sql, rules)) return Array.Empty<SqlEdit>();
        var names = new Names(before.Length, visible, rules);
        SqlImport.Parse(before + sql + after).Accept(names);
        return names.All();
    }

    /// <summary>A fast look at the text, before the parser reads it. A name of a table comes after a FROM, and a schema comes before a dot.</summary>
    private static bool CanContain(string sql, NameRules rules) =>
        (rules.AddDatabase && (sql.Contains('.') || sql.Contains("FROM", StringComparison.OrdinalIgnoreCase))) ||
        rules.Ctes.Keys.Concat(rules.Tables).Any(n => sql.Contains(n, StringComparison.OrdinalIgnoreCase));

    private sealed class Names(int start, IReadOnlySet<string> visible, NameRules rules) : TSqlFragmentVisitor
    {
        private readonly List<SqlEdit> _edits = new();
        private readonly List<(string Schema, string Table)> _moved = new(); // tables without an alias that got a database
        private readonly List<IList<Identifier>> _prefixes = new();          // schema.table before a column

        /// <summary>The edits. A column with the name of its table, dbo.Orders.Id, needs the same database as the table.</summary>
        public IReadOnlyList<SqlEdit> All()
        {
            foreach (var prefix in _prefixes)
                if (_moved.Any(t => Same(t.Schema, prefix[0].Value) && Same(t.Table, prefix[1].Value)))
                    Insert(prefix[0].StartOffset, Database + ".");
            return _edits;
        }

        private string Database => SqlGenerator.Name(rules.Database!);

        public override void Visit(NamedTableReference node)
        {
            var name = node.SchemaObject;
            var table = name.BaseIdentifier;
            if (name.SchemaIdentifier == null && name.DatabaseIdentifier == null)
            {
                if (table.Value.StartsWith('#')) return;
                if (visible.Contains(table.Value))
                {
                    if (!rules.Ctes.TryGetValue(table.Value, out var renamed)) return;
                    // The old name becomes the alias. Thus, columns such as src.Id stay correct.
                    var alias = node.Alias == null ? " AS " + SqlGenerator.Name(table.Value) : "";
                    _edits.Add(new SqlEdit(table.StartOffset - start, table.FragmentLength, SqlGenerator.Name(renamed) + alias));
                    return;
                }
                if (rules.Database != null && (rules.AddDatabase || rules.Tables.Contains(table.Value))) Insert(name.StartOffset, Database + "..");
                return;
            }
            if (!AddDatabase(name)) return;
            if (node.Alias == null) _moved.Add((name.SchemaIdentifier!.Value, table.Value));
        }

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (!CallReader.IsXmlNodes(node.SchemaObject)) AddDatabase(node.SchemaObject);
        }

        public override void Visit(FullTextTableReference node) => AddDatabase(node.TableName);

        public override void Visit(SemanticTableReference node) => AddDatabase(node.TableName);

        public override void Visit(NextValueForExpression node) => AddDatabase(node.SequenceName);

        public override void Visit(FunctionCall node)
        {
            if (rules.AddDatabase && DatabaseNames.SchemaOf(node, rules.Schemas) is { } schema) Insert(schema.StartOffset, Database + ".");
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.MultiPartIdentifier?.Identifiers is { Count: 3 } parts) _prefixes.Add(parts);
        }

        public override void Visit(SelectStarExpression node)
        {
            if (node.Qualifier?.Identifiers is { Count: 2 } parts) _prefixes.Add(parts);
        }

        /// <summary>dbo.Orders → SalesDb.dbo.Orders. A name without a schema, or with a database, stays.</summary>
        private bool AddDatabase(SchemaObjectName name)
        {
            if (!rules.AddDatabase || name.SchemaIdentifier == null || name.DatabaseIdentifier != null) return false;
            Insert(name.StartOffset, Database + ".");
            return true;
        }

        private void Insert(int offset, string text) => _edits.Add(new SqlEdit(offset - start, 0, text));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
