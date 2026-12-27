using LeanSQL.Builder;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Views.Editing;

public enum IssueKind { Syntax, UnknownObject, UnknownColumn }

/// <summary>A mistake that SmartAssist underlines: the location, the problem, and a probable fix ("Did you mean dbo.Parcels?").</summary>
public sealed record Issue(int Offset, int Length, IssueKind Kind, string Message, string Name, string? Suggestion);

/// <summary>The items that SmartAssist checks, from Settings.</summary>
public sealed record CheckOptions(bool Syntax, bool Names, IReadOnlySet<string> Ignored);

/// <summary>
/// The checks of SmartAssist. Syntax errors come from the parser. The app checks table and column names against the
/// catalog, but only where the result is certain. It never marks these names: a CTE, a #temp table, a table variable, a
/// table, view or synonym that the script created or filled (SELECT INTO) earlier, the alias in UPDATE o or DELETE o, inserted and
/// deleted in a trigger, a linked server, or a database whose list it cannot read. It checks a column only
/// against sources that are all known tables.
/// The caller gives the catalog. Thus, you can test it.
/// </summary>
public static class SmartAssistCheck
{
    /// <summary>A longer text gets no check. It would take too long after each change.</summary>
    private const int MaxLength = 2_000_000;

    public static async Task<List<Issue>> CheckAsync(
        string sql,
        string database,
        Func<string, Task<List<Metadata.ObjectInfo>?>> objects,
        Func<string, string, string, Task<List<Metadata.ColumnInfo>>> columns,
        CheckOptions options)
    {
        var issues = new List<Issue>();
        if (sql.Length > MaxLength) return issues;
        var (errors, walker) = ScriptParser.Read(sql, (script, found) => (found, options.Names ? NamesOf(script) : null));

        if (options.Syntax)
            foreach (var error in errors)
            {
                var (start, length) = WordAt(sql, error.Offset);
                issues.Add(new Issue(start, length, IssueKind.Syntax, error.Message, "", null));
            }

        if (walker == null) return issues;

        // Tables: each name one time for each database.
        var known = new Dictionary<NamedTableReference, (string Db, string Schema, string Name)>();
        foreach (var table in walker.Tables)
        {
            var o = table.SchemaObject;
            if (o.ServerIdentifier != null || o.BaseIdentifier == null) continue;
            var name = o.BaseIdentifier.Value;
            if (name.StartsWith('#') || name.StartsWith('@')) continue;
            if (o.SchemaIdentifier == null && o.DatabaseIdentifier == null && walker.LocalNames.Contains(name)) continue;
            if (walker.LocalNames.Contains(Qualified(o))) continue;
            if (o.SchemaIdentifier?.Value is { } schemaName &&
                (schemaName.IsSameName("sys") || schemaName.IsSameName("INFORMATION_SCHEMA"))) continue; // system views are not in the list

            var db = o.DatabaseIdentifier?.Value ?? database;
            if (await objects(db) is not { } list) continue; // the result is not known
            var schema = o.SchemaIdentifier?.Value;
            var match = list.FirstOrDefault(x => x.Name.IsSameName(name) && (schema == null || x.Schema.IsSameName(schema)));
            if (match != null)
            {
                known[table] = (db, match.Schema, match.Name);
                continue;
            }
            if (options.Ignored.Contains(name)) continue;

            var closest = Closest(name, list.Select(x => x.Name));
            var suggestion = closest == null ? null
                : (o.DatabaseIdentifier != null ? o.DatabaseIdentifier.Value + "." : "") +
                  SqlGenerator.Name(list.First(x => x.Name == closest).Schema) + "." + SqlGenerator.Name(closest);
            issues.Add(new Issue(o.StartOffset, o.FragmentLength, IssueKind.UnknownObject,
                $"Invalid object name {Text(sql, o)}", name, suggestion));
        }

        // Load the columns of the known tables at the same time (first check after a script opens), not one at a time below.
        if (walker.Columns.Any())
            await Task.WhenAll(known.Values.Distinct().Select(at => columns(at.Db, at.Schema, at.Name)));

        // Columns, against the known tables of their SELECT (and of the SELECTs around it).
        foreach (var (column, scopes) in walker.Columns)
        {
            var parts = column.MultiPartIdentifier.Identifiers;
            var name = parts[^1].Value;
            if (options.Ignored.Contains(name)) continue;

            List<Metadata.ColumnInfo>? candidates = null;
            if (parts.Count == 2)
            {
                var source = scopes.Select(s => s.Find(parts[0].Value)).FirstOrDefault(f => f.Found);
                if (!source.Found || source.Table is not { } table || !known.TryGetValue(table, out var at)) continue;
                candidates = await columns(at.Db, at.Schema, at.Name);
            }
            else if (parts.Count == 1)
            {
                // Unqualified columns: only if each source of the innermost SELECT is a known table, and the column is not a
                // select-list alias (ORDER BY TotalPrice) or a column of an outer SELECT (correlated subquery).
                if (scopes.Count > 1) continue; // can be part of an outer SELECT (correlated): a false alarm is not worth it
                var scope = scopes[0];
                if (scope.HasUnknownSource || scope.Aliases.Contains(name)) continue;
                var tables = scope.Tables.ToList();
                if (tables.Count == 0 || tables.Any(t => !known.ContainsKey(t))) continue;
                candidates = new List<Metadata.ColumnInfo>();
                foreach (var t in tables)
                {
                    var at = known[t];
                    candidates.AddRange(await columns(at.Db, at.Schema, at.Name));
                }
            }
            if (candidates is not { Count: > 0 } || candidates.Any(c => c.Name.IsSameName(name))) continue;

            var last = parts[^1];
            issues.Add(new Issue(last.StartOffset, last.FragmentLength, IssueKind.UnknownColumn,
                $"Invalid column name {last.Value}", name, Closest(name, candidates.Select(c => c.Name)) is { } fix ? SqlGenerator.Name(fix) : null));
        }

        return issues.OrderBy(i => i.Offset).ToList();
    }

