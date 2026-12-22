using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// Maps one parsed SELECT statement onto a <see cref="Query"/>. Each fallback keeps the original
/// text. Thus, the generated SQL has the same meaning as the imported SQL:
/// <list type="bullet">
/// <item>a condition that the builder cannot show becomes a "kept as written" condition;</item>
/// <item>a column that the builder cannot show becomes a calculated column (its expression as written);</item>
/// <item>a SELECT that the builder cannot show (a CTE with UNION, GROUP BY ROLLUP, …) stays as one full item;</item>
/// <item>OFFSET / FOR / OPTION after the ORDER BY stay as written after it.</item>
/// </list>
/// </summary>
internal sealed partial class QueryImporter
{
    private readonly string _sql;
    private readonly string _database;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<BuilderColumn>?> _catalog;
    private readonly Query _query;
    private readonly List<string> _notes = new();
    private readonly Dictionary<string, QueryBlock> _ctes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<QueryBlock, Scope> _scopes = new();
    private readonly Dictionary<OutputColumn, string> _outputKeys = new();

    private const string NamesAfterCte = "its column names are listed after the CTE name";

    /// <param name="query">The query that gets the new items (when the app builds one block again). If null, the method
    /// makes a new query.</param>
    public QueryImporter(string sql, string database, IReadOnlyDictionary<string, IReadOnlyList<BuilderColumn>?> catalog, Query? query = null)
    {
        _sql = sql;
        _database = database;
        _catalog = catalog;
        _query = query ?? new Query { DefaultDatabase = database, StaysInDatabase = database.Length > 0 };
    }

    /// <summary>The method throws this in a SELECT that must stay as one full item. <see cref="Fill"/> catches it.</summary>
    private sealed class KeepWhole(string reason) : Exception(reason);

    public ImportResult Run(SelectStatement statement)
    {
        if (statement.Into != null || statement.On != null)
            throw new ImportException("SELECT … INTO creates a table; Visual Query only builds queries that return rows.");
        if (statement.ComputeClauses is { Count: > 0 })
            throw new ImportException("COMPUTE clauses aren't supported by Visual Query.");
        if (statement.WithCtesAndXmlNamespaces?.XmlNamespaces != null)
            throw new ImportException("WITH XMLNAMESPACES isn't supported by Visual Query.");

        foreach (var cte in statement.WithCtesAndXmlNamespaces?.CommonTableExpressions ?? (IList<CommonTableExpression>)Array.Empty<CommonTableExpression>())
            ImportCte(cte);

        var top = statement.QueryExpression;
        var parts = new List<(QueryExpression Expression, SetOperator Op)>();
        Flatten(top, parts);
        for (var i = 0; i < parts.Count; i++)
        {
            var block = i == 0 ? _query.Parts[0] : _query.AddPart();
            if (i > 0) _query.SetOps[i - 1] = parts[i].Op;
            var statementLevel = parts.Count == 1; // a single SELECT holds the ORDER BY of the statement
            if (parts[i].Expression is QuerySpecification spec) Fill(block, spec, statementLevel);
            else Keep(block, parts[i].Expression, "it is a bracketed combination of SELECTs", statementLevel);
        }

        if (top.OrderByClause is { } orderBy) ImportOrderBy(orderBy);
        ImportSuffix(statement, top);
        return new ImportResult(_query, _notes);
    }

    /// <summary>Fills one block (until now kept as written) from its edited SELECT, in the existing query.</summary>
    public IReadOnlyList<string> Rebuild(QueryBlock block, SelectStatement statement)
    {
        if (statement.WithCtesAndXmlNamespaces != null || statement.Into != null || statement.OptimizerHints.Count > 0)
            throw new ImportException("A block holds one SELECT: WITH, INTO and OPTION belong to the whole query.");
        foreach (var cte in _query.CtesUsableIn(block)) _ctes[cte.Name!] = cte;

        block.RawSql = null;
        block.RawReason = null;
        block.RawColumns = null;
        if (statement.QueryExpression is QuerySpecification spec) Fill(block, spec, statementLevel: false);
        else Keep(block, statement.QueryExpression, "it combines several SELECTs (UNION / EXCEPT / INTERSECT)");
        if (!block.IsRaw && block.ColumnList is { } names) NameOutputs(block, names, statement.QueryExpression);
        return _notes;
    }

