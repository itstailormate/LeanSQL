using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The query turned into a builder model, and what had to be kept as written.</summary>
public sealed record ImportResult(Query Query, IReadOnlyList<string> Notes);

/// <summary>The SQL can't be opened in the builder at all (a syntax error, or not a SELECT).</summary>
public sealed class ImportException(string message) : Exception(message);

/// <summary>
/// Opens existing SQL in the query builder: parses it with Microsoft's T-SQL parser (ScriptDom)
/// and maps it onto <see cref="Query"/>. Whatever the builder can't show is kept as written, at the
/// smallest level that keeps its meaning (a condition, a column, a sort, a whole SELECT).
/// </summary>
public static partial class SqlImport
{
    /// <summary>
    /// The text of the statement at <paramref name="caret"/> (or the last one before it), with the
    /// comments just above it, where the builder writes its layout line.
    /// </summary>
    public static string StatementAt(string script, int caret)
    {
        var statements = Parse(script).Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count == 0) throw new ImportException("There's no query here to open.");
        var index = statements.FindLastIndex(s => s.StartOffset <= caret);
        if (index < 0) index = 0;
        var at = statements[index];
        var start = index == 0 ? 0 : statements[index - 1].StartOffset + statements[index - 1].FragmentLength;
        var text = script[start..(at.StartOffset + at.FragmentLength)];
        return GoLine().Replace(text, "").TrimStart(';', ' ', '\t', '\r', '\n');
    }

    /// <summary>A GO batch separator between the previous statement and this one.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[ \t]*GO(?:[ \t]+\d+)?[ \t]*\r?$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex GoLine();

    /// <summary>
    /// Imports one SELECT statement. <paramref name="columnsOf"/>(database, schema, table) returns
    /// a table's columns, or null when they can't be read (the import then uses the ones the query names).
    /// </summary>
    public static async Task<ImportResult> ImportAsync(string sql, string database,
        Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        var statement = ParseSelect(sql);
        var cteNames = statement.WithCtesAndXmlNamespaces?.CommonTableExpressions.Select(c => c.ExpressionName.Value) ?? Array.Empty<string>();
        var columns = await CatalogAsync(statement, database, cteNames, columnsOf);
        var result = new QueryImporter(sql, database, columns).Run(statement);
        CanvasLayout.Apply(result.Query, result.Query.AllBlocks(), CanvasLayout.Read(sql));
        return result;
    }

    /// <summary>
    /// Builds a SELECT that was kept as written (<see cref="QueryBlock.RawSql"/>) visually again, after
    /// it was edited. If it still can't be shown, it stays kept as written with the new reason.
    /// Returns notes about the parts kept as written inside it.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RebuildAsync(Query query, QueryBlock block, string database,
        Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        var sql = block.RawSql ?? throw new ImportException("This SELECT is already built visually.");
        var statement = ParseSelect(sql);
        var columns = await CatalogAsync(statement, database, query.Ctes.Select(c => c.Name!), columnsOf);
        var notes = new QueryImporter(sql, database, columns, query).Rebuild(block, statement);
        CanvasLayout.Apply(query, query.AllBlocks().Where(b => b == block || IsInside(b, block)), layout: null);
        return notes;
    }

    private static bool IsInside(QueryBlock block, QueryBlock container)
    {
        for (var b = block.Parent; b != null; b = b.Parent)
            if (b == container) return true;
        return false;
    }

    /// <summary>The column names a SELECT returns, or null if it doesn't parse or a column has no name.</summary>
    public static IReadOnlyList<BuilderColumn>? ColumnNamesOf(string sql)
    {
        var fragment = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        return errors.Count == 0 &&
               fragment is TSqlScript script &&
               script.Batches.SelectMany(b => b.Statements).ToList() is [SelectStatement select]
            ? QueryImporter.NamesOf(select.QueryExpression)
            : null;
    }

    /// <summary>One catalog lookup per distinct table, before any mapping, so the mapping itself is pure.</summary>
    private static async Task<Dictionary<string, IReadOnlyList<BuilderColumn>?>> CatalogAsync(SelectStatement statement, string database,
        IEnumerable<string> cteNames, Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        var ctes = cteNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tables = new TableCollector();
        statement.Accept(tables);

        var columns = new Dictionary<string, IReadOnlyList<BuilderColumn>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in tables.Found)
        {
            var name = reference.SchemaObject;
            var table = name.BaseIdentifier.Value;
            if (table.StartsWith('#') || name.ServerIdentifier != null) continue;
            if (name.SchemaIdentifier == null && name.DatabaseIdentifier == null && ctes.Contains(table)) continue;

            var db = name.DatabaseIdentifier?.Value ?? database;
            var schema = name.SchemaIdentifier?.Value ?? "dbo";
            var key = Key(db, schema, table);
            if (!columns.ContainsKey(key)) columns[key] = await columnsOf(db, schema, table);
        }
        return columns;
    }

    internal static string Key(string database, string schema, string table) => $"{database}\u001f{schema}\u001f{table}";

    private static SelectStatement ParseSelect(string sql)
    {
        var statements = Parse(sql).Batches.SelectMany(b => b.Statements).ToList();
        return statements switch
        {
            [] => throw new ImportException("There's no query here to open."),
            [SelectStatement select] => select,
            [var other] => throw new ImportException(
                $"Only SELECT queries can be opened in Visual Query; this is {Describe(other)}."),
            _ => throw new ImportException("Select a single SELECT statement to open it in Visual Query.")
        };
    }

    private static TSqlScript Parse(string sql)
    {
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out var errors);
        if (errors.Count > 0)
        {
            var e = errors[0];
            throw new ImportException($"The SQL doesn't parse (line {e.Line}, column {e.Column}): {e.Message}");
        }
        return (TSqlScript)fragment;
    }

    /// <summary>"an UPDATE", "a CREATE TABLE …": the statement kind in words.</summary>
    private static string Describe(TSqlStatement statement)
    {
        var words = System.Text.RegularExpressions.Regex.Replace(statement.GetType().Name.Replace("Statement", ""), "(?<!^)([A-Z])", " $1").ToUpperInvariant();
        return ("AEIOU".Contains(words[0]) ? "an " : "a ") + words + " statement";
    }

    private sealed class TableCollector : TSqlFragmentVisitor
    {
        public List<NamedTableReference> Found { get; } = new();

        public override void Visit(NamedTableReference node)
        {
            Found.Add(node);
            base.Visit(node);
        }
    }
}