    /// <summary>The tables and columns of the script.</summary>
    private static Walker? NamesOf(TSqlScript? script)
    {
        if (script == null) return null;
        var walker = new Walker();
        script.Accept(walker);
        return walker;
    }

    private static string Qualified(SchemaObjectName o) =>
        string.Join(".", new[] { o.DatabaseIdentifier, o.SchemaIdentifier, o.BaseIdentifier }.Where(i => i != null).Select(i => i!.Value));

    private static string Text(string sql, TSqlFragment f) => sql.Substring(f.StartOffset, f.FragmentLength);

    /// <summary>The word at a parse error (or the word before it, at the end of the text), to underline.</summary>
    private static (int Start, int Length) WordAt(string sql, int offset)
    {
        offset = Math.Clamp(offset, 0, sql.Length);
        var start = offset;
        while (start < sql.Length && char.IsWhiteSpace(sql[start])) start++;
        if (start >= sql.Length)
        {
            // An error at the end ("incorrect syntax near the end"): the last word.
            start = sql.Length;
            while (start > 0 && char.IsWhiteSpace(sql[start - 1])) start--;
            var end = start;
            while (start > 0 && !char.IsWhiteSpace(sql[start - 1])) start--;
            return (start, Math.Max(0, end - start));
        }
        var stop = start;
        while (stop < sql.Length && (char.IsLetterOrDigit(sql[stop]) || sql[stop] is '_' or '@' or '#' or '$')) stop++;
        return (start, Math.Max(1, stop - start));
    }

    /// <summary>
    /// The name nearest to <paramref name="name"/>, if it is sufficiently near to be a typing error (a maximum of one
    /// third of its letters).
    /// </summary>
    public static string? Closest(string name, IEnumerable<string> names)
    {
        string? best = null;
        var bestDistance = Math.Max(1, name.Length / 3) + 1;
        foreach (var candidate in names)
        {
            var d = Distance(name.ToLowerInvariant(), candidate.ToLowerInvariant());
            if (d >= bestDistance) continue;
            best = candidate;
            bestDistance = d;
        }
        return best;
    }

    /// <summary>The edit distance. Two adjacent letters in the opposite sequence count one time (Recieved → Received).</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    // ───────────────────────────── walking the script ─────────────────────────────

    /// <summary>The sources of one SELECT: alias (or table name) → the table, or null for a CTE / subselect / function.</summary>
    private sealed class Scope
    {
        public Dictionary<string, NamedTableReference?> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool HasUnknownSource { get; set; }
        public IEnumerable<NamedTableReference> Tables => Sources.Values.OfType<NamedTableReference>().Distinct();

        public (bool Found, NamedTableReference? Table) Find(string alias) =>
            Sources.TryGetValue(alias, out var table) ? (true, table) : (false, null);
    }

    private sealed class Walker : TSqlFragmentVisitor
    {
        private readonly HashSet<TableReference> _aliasTargets = new(); // the "o" of UPDATE o … FROM dbo.Orders o
        private readonly List<Scope> _scopes = new(); // innermost first
        private readonly HashSet<ColumnReferenceExpression> _dateparts = new();