    /// <summary>
    /// src (A, B) AS (SELECT x, y …) → src AS (SELECT x AS A, y AS B …). On the canvas, the user can add and remove columns, and
    /// then a list after the name of the CTE is not correct. If the names and the columns do not agree, the SELECT stays as
    /// written.
    /// </summary>
    private void NameOutputs(QueryBlock block, IReadOnlyList<string> names, QueryExpression e)
    {
        if (block.Outputs.Count != names.Count)
        {
            _notes.Clear(); // notes about the parts that the method removes
            Reset(block);
            Keep(block, e, NamesAfterCte);
            return;
        }
        for (var i = 0; i < names.Count; i++) block.Outputs[i].Alias = names[i];
        block.ColumnList = null;
    }

    private void ImportCte(CommonTableExpression cte)
    {
        var block = _query.AddCte();
        var name = cte.ExpressionName.Value;
        _query.Rename(block, name);
        _ctes[name] = block;

        if (cte.Columns.Count > 0)
        {
            block.ColumnList = cte.Columns.Select(c => c.Value).ToList();
            Keep(block, cte.QueryExpression, NamesAfterCte);
        }
        else if (ReadsFrom(cte.QueryExpression, name)) Keep(block, cte.QueryExpression, "it is recursive (it reads from itself)");
        else if (cte.QueryExpression is QuerySpecification spec) Fill(block, spec, statementLevel: false);
        else Keep(block, cte.QueryExpression, "it combines several SELECTs (UNION / EXCEPT / INTERSECT)");
    }

    /// <summary>A UNION chain, from left to right: (first, _), (second, its operator), …</summary>
    private static void Flatten(QueryExpression e, List<(QueryExpression, SetOperator)> parts)
    {
        if (e is BinaryQueryExpression b)
        {
            Flatten(b.FirstQueryExpression, parts);
            parts.Add((b.SecondQueryExpression, b.BinaryQueryExpressionType switch
            {
                BinaryQueryExpressionType.Except => SetOperator.Except,
                BinaryQueryExpressionType.Intersect => SetOperator.Intersect,
                _ => b.All ? SetOperator.UnionAll : SetOperator.Union
            }));
        }
        else parts.Add((e, SetOperator.UnionAll));
    }

    // ───────────────────────────── one SELECT ─────────────────────────────

    /// <summary>
    /// Fills <paramref name="block"/> from a SELECT. If the builder cannot show a part of the SELECT, the method keeps
    /// the full SELECT.
    /// </summary>
    private void Fill(QueryBlock block, QuerySpecification spec, bool statementLevel)
    {
        var notesBefore = _notes.Count;
        try
        {
            FillBlock(block, spec, statementLevel);
        }
        catch (KeepWhole keep)
        {
            _notes.RemoveRange(notesBefore, _notes.Count - notesBefore); // notes about the parts that the method removed
            Reset(block);
            Keep(block, spec, keep.Message, statementLevel);
        }
    }

