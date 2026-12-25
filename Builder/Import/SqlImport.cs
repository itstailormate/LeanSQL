using System.IO;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The query as a builder model, and the items that must stay as written.</summary>
public sealed record ImportResult(Query Query, IReadOnlyList<string> Notes)
{
    /// <summary>Statements of the script that can change the result, and that are not in the query.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = Array.Empty<string>();
}

/// <summary>The builder cannot open the SQL (a syntax error, or the SQL is not a SELECT).</summary>
public sealed class ImportException(string message) : Exception(message);

/// <summary>
/// Opens existing SQL in the query builder. It parses the SQL with the Microsoft T-SQL parser (ScriptDom)
/// and maps it onto <see cref="Query"/>. If the builder cannot show an item, the item stays as written, at the
/// smallest level that keeps its meaning (a condition, a column, a sort, a full SELECT).
/// </summary>
public static partial class SqlImport
{
    private const string SetupNote =
        "The DECLARE and SET statements (in the right panel, at the top): a value is set more than once, or it comes from a SELECT.";

    /// <summary>
    /// Imports one SELECT statement, with the DECLARE and SET statements before it. <paramref name="columnsOf"/>(database, schema,
    /// table) returns the columns of a table. It returns null if it cannot read them. Then the import uses the columns that the query names.
    /// </summary>
    public static Task<ImportResult> ImportAsync(string sql, string database,
        Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf) => ImportAsync(new ScriptQuery(sql), database, columnsOf);

    /// <summary>
    /// The same, for a query that <see cref="QueryAt"/> took out of a script. The database of its USE replaces <paramref name="database"/>.
    /// </summary>
    public static async Task<ImportResult> ImportAsync(ScriptQuery script, string database,
        Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        database = script.Database ?? database;
        var sql = script.Sql;
        var (setters, statement) = ParseScript(sql);
        var cteNames = statement.WithCtesAndXmlNamespaces?.CommonTableExpressions.Select(c => c.ExpressionName.Value) ?? Array.Empty<string>();
        var columns = await CatalogAsync(statement, database, cteNames, columnsOf);
        var used = setters.Append(statement).SelectMany(s => StatementUses.Of(s).Variables).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // All variables count as declared, because the query gets a row for each variable that its SQL does not declare.
        var result = new QueryImporter(sql, database, columns, variables: used.ToHashSet(StringComparer.OrdinalIgnoreCase)).Run(statement);
        var variables = result.Query.Variables;
        VariableImport.Read(variables, sql, setters);
        VariableImport.AddUndeclared(variables, used, name => VariableUses.TypeFor(result.Query, name));
        variables.MarkLeftOut(script.LeftOutValues);
        CanvasLayout.Apply(result.Query, result.Query.AllBlocks(), CanvasLayout.Read(sql));
        return result with
        {
            Notes = variables.Setup.Length == 0 ? result.Notes : result.Notes.Prepend(SetupNote).ToList(),
            LeftOut = script.LeftOutStatements
        };
    }

