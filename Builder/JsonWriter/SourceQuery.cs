using LeanSQL.Builder.Import;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// The SELECT that gave a result, in the parts that a CTE around it needs. All texts are the text of the user, without a
/// change. Pure.
/// </summary>
/// <param name="Prologue">The statements that declare and set the variables of the query, or "".</param>
/// <param name="Ctes">The text after the WITH of the query, or "".</param>
/// <param name="Body">The SELECT, without WITH and OPTION, and without an ORDER BY that a CTE does not permit.</param>
/// <param name="Option">OPTION (…), or "".</param>
/// <param name="Columns">The names of the result columns. Each name is different.</param>
/// <param name="NeedsColumnList">True if the CTE must give the names, because the query repeats a name or has a column without a name.</param>
/// <param name="TakenNames">The CTEs and the tables without a schema that the query reads. The new CTE needs a different name.</param>
/// <param name="Notes">What is different from the query of the user, in words for the user.</param>
public sealed record SourceQuery(string Prologue, string Ctes, string Body, string Option, IReadOnlyList<string> Columns,
    bool NeedsColumnList, bool UsesTempTable, IReadOnlyList<string> TakenNames, IReadOnlyList<string> Notes)
{
    private const string CannotTell =
        "LeanSQL can't tell which query of the script gave this result. Run only that query (select it first), then try again.";

    private const string DependsOnEarlier =
        "The query depends on what an earlier statement of the script did (for example, @@ROWCOUNT, SCOPE_IDENTITY() or a variable set by " +
        "an UPDATE), so it can't run on its own.";

    /// <summary>
    /// The query of result number <paramref name="index"/> (from 0) of a batch. It throws an <see cref="ImportException"/>
    /// with the reason if it is not sure which query that is, or if the query cannot be in a CTE.
    /// <paramref name="total"/> is the number of results of the full batch (0: not known).
    /// </summary>
    public static SourceQuery For(string batch, int index, IReadOnlyList<string> resultColumns, int total = 0)
    {
        var statements = SqlImport.Parse(batch).Batches.SelectMany(b => b.Statements).ToList();
        var at = Find(statements, index, total);
        if (statements[at] is not SelectStatement select)
            throw new ImportException("These rows come from the OUTPUT of a statement that changes data, not from a SELECT.");
        if (select.QueryExpression.ForClause != null)
            throw new ImportException("The query ends with FOR JSON, FOR XML or FOR BROWSE, and SQL Server doesn't allow that in a CTE.");
        if (!Returns(select.QueryExpression, resultColumns)) throw new ImportException(CannotTell);

        var uses = new UseCollector();
        select.Accept(uses);
        var prologue = uses.Variables ? statements.Take(at).Where(SetsVariables).ToList() : new List<TSqlStatement>();
        foreach (var statement in prologue) statement.Accept(uses);
        if (uses.EarlierStatement || (uses.Variables && statements.Take(at).Any(ChangesDataAndVariable)))
            throw new ImportException(DependsOnEarlier);
        if (uses.TableVariable)
            throw new ImportException("The query reads a table variable, which exists only while its own script runs.");

        var notes = new List<string>();
        var parts = new Parts(batch, select);
        var ctes = parts.Ctes();
        if (ctes.Length > 0) notes.Add("Your query's own WITH is kept: its parts come first, then the query itself.");
        if (parts.DropsOrderBy) notes.Add("ORDER BY is removed, because SQL Server doesn't allow it here without TOP. The rows can come in a different order.");
        if (parts.KeepsOrderBy) notes.Add("ORDER BY still selects which rows come back, but SQL Server can return them in a different order.");
        if (statements.Take(at).OfType<SetRowCountStatement>().LastOrDefault() is { NumberRows: not IntegerLiteral { Value: "0" } })
            notes.Add("SET ROWCOUNT is not part of this query. Thus, it can return more rows than your result.");
        if (parts.Option.Length > 0) notes.Add("OPTION (…) moved to the end of the query.");

        if (prologue.Any(s => s is SelectStatement { QueryExpression: QuerySpecification { FromClause: not null } }))
            notes.Add("Preview top 100 also limits the SELECT that sets a variable. Its value can be different in the preview.");

        var columns = UniqueNames(resultColumns);
        var renamed = columns.Where((c, i) => c != resultColumns[i]).ToList();
        if (renamed.Count > 0) notes.Add($"Columns with a repeated name or no name are now called {string.Join(", ", renamed)}.");

        return new SourceQuery(
            string.Join("\n", prologue.Select(s => batch.Substring(s.StartOffset, s.FragmentLength).TrimEnd().TrimEnd(';') + ";")),
            ctes, parts.Body, parts.Option, columns, renamed.Count > 0, uses.TempTable,
            (select.WithCtesAndXmlNamespaces?.CommonTableExpressions.Select(c => c.ExpressionName.Value) ?? Array.Empty<string>())
                .Concat(uses.TablesWithoutSchema).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            notes);
    }

    // ───────────────────────────── which statement ─────────────────────────────

    /// <summary>The statement that returned result number <paramref name="index"/>.</summary>
    private static int Find(IReadOnlyList<TSqlStatement> statements, int index, int total)
    {
        // Triggers and SET STATISTICS PROFILE add results that the text does not show. Then the numbers do not agree.
        var expected = statements.Select(ResultsOf).ToList();
        if (total > 0 && expected.All(n => n != null) && expected.Sum() != total) throw new ImportException(CannotTell);

        var seen = 0;
        for (var i = 0; i < statements.Count; i++)
        {
            if (ResultsOf(statements[i]) is not { } results)
                throw new ImportException(statements[i] is ExecuteStatement && statements.Skip(i + 1).All(s => ResultsOf(s) == 0)
                    ? "This result comes from a stored procedure (EXEC), so there is no SELECT here to build on."
                    : CannotTell);
            if (index < seen + results) return i;
            seen += results;
        }
        throw new ImportException(CannotTell);
    }

    /// <summary>The number of results that a statement returns (0 or 1). Null if the text does not tell it (EXEC, IF, WHILE …).</summary>
    private static int? ResultsOf(TSqlStatement statement) => statement switch
    {
        SelectStatement select => select.Into != null || SetsVariables(select) ? 0 : 1,
        InsertStatement insert => insert.InsertSpecification.OutputClause != null ? 1 : 0,
        UpdateStatement update => update.UpdateSpecification.OutputClause != null ? 1 : 0,
        DeleteStatement delete => delete.DeleteSpecification.OutputClause != null ? 1 : 0,
        MergeStatement merge => merge.MergeSpecification.OutputClause != null ? 1 : 0,
        DeclareVariableStatement or DeclareTableVariableStatement or SetVariableStatement or SetOnOffStatement or SetCommandStatement
            or SetRowCountStatement or SetTransactionIsolationLevelStatement or SetTextSizeStatement
            or UseStatement or PrintStatement
            or CreateTableStatement or AlterTableStatement or DropTableStatement or TruncateTableStatement
            or CreateIndexStatement or DropIndexStatement
            or BeginTransactionStatement or CommitTransactionStatement or RollbackTransactionStatement => 0,
        _ => null
    };

    /// <summary>UPDATE … SET @x = Column = …: the new query cannot set the variable, because it must not change data.</summary>
    private static bool ChangesDataAndVariable(TSqlStatement statement)
    {
        var assignments = new AssignmentCollector();
        statement.Accept(assignments);
        return assignments.Found;
    }

    /// <summary>
    /// True if the SELECT can return these columns. A * agrees with one or more columns. Thus, only the columns before the first *
    /// and after the last * are sure.
    /// </summary>
    private static bool Returns(QueryExpression query, IReadOnlyList<string> columns)
    {
        while (query is BinaryQueryExpression or QueryParenthesisExpression)
            query = query is BinaryQueryExpression binary ? binary.FirstQueryExpression : ((QueryParenthesisExpression)query).QueryExpression;
        if (query is not QuerySpecification spec) return true;

        var elements = spec.SelectElements;
        var first = elements.TakeWhile(e => e is not SelectStarExpression).Count();
        if (first == elements.Count) return columns.Count == elements.Count && elements.Zip(columns).All(p => Agrees(p.First, p.Second));

        var after = elements.Reverse().TakeWhile(e => e is not SelectStarExpression).ToList();
        return columns.Count >= elements.Count
               && elements.Take(first).Zip(columns).All(p => Agrees(p.First, p.Second))
               && after.Zip(columns.Reverse()).All(p => Agrees(p.First, p.Second));
    }

    /// <summary>
    /// An alias must be the same. A column can lose its name (COLLATE, or a property of a geography value). SQL Server gives no
    /// name to other expressions.
    /// </summary>
    private static bool Agrees(SelectElement element, string column)
    {
        var unnamed = column == ResultSet.NoColumnName;
        return element switch
        {
            SelectScalarExpression { ColumnName: { } alias } => Same(alias.Value, column) || (unnamed && string.IsNullOrEmpty(alias.Value)),
            SelectScalarExpression { Expression: ColumnReferenceExpression { ColumnType: ColumnType.Regular } c } =>
                unnamed || Same(c.MultiPartIdentifier.Identifiers[^1].Value, column),
            SelectScalarExpression { Expression: ColumnReferenceExpression or ParenthesisExpression } => true, // the text does not tell the name
            _ => unnamed
        };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>DECLARE @x, SET @x = …, and SELECT @x = …</summary>
    private static bool SetsVariables(TSqlStatement statement) => statement switch
    {
        DeclareVariableStatement or SetVariableStatement => true,
        SelectStatement { QueryExpression: QuerySpecification spec } => spec.SelectElements.Any(e => e is SelectSetVariable),
        _ => false
    };

    /// <summary>The names, with a number after a repeated name, and Column3 for a third column without a name.</summary>
    private static IReadOnlyList<string> UniqueNames(IReadOnlyList<string> names)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.Select((name, i) =>
        {
            if (string.IsNullOrWhiteSpace(name) || name == ResultSet.NoColumnName) name = $"Column{i + 1}";
            return UniqueName.Take(name, "", taken);
        }).ToList();
    }

    // ───────────────────────────── the text of the parts ─────────────────────────────

    /// <summary>
    /// Cuts the statement into its parts. It uses the tokens of the parser. Thus, words in comments and in quotes do not
    /// confuse it.
    /// </summary>
    private sealed class Parts
    {
        private readonly string _batch;
        private readonly SelectStatement _select;
        private readonly int _first; // the first token of the query (after the WITH)

        public Parts(string batch, SelectStatement select)
        {
            _batch = batch;
            _select = select;
            var tokens = select.ScriptTokenStream;
            var query = select.QueryExpression;
            _first = query.FirstTokenIndex;

            var last = select.LastTokenIndex;
            while (last > _first && tokens[last].TokenType is TSqlTokenType.Semicolon or TSqlTokenType.WhiteSpace
                       or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) last--;
            var end = tokens[last].Offset + tokens[last].Text.Length;

            if (select.OptimizerHints.Count > 0)
            {
                var option = LastOf(TSqlTokenType.Option, last);
                Option = batch[option..end];
                end = option;
            }

            var hasTop = query is QuerySpecification { TopRowFilter: not null };
            if (query.OrderByClause is { } orderBy && !hasTop && query.OffsetClause == null)
            {
                DropsOrderBy = true;
                end = LastOf(TSqlTokenType.Order, orderBy.OrderByElements[0].FirstTokenIndex);
            }
            KeepsOrderBy = query.OrderByClause != null && !DropsOrderBy;
            Body = batch[tokens[_first].Offset..end].TrimEnd();
        }

        public string Body { get; }
        public string Option { get; } = "";
        public bool DropsOrderBy { get; }

        /// <summary>True if ORDER BY stays, because TOP or OFFSET uses it. In a CTE, it does not give the sequence of the result.</summary>
        public bool KeepsOrderBy { get; }

        /// <summary>The text between WITH and the query.</summary>
        public string Ctes()
        {
            if (_select.WithCtesAndXmlNamespaces == null) return "";
            var tokens = _select.ScriptTokenStream;
            var start = _select.FirstTokenIndex;
            while (start < _first && tokens[start].TokenType != TSqlTokenType.With) start++;
            return _batch[(tokens[start].Offset + tokens[start].Text.Length)..tokens[_first].Offset].Trim();
        }

        /// <summary>The position of the last token of this type, at or before <paramref name="from"/>.</summary>
        private int LastOf(TSqlTokenType type, int from)
        {
            var tokens = _select.ScriptTokenStream;
            for (var i = from; i >= _first; i--)
                if (tokens[i].TokenType == type) return tokens[i].Offset;
            throw new ImportException(CannotTell);
        }
    }

    private sealed class AssignmentCollector : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(AssignmentSetClause node) => Found |= node.Variable != null;
    }

    /// <summary>
    /// Finds the items that do not exist outside the script (variables, table variables, #temp tables, the effects of an earlier
    /// statement), and the names of tables without a schema.
    /// </summary>
    private sealed class UseCollector : TSqlFragmentVisitor
    {
        public bool Variables { get; private set; }
        public bool TableVariable { get; private set; }
        public bool TempTable { get; private set; }

        /// <summary>The query reads @@ROWCOUNT, @@IDENTITY or SCOPE_IDENTITY().</summary>
        public bool EarlierStatement { get; private set; }
        public HashSet<string> TablesWithoutSchema { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(GlobalVariableExpression node) =>
            EarlierStatement |= node.Name.ToUpperInvariant() is "@@ROWCOUNT" or "@@IDENTITY";

        public override void Visit(FunctionCall node) =>
            EarlierStatement |= node.FunctionName.Value.ToUpperInvariant() is "SCOPE_IDENTITY" or "ROWCOUNT_BIG";

        public override void Visit(VariableReference node) => Variables = true;

        public override void Visit(VariableTableReference node) => TableVariable = true;

        public override void Visit(NamedTableReference node)
        {
            var name = node.SchemaObject.BaseIdentifier.Value;
            if (node.SchemaObject.SchemaIdentifier == null) TablesWithoutSchema.Add(name);
            TempTable |= name.StartsWith('#') && !name.StartsWith("##"); // other connections can read a ##global table
        }
    }
}