    private void FillBlock(QueryBlock block, QuerySpecification spec, bool statementLevel)
    {
        if (spec.FromClause == null) throw new KeepWhole("it has no FROM clause");
        if (!statementLevel && (spec.OrderByClause != null || spec.OffsetClause != null || spec.ForClause != null))
            throw new KeepWhole("it has its own ORDER BY, OFFSET or FOR clause");
        if (spec.WindowClause != null) throw new KeepWhole("it has a WINDOW clause");
        if (spec.GroupByClause is { } g &&
            (g.All || g.GroupByOption != GroupByOption.None || g.GroupingSpecifications.Any(x => x is not ExpressionGroupingSpecification)))
            throw new KeepWhole("it uses GROUP BY ALL, ROLLUP, CUBE or GROUPING SETS");

        var scope = new Scope(block);
        _scopes[block] = scope;
        ImportSources(scope, spec);
        if (IsInApply(block) || (IsBesideApply(block) && !block.Tables.All(t => t.HasAllColumns))) CheckOuterColumns(scope, spec);

        if (spec.UniqueRowFilter == UniqueRowFilter.Distinct) block.Distinct = true;
        if (spec.TopRowFilter is { } top)
        {
            block.UseTop = true;
            block.TopValue = Unbracket(Text(top.Expression));
            block.TopPercent = top.Percent;
            block.TopWithTies = top.WithTies;
        }

        var groupKeys = ImportOutputs(scope, spec.SelectElements);
        if (spec.WhereClause?.SearchCondition is { } where)
            block.Filters.AddRange(Conditions(scope, where, "WHERE", subqueries: true, having: false));
        if (spec.HavingClause?.SearchCondition is { } having)
            block.GroupFilters.AddRange(Conditions(scope, having, "HAVING", subqueries: false, having: true));
        CheckGrouping(scope, spec, groupKeys);
    }

    /// <summary>True for a subselect with APPLY, and for each subselect in it. They can use columns of the outer query.</summary>
    private static bool IsInApply(QueryBlock block)
    {
        for (var b = block; b.Parent is { } parent; b = parent)
            if (parent.Tables.Any(t => t.Block == b && t.Apply != ApplyKind.None)) return true;
        return false;
    }

    /// <summary>
    /// True for an IN or EXISTS subselect of a SELECT with an APPLY. It can use a column of the call without an alias, for example
    /// "value" of STRING_SPLIT.
    /// </summary>
    private static bool IsBesideApply(QueryBlock block)
    {
        for (var b = block.Parent; b != null; b = b.Parent)
            if (b.Tables.Any(t => t.Apply != ApplyKind.None)) return true;
        return false;
    }

    /// <summary>
    /// A column without an alias can be a column of the outer query. If the app does not know for sure that a source of this
    /// SELECT has it, the SELECT stays as written: with a wrong alias, the query fails or returns different rows.
    /// </summary>
    private void CheckOuterColumns(Scope scope, QuerySpecification spec)
    {
        var uses = new ColumnUses(spec);
        spec.Accept(uses);
        foreach (var use in uses.Found)
        {
            if (use.ColumnType != ColumnType.Regular || use.MultiPartIdentifier.Identifiers is not [var single]) continue;
            var known = scope.Block.Tables.Any(t =>
                t.HasAllColumns && t.Columns.Any(c => string.Equals(c.Name, single.Value, StringComparison.OrdinalIgnoreCase)));
            if (!known) throw new KeepWhole($"it uses {single.Value} without the alias of its source");
        }
    }

    /// <summary>
    /// The builder groups by all columns that do not have an aggregate. This must be exactly the same as the
    /// GROUP BY of the SQL. A GROUP BY without aggregates is the same as DISTINCT.
    /// </summary>
    private void CheckGrouping(Scope scope, QuerySpecification spec, HashSet<string> derived)
    {
        var written = spec.GroupByClause?.GroupingSpecifications
            .Select(g => Key(scope, ((ExpressionGroupingSpecification)g).Expression)).ToHashSet()
            ?? new HashSet<string>();
        var block = scope.Block;

        if (block.IsGrouped)
        {
            if (block.Outputs.Count == 0) throw new KeepWhole("it selects * in a grouped query");
            if (!written.SetEquals(derived)) throw new KeepWhole("its GROUP BY isn't exactly its non-aggregated columns");
        }
        else if (written.Count > 0)
        {
            if (!written.SetEquals(derived) || block.Outputs.Count == 0)
                throw new KeepWhole("its GROUP BY isn't exactly its selected columns");
            block.Distinct = true;
            _notes.Add($"{_query.Label(block)}: GROUP BY without aggregates is shown as DISTINCT (same result).");
        }
    }