    /// <summary>
    /// Builds again the visual form of a SELECT that was kept as written (<see cref="QueryBlock.RawSql"/>), after
    /// the user edited it. If the builder still cannot show it, it stays as written, with the new reason.
    /// Returns notes about the parts in it that stay as written.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RebuildAsync(Query query, QueryBlock block, string database,
        Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        var sql = block.RawSql ?? throw new ImportException("This SELECT is already built visually.");
        var statement = ParseSelect(sql);
        var columns = await CatalogAsync(statement, database, query.Ctes.Select(c => c.Name!), columnsOf);
        var notes = new QueryImporter(sql, database, columns, query).Rebuild(block, statement);
        CanvasLayout.Apply(query, query.AllBlocks().Where(b => b.IsIn(block)), layout: null);
        return notes;
    }

    /// <summary>
    /// Reads a call that the user typed for an APPLY in <paramref name="block"/>, for example STRING_SPLIT(o.Tags, ','). VALUES
    /// needs its alias and column names: (VALUES (o.A), (o.B)) AS v (Amount). The app ignores the alias.
    /// </summary>
    /// <param name="self">The source that the user edits. The call cannot read it, or a call that reads it.</param>
    /// <exception cref="ImportException">The builder cannot read the call. The message has the reason.</exception>
    public static ParsedCall ParseCall(string call, QueryBlock block, BuilderTable? self)
    {
        var (sql, reference) = ParseApply(call);
        if (reference is QueryDerivedTable)
            throw new ImportException("For a SELECT, use + Subselect. Then right-click its box and select Use as › CROSS APPLY or OUTER APPLY.");
        var scope = new Scope(block);
        foreach (var source in block.Tables.Where(t => t != self && (self == null || !t.ReadsFrom(self)))) scope.Add(source.Alias, source);
        return CallReader.Read(reference, sql, scope, out var reason) ?? throw new ImportException($"This can't be used here: {reason}.");
    }

    /// <summary>The parser reads only full statements. Thus, the call goes into a small SELECT with an APPLY.</summary>
    private static (string Sql, TableReference Reference) ParseApply(string call)
    {
        string? error = null;
        foreach (var alias in new[] { "\nAS [call]", "" }) // first without an alias, then with the alias that the user typed
        {
            var sql = "SELECT * FROM (SELECT 1 AS x) AS [_] CROSS APPLY " + call.Trim() + alias;
            var fragment = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
            if (errors.Count > 0)
            {
                error ??= errors[0].Message;
                continue;
            }
            var statements = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).ToList();
            if (statements is [SelectStatement { QueryExpression: QuerySpecification spec }] &&
                spec is { WhereClause: null, GroupByClause: null, HavingClause: null, OrderByClause: null } &&
                spec.FromClause.TableReferences is [UnqualifiedJoin { FirstTableReference: QueryDerivedTable } join])
                return (sql, join.SecondTableReference);
            error = "Type one call only.";
        }
        throw new ImportException(error ?? "Type a call.");
    }

    /// <summary>The column names that a SELECT returns. Returns null if the parse fails or if a column has no name.</summary>
    public static IReadOnlyList<BuilderColumn>? ColumnNamesOf(string sql) => LargeStack.Run(sql, () => ReadColumnNames(sql));

    private static IReadOnlyList<BuilderColumn>? ReadColumnNames(string sql)
    {
        var fragment = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        return errors.Count == 0 &&
               fragment is TSqlScript script &&
               script.Batches.SelectMany(b => b.Statements).ToList() is [SelectStatement select]
            ? QueryImporter.NamesOf(select.QueryExpression)
            : null;
    }

    /// <summary>
    /// Do one catalog lookup for each different table or table function before the mapping starts. Thus, the mapping has no side
    /// effects.
    /// </summary>
    private static async Task<Dictionary<string, IReadOnlyList<BuilderColumn>?>> CatalogAsync(SelectStatement statement, string database,
        IEnumerable<string> cteNames, Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> columnsOf)
    {
        var ctes = cteNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tables = new TableCollector();
        statement.Accept(tables);

        var columns = new Dictionary<string, IReadOnlyList<BuilderColumn>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in tables.Found)
        {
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

    /// <summary>One SELECT, and the statements before it that declare or set variables.</summary>
    private static (IReadOnlyList<TSqlStatement> Setters, SelectStatement Select) ParseScript(string sql)
    {
        var statements = StatementsToOpen(sql);
        if (statements.Count > 1 && statements[^1] is SelectStatement select && !VariableStatements.SetsVariables(select))
        {
            var setters = statements.SkipLast(1).ToList();
            if (setters.All(VariableStatements.SetsVariables)) return (setters, select);
        }
        return (Array.Empty<TSqlStatement>(), ParseSelect(sql));
    }

    private static SelectStatement ParseSelect(string sql)
    {
        return StatementsToOpen(sql) switch
        {
            [] => throw new ImportException("There's no query here to open."),
            [SelectStatement select] => select,
            [var other] => throw new ImportException(
                $"Only SELECT queries can be opened in Visual Query; this is {Describe(other)}."),
            _ => throw new ImportException(
                "Select a single SELECT statement (with its DECLARE and SET statements) to open it in Visual Query.")
        };
    }

    /// <exception cref="ImportException">The SQL does not parse, or a statement is too long for the canvas.</exception>
    private static List<TSqlStatement> StatementsToOpen(string sql)
    {
        var statements = Parse(sql).Batches.SelectMany(b => b.Statements).ToList();
        var check = new LengthCheck();
        foreach (var statement in statements) statement.Accept(check);
        return statements;
    }

    /// <summary>The first statement of a SQL, if it is a SELECT.</summary>
    /// <exception cref="ImportException">The SQL does not parse.</exception>
    internal static SelectStatement? FirstSelect(string sql) =>
        Parse(sql).Batches.SelectMany(b => b.Statements).FirstOrDefault() as SelectStatement;

    /// <summary>
    /// True if a condition is "a OR b" at its top level. With AND beside it, it needs brackets. False if the condition does not parse,
    /// for example because the user still types it.
    /// </summary>
    internal static bool IsOr(string condition)
    {
        if (!condition.Contains("OR", StringComparison.OrdinalIgnoreCase)) return false; // most conditions do not need the parser
        try
        {
            return FirstSelect($"SELECT 1 WHERE {condition}") is
            {
                QueryExpression: QuerySpecification
                {
                    WhereClause.SearchCondition: BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or }
                }
            };
        }
        catch (ImportException) { return false; }
    }

    internal static TSqlScript Parse(string sql)
    {
        var (fragment, errors) = LargeStack.Run(sql, () =>
            (new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var found), found));
        if (errors.Count > 0)
        {
            var e = errors[0];
            throw new ImportException($"The SQL doesn't parse (line {e.Line}, column {e.Column}): {e.Message}");
        }
        return (TSqlScript)fragment;
    }

    /// <summary>The type of statement in words, for example "an UPDATE", "a CREATE TABLE …".</summary>
    private static string Describe(TSqlStatement statement)
    {
        var words = System.Text.RegularExpressions.Regex.Replace(statement.GetType().Name.Replace("Statement", ""), "(?<!^)([A-Z])", " $1").ToUpperInvariant();
        return ("AEIOU".Contains(words[0]) ? "an " : "a ") + words + " statement";
    }

    /// <summary>
    /// Stops at a chain of more than 1,000 parts: a UNION b UNION c, a OR b OR c, a + b + c, or brackets in brackets. The parser puts
    /// each part one level deeper. Thus, the code that reads the tree would fill the stack, and nobody can work with it on a canvas.
    /// </summary>
    private sealed class LengthCheck : TSqlFragmentVisitor
    {
        private const int MaxParts = 1_000;

        // The visitor comes to the outer level of a chain first. Thus, it stops before it goes down.
        public override void Visit(BinaryQueryExpression node) => Check(node);
        public override void Visit(QueryParenthesisExpression node) => Check(node);
        public override void Visit(BooleanBinaryExpression node) => Check(node);
        public override void Visit(BooleanParenthesisExpression node) => Check(node);
        public override void Visit(BinaryExpression node) => Check(node);
        public override void Visit(ParenthesisExpression node) => Check(node);

        private static void Check(TSqlFragment node)
        {
            var parts = 1;
            for (var inner = Inner(node); inner != null; inner = Inner(inner))
                if (++parts > MaxParts) throw new ImportException("This query is too long for Visual Query.");
        }

        private static TSqlFragment? Inner(TSqlFragment node) => node switch
        {
            BinaryQueryExpression union => union.FirstQueryExpression,
            QueryParenthesisExpression brackets => brackets.QueryExpression,
            BooleanBinaryExpression condition => condition.FirstExpression,
            BooleanParenthesisExpression brackets => brackets.Expression,
            BinaryExpression sum => sum.FirstExpression,
            ParenthesisExpression brackets => brackets.Expression,
            _ => null
        };
    }

    private sealed class TableCollector : TSqlFragmentVisitor
    {
        public List<SchemaObjectName> Found { get; } = new();

        public override void Visit(NamedTableReference node)
        {
            Found.Add(node.SchemaObject);
            base.Visit(node);
        }

        /// <summary>A table function: the catalog has its columns, the same as for a table.</summary>
        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (!CallReader.IsXmlNodes(node.SchemaObject)) Found.Add(node.SchemaObject);
            base.Visit(node);
        }
    }
}