        public List<NamedTableReference> Tables { get; } = new();
        public List<(ColumnReferenceExpression Column, List<Scope> Scopes)> Columns { get; } = new();

        /// <summary>
        /// The CTEs and tables that the script creates (CREATE TABLE, SELECT INTO). They are not in the catalog at this
        /// time.
        /// </summary>
        public HashSet<string> LocalNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(CommonTableExpression node) => LocalNames.Add(node.ExpressionName.Value);
        public override void Visit(CreateTableStatement node) => AddLocal(node.SchemaObjectName);
        public override void Visit(ViewStatementBody node) => AddLocal(node.SchemaObjectName);
        public override void Visit(CreateSynonymStatement node) => AddLocal(node.Name);
        public override void Visit(TriggerStatementBody node) => LocalNames.UnionWith(new[] { "inserted", "deleted" });
        public override void Visit(SelectStatement node)
        {
            if (node.Into != null) AddLocal(node.Into);
        }

        private void AddLocal(SchemaObjectName name)
        {
            LocalNames.Add(name.BaseIdentifier.Value);
            LocalNames.Add(Qualified(name));
        }

        public override void Visit(NamedTableReference node)
        {
            if (!_aliasTargets.Contains(node)) Tables.Add(node);
        }

        // DATEADD(day, …): the parser reads "day" as a column reference.
        public override void Visit(FunctionCall node)
        {
            if (node.FunctionName.Value.ToUpperInvariant() is "DATEADD" or "DATEDIFF" or "DATEDIFF_BIG" or "DATEPART" or "DATENAME"
                    or "DATETRUNC" or "DATE_BUCKET" &&
                node.Parameters.Count > 0 && node.Parameters[0] is ColumnReferenceExpression part)
                _dateparts.Add(part);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Regular || node.MultiPartIdentifier == null || _dateparts.Contains(node)) return;
            if (_scopes.Count > 0) Columns.Add((node, _scopes.ToList()));
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            var scope = new Scope();
            if (node.FromClause != null)
                foreach (var reference in node.FromClause.TableReferences) AddSources(scope, reference);
            foreach (var element in node.SelectElements.OfType<SelectScalarExpression>())
                if (element.ColumnName != null) scope.Aliases.Add(element.ColumnName.Value);
            _scopes.Insert(0, scope);
            base.ExplicitVisit(node);
            _scopes.RemoveAt(0);
        }

        public override void ExplicitVisit(UpdateSpecification node) => VisitChange(node, () => base.ExplicitVisit(node));
        public override void ExplicitVisit(DeleteSpecification node) => VisitChange(node, () => base.ExplicitVisit(node));
        public override void ExplicitVisit(MergeSpecification node) => InUnknownScope(() => base.ExplicitVisit(node));

        /// <summary>UPDATE or DELETE. Its target is a table, or the alias of a source in its FROM clause.</summary>
        private void VisitChange(UpdateDeleteSpecificationBase node, Action visit)
        {
            if (node.FromClause != null &&
                node.Target is NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, BaseIdentifier: { } name } } target)
            {
                var sources = new Scope();
                foreach (var reference in node.FromClause.TableReferences) AddSources(sources, reference);
                if (sources.Find(name.Value).Found) _aliasTargets.Add(target);
            }
            InUnknownScope(visit);
        }

        /// <summary>A subselect in the statement can use the columns of its tables. Thus, a name that is not in the subselect is not certain.</summary>
        private void InUnknownScope(Action visit)
        {
            _scopes.Insert(0, new Scope { HasUnknownSource = true });
            visit();
            _scopes.RemoveAt(0);
        }

        private static void AddSources(Scope scope, TableReference reference)
        {
            switch (reference)
            {
                case JoinTableReference join:
                    AddSources(scope, join.FirstTableReference);
                    AddSources(scope, join.SecondTableReference);
                    break;
                case JoinParenthesisTableReference parenthesis:
                    AddSources(scope, parenthesis.Join);
                    break;
                case NamedTableReference named:
                    var name = named.SchemaObject.BaseIdentifier?.Value ?? "";
                    scope.Sources[named.Alias?.Value ?? name] = named;
                    if (named.Alias == null) scope.Sources.TryAdd(name, named);
                    break;
                case TableReferenceWithAlias aliased:
                    scope.HasUnknownSource = true; // a subselect, function, VALUES, OPENJSON …
                    if (aliased.Alias != null) scope.Sources[aliased.Alias.Value] = null;
                    break;
                default:
                    scope.HasUnknownSource = true;
                    break;
            }
        }
    }
}