    private static void Reset(QueryBlock block)
    {
        block.Tables.Clear();
        block.Joins.Clear();
        block.Outputs.Clear();
        block.Filters.Clear();
        block.GroupFilters.Clear();
        block.Distinct = block.UseTop = block.TopPercent = block.TopWithTies = false;
    }

    /// <summary>Keeps a SELECT (or a combination of SELECTs) as one full item, as written.</summary>
    private void Keep(QueryBlock block, QueryExpression e, string reason, bool statementLevel = false)
    {
        var end = e.StartOffset + e.FragmentLength;
        if (statementLevel)
            foreach (TSqlFragment? clause in new TSqlFragment?[] { e.OrderByClause, e.OffsetClause, e.ForClause })
                if (clause != null) end = Math.Min(end, clause.StartOffset); // these items are part of the statement

        block.RawSql = _sql[e.StartOffset..end].Trim();
        block.RawReason = reason;
        block.RawColumns = NamesOf(e);
        _notes.Add($"{_query.Label(block)}: kept as written, because {reason}.");
    }

    /// <summary>The column names that a SELECT returns, if each column has a name and no column is *.</summary>
    internal static IReadOnlyList<BuilderColumn>? NamesOf(QueryExpression e)
    {
        while (true)
        {
            switch (e)
            {
                case BinaryQueryExpression b: e = b.FirstQueryExpression; continue;
                case QueryParenthesisExpression p: e = p.QueryExpression; continue;
            }
            break;
        }
        if (e is not QuerySpecification spec) return null;

        var names = new List<BuilderColumn>();
        foreach (var element in spec.SelectElements)
        {
            var name = element switch
            {
                SelectScalarExpression { ColumnName: { } alias } => alias.Value,
                SelectScalarExpression { Expression: ColumnReferenceExpression { ColumnType: ColumnType.Regular } c } =>
                    c.MultiPartIdentifier.Identifiers[^1].Value,
                _ => null
            };
            if (name == null) return null;
            names.Add(new BuilderColumn { Name = name, Type = "" });
        }
        return names;
    }

    // ───────────────────────────── statement ORDER BY and what follows it ─────────────────────────────

    private void ImportOrderBy(OrderByClause orderBy)
    {
        var first = _query.Parts[0];
        _scopes.TryGetValue(first, out var scope);
        foreach (var item in orderBy.OrderByElements)
        {
            var sort = new SortItem { Descending = item.SortOrder == SortOrder.Descending };
            var (output, column) = first.IsRaw || scope == null ? (null, null) : SortTarget(scope, item.Expression);
            if (output != null) sort.Output = output;
            else if (column != null) sort.Column = column;
            else
            {
                sort.Raw = Text(item.Expression);
                _notes.Add($"ORDER BY {sort.Raw}: kept as written.");
            }
            _query.OrderBy.Add(sort);
        }
    }

    /// <summary>
    /// An ORDER BY item as an output column (by position, name or expression). If permitted, it can also be a source
    /// column.
    /// </summary>
    private (OutputColumn?, ColumnRef?) SortTarget(Scope scope, ScalarExpression e)
    {
        var outputs = scope.Block.Outputs;
        if (e is IntegerLiteral { Value: var position } && int.TryParse(position, out var n) && n >= 1 && n <= outputs.Count)
            return (outputs[n - 1], null);

        if (e is ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [var single] })
        {
            var names = scope.Block.OutputNames();
            var i = names.ToList().FindIndex(x => string.Equals(x, single.Value, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return (outputs[i], null);
        }

        if (scope.Column(e) is { } column)
        {
            if (outputs.FirstOrDefault(o => o.Agg == Aggregate.None && o.Ref == column) is { } same) return (same, null);
            return _query.AllowsColumnSort ? (null, column) : (null, null);
        }

        var key = Key(scope, e);
        return (_outputKeys.FirstOrDefault(kv => outputs.Contains(kv.Key) && kv.Value == key).Key, null);
    }

    private void ImportSuffix(SelectStatement statement, QueryExpression top)
    {
        var parts = new List<string>();
        if (top.OffsetClause != null) parts.Add(Text(top.OffsetClause));
        if (top.ForClause != null) parts.Add(Text(top.ForClause));
        if (statement.OptimizerHints.Count > 0)
            parts.Add("OPTION (" + string.Join(", ", statement.OptimizerHints.Select(Text)) + ")");
        if (parts.Count == 0) return;
        _query.Suffix = string.Join("\n", parts);
        _notes.Add($"Kept as written after the ORDER BY: {_query.Suffix.Replace('\n', ' ')}");
    }

    // ───────────────────────────── text helpers ─────────────────────────────

    private string Text(TSqlFragment f) => _sql.Substring(f.StartOffset, f.FragmentLength);

    /// <summary>"(100)" → "100". The SQL writes TOP with its own brackets.</summary>
    private static string Unbracket(string text)
    {
        text = text.Trim();
        return text.Length >= 2 && text[0] == '(' && text[^1] == ')' ? text[1..^1].Trim() : text;
    }

    /// <summary>The item that an expression groups by: a resolved column, or its SQL. Spaces and brackets have no effect.</summary>
    private string Key(Scope scope, ScalarExpression e) =>
        scope.Column(e) is { } column ? ColumnKey(column) : SqlKey(e);

    private static string ColumnKey(ColumnRef c) => $"col:{c.Table.Alias}.{c.Column}".ToLowerInvariant();

    private string SqlKey(TSqlFragment e) => "sql:" + Spacing().Replace(Text(e), "").ToLowerInvariant();

    [GeneratedRegex(@"[\s\[\]]")]
    private static partial Regex Spacing();

    private static bool ReadsFrom(TSqlFragment fragment, string cteName)
    {
        var finder = new NameFinder(cteName);
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class NameFinder(string name) : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(NamedTableReference node)
        {
            if (node.SchemaObject.SchemaIdentifier == null &&
                string.Equals(node.SchemaObject.BaseIdentifier.Value, name, StringComparison.OrdinalIgnoreCase))
                Found = true;
            base.Visit(node);
        }
    }

    private sealed class ColumnFinder : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Found { get; } = new();

        public override void Visit(ColumnReferenceExpression node)
        {
            Found.Add(node);
            base.Visit(node);
        }
    }

    /// <summary>The sources of one SELECT by alias. Use them to resolve column references.</summary>
    private sealed class Scope(QueryBlock block)
    {
        private readonly Dictionary<string, BuilderTable> _byAlias = new(StringComparer.OrdinalIgnoreCase);

        public QueryBlock Block { get; } = block;

        public void Add(string alias, BuilderTable table) => _byAlias[alias] = table;

        public BuilderTable? Table(string alias) => _byAlias.GetValueOrDefault(alias);

        /// <summary>
        /// A column reference as a column of a source: by alias, or by the only source that has the column.
        /// A column with COLLATE is not the plain column (the COLLATE must stay). But if the caller
        /// made the COLLATE into a formatting step (<paramref name="ignoreCollation"/>), it is the plain column.
        /// In a subselect, a name that the only source does not have can be a column of the outer query. Then the result is null.
        /// </summary>
        public ColumnRef? Column(ScalarExpression e, bool ignoreCollation = false)
        {
            while (e is ParenthesisExpression p) e = p.Expression;
            if (e is not ColumnReferenceExpression { ColumnType: ColumnType.Regular, MultiPartIdentifier.Identifiers: { Count: > 0 } ids } reference)
                return null;
            if (reference.Collation != null && !ignoreCollation) return null;

            var column = ids[^1].Value;
            BuilderTable? table;
            if (ids.Count >= 2) table = Table(ids[^2].Value);
            else
            {
                var having = Block.Tables.Where(t => t.Columns.Any(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase))).ToList();
                table = having.Count == 1 ? having[0]
                    : Block.Tables is [var only] && (Block.Parent == null || !only.HasAllColumns) ? only
                    : null;
            }
            if (table == null) return null;

            var known = table.Columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));
            return new ColumnRef(table, known?.Name ?? column);
        }
    }
}
