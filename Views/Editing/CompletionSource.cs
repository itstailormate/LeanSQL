using System.Text.RegularExpressions;
using System.Windows.Media;
using LeanSQL.Builder;
using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>Kinds of autocomplete entries, in the order they're listed when equally good matches.</summary>
public enum EntryKind { Alias, Column, Table, Function, Type, Keyword }

/// <summary>One autocomplete entry: what is inserted, how it's listed, and what the side panel says about it.</summary>
public sealed record CompletionEntry(string Text, EntryKind Kind, string Detail, string? Display = null)
{
    public string Label => Display ?? Text;

    /// <summary>The name part matched against what's typed: Orders in dbo.Orders.</summary>
    public string LastPart => Text.LastIndexOf('.') is var dot and >= 0 ? Text[(dot + 1)..] : Text;

    public string Mark => Kind switch
    {
        EntryKind.Alias => "≡",
        EntryKind.Column => "▪",
        EntryKind.Table => "▦",
        EntryKind.Function => "ƒ",
        EntryKind.Type => "τ",
        _ => "·"
    };

    public Brush MarkBrush => Theme.Brush(Kind switch
    {
        EntryKind.Alias => "Lean.AccentBrush",
        EntryKind.Column => "Icon.Key",
        EntryKind.Table => "Icon.Table",
        EntryKind.Function => "Syntax.Function",
        EntryKind.Type => "Syntax.Type",
        _ => "Syntax.Keyword"
    });

    public string KindText => Kind switch
    {
        EntryKind.Alias => "alias",
        EntryKind.Column => "column",
        EntryKind.Table => "table",
        EntryKind.Function => "function",
        EntryKind.Type => "type",
        _ => "keyword"
    };

    public FunctionInfo? Function => Kind == EntryKind.Function ? FunctionCatalog.Find(Text) : null;
}

/// <summary>
/// What autocomplete offers at a spot in a query: the aliases and columns of the tables the query
/// reads, the database's tables and views, built-in functions, types and keywords. Pure apart from
/// the catalog, which is loaded once per server and database and shared by every tab.
/// </summary>
public static partial class CompletionSource
{
    /// <param name="qualifier">The name before a dot at the caret (an alias, a table or a schema), or null.</param>
    public static async Task<List<CompletionEntry>> EntriesAsync(ServerSession session, string database, string text, string? qualifier)
    {
        var derived = DerivedTables.Find(text);
        var sources = Sources(text, derived);
        var resolver = new ColumnResolver(derived, database, async (db, schema, table) =>
            (await SqlCatalog.ColumnsAsync(session, db, schema, table)).Select(c => new SourceColumn(c.Name, c.Type)).ToList());
        var entries = new List<CompletionEntry>();

        if (qualifier != null)
        {
            // alias. / table. / cte. → its columns
            var source = sources.GetValueOrDefault(qualifier)
                         ?? (derived.ContainsKey(qualifier) ? new Source(null, null, qualifier, qualifier) : null);
            if (source != null)
            {
                foreach (var column in await resolver.ColumnsAsync(source))
                    entries.Add(new CompletionEntry(SqlGenerator.Name(column.Name), EntryKind.Column, $"{qualifier}.{column.Name}{TypeText(column)}"));
                return entries;
            }
            // schema. → its tables and views
            foreach (var o in await SqlCatalog.ObjectsAsync(session, database))
                if (string.Equals(o.Schema, qualifier, StringComparison.OrdinalIgnoreCase))
                    entries.Add(new CompletionEntry(SqlGenerator.Name(o.Name), EntryKind.Table, $"{o.Schema}.{o.Name}"));
            return entries;
        }

        // Aliases first: typing "oi" should offer oi, not every column that contains "oi".
        foreach (var (alias, source) in sources)
        {
            var isAlias = !string.Equals(alias, source.Table, StringComparison.OrdinalIgnoreCase);
            var of = derived.GetValueOrDefault(source.Table) is { } d && source.Schema == null ? $"{d.Name} ({d.KindText})" : source.FullName;
            if (isAlias) entries.Add(new CompletionEntry(SqlGenerator.Name(alias), EntryKind.Alias, $"alias of {of}", $"{alias} → {of}"));
        }

        // CTEs and subselects, with the columns they return.
        foreach (var d in derived.Values)
        {
            var columns = string.Join(", ", (await resolver.DerivedColumnsAsync(d)).Select(c => c.Name));
            var detail = $"{d.KindText}{(columns.Length > 0 ? "\n" + columns : "")}";
            entries.Add(d.IsCte
                ? new CompletionEntry(SqlGenerator.Name(d.Name), EntryKind.Table, detail, $"{d.Name}  (CTE)")
                : new CompletionEntry(SqlGenerator.Name(d.Name), EntryKind.Alias, detail, $"{d.Name} → (subselect)"));
        }

        // Columns of the sources the query uses (one entry per name, listing the sources that have it).
        var lookups = sources.Values.Distinct().Select(async s => (Source: s, Columns: await resolver.ColumnsAsync(s)));
        var byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, columns) in await Task.WhenAll(lookups))
            foreach (var column in columns)
            {
                if (!byName.TryGetValue(column.Name, out var where)) byName[column.Name] = where = new List<string>();
                where.Add($"{source.Alias}.{column.Name}{TypeText(column)}");
            }
        foreach (var (name, where) in byName)
            entries.Add(new CompletionEntry(SqlGenerator.Name(name), EntryKind.Column, string.Join("\n", where.Distinct())));

        foreach (var o in await SqlCatalog.ObjectsAsync(session, database))
            entries.Add(new CompletionEntry($"{SqlGenerator.Name(o.Schema)}.{SqlGenerator.Name(o.Name)}", EntryKind.Table, "table or view"));
        foreach (var function in SqlWords.Functions)
            entries.Add(new CompletionEntry(function, EntryKind.Function, "function"));
        foreach (var type in SqlWords.Types)
            entries.Add(new CompletionEntry(type, EntryKind.Type, "data type"));
        foreach (var keyword in SqlWords.Keywords.Where(k => !SqlWords.Functions.Contains(k)))
            entries.Add(new CompletionEntry(keyword, EntryKind.Keyword, "keyword"));
        return entries;
    }

    private static string TypeText(SourceColumn column) => column.Type.Length > 0 ? $" · {column.Type}" : "";

    /// <summary>Warms the table list in the background, so the first list opens quickly.</summary>
    public static void Preload(ServerSession session, string database) => _ = SqlCatalog.ObjectsAsync(session, database);

    /// <summary>
    /// The entries matching what's typed: names starting with it first, then names containing it;
    /// within each, aliases, columns, tables, functions, types and keywords, then alphabetically.
    /// </summary>
    public static List<CompletionEntry> Filter(IEnumerable<CompletionEntry> entries, string typed, int limit = 300)
    {
        if (typed.Length == 0)
            return entries.OrderBy(e => e.Kind).ThenBy(e => e.Text, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();

        static int Score(CompletionEntry e, string typed)
        {
            var name = e.Text.Trim('[', ']');
            var last = e.LastPart.Trim('[', ']');
            if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) || last.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 0;
            return name.Contains(typed, StringComparison.OrdinalIgnoreCase) ? 1 : -1;
        }

        return entries.Select(e => (Entry: e, Score: Score(e, typed)))
            .Where(x => x.Score >= 0)
            .OrderBy(x => x.Score).ThenBy(x => x.Entry.Kind).ThenBy(x => x.Entry.Text.Length).ThenBy(x => x.Entry.Text, StringComparer.OrdinalIgnoreCase)
            .Take(limit).Select(x => x.Entry).ToList();
    }

    // ───────────────────────────── the query's sources ─────────────────────────────

    public sealed record Source(string? Database, string? Schema, string Table, string Alias)
    {
        public string FullName => string.Join(".", new[] { Database, Schema, Table }.Where(p => !string.IsNullOrEmpty(p)));
    }

    /// <summary>
    /// What the query reads, by alias and by name: FROM / JOIN / APPLY / UPDATE / INTO name [AS] alias (a table,
    /// a view or a CTE), plus each subselect in FROM by its alias.
    /// </summary>
    public static Dictionary<string, Source> Sources(string text) => Sources(text, DerivedTables.Find(text));

    public static Dictionary<string, Source> Sources(string text, IReadOnlyDictionary<string, DerivedTable> derived)
    {
        var map = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SourcePattern().Matches(text))
        {
            var parts = NamePart().Matches(m.Groups["name"].Value).Select(p => p.Value.Trim('[', ']')).ToList();
            if (parts.Count == 0) continue;
            var table = parts[^1];
            var schema = parts.Count >= 2 ? parts[^2] : null;
            var database = parts.Count >= 3 ? parts[^3] : null;
            var alias = m.Groups["alias"].Success ? m.Groups["alias"].Value.Trim('[', ']') : null;
            if (alias != null && (SqlWords.Keywords.Contains(alias) || SqlWords.Unreserved.Contains(alias))) alias = null; // FROM t WHERE …

            var source = new Source(database, schema, table, alias ?? table);
            map[table] = source;
            if (alias != null) map[alias] = source;
        }
        foreach (var subselect in derived.Values.Where(d => !d.IsCte))
            map.TryAdd(subselect.Name, new Source(null, null, subselect.Name, subselect.Name));
        return map;
    }

    [GeneratedRegex(@"\b(?:FROM|JOIN|APPLY|UPDATE|INTO)\s+(?<name>(?:\[[^\]]+\]|[\w#]+)(?:\s*\.\s*(?:\[[^\]]+\]|\w+)){0,2})(?:\s+(?:AS\s+)?(?<alias>\[[^\]]+\]|\w+))?", RegexOptions.IgnoreCase)]
    private static partial Regex SourcePattern();

    [GeneratedRegex(@"\[[^\]]+\]|[\w#]+")]
    private static partial Regex NamePart();
}

/// <summary>A column a source offers: its name, and its type when known ("" for a CTE's calculated column).</summary>
public sealed record SourceColumn(string Name, string Type);

/// <summary>
/// The columns of a query's sources: tables and views from the catalog, CTEs and subselects from the SELECT
/// inside them (their own column list first; a * expanded from that SELECT's sources, a few levels deep).
/// </summary>
public sealed class ColumnResolver(
    IReadOnlyDictionary<string, DerivedTable> derived,
    string database,
    Func<string, string, string, Task<List<SourceColumn>>> catalog)
{
    private const int MaxDepth = 4; // CTEs reading CTEs reading … (and a recursive CTE reading itself)

    public Task<IReadOnlyList<SourceColumn>> ColumnsAsync(CompletionSource.Source source) => ColumnsAsync(source, 0);

    public Task<IReadOnlyList<SourceColumn>> DerivedColumnsAsync(DerivedTable table) => DerivedColumnsAsync(table, 0);

    private async Task<IReadOnlyList<SourceColumn>> ColumnsAsync(CompletionSource.Source source, int depth)
    {
        if (source.Database == null && source.Schema == null && derived.TryGetValue(source.Table, out var table))
            return await DerivedColumnsAsync(table, depth);
        return await catalog(source.Database ?? database, source.Schema ?? "dbo", source.Table);
    }

    private async Task<IReadOnlyList<SourceColumn>> DerivedColumnsAsync(DerivedTable table, int depth)
    {
        if (table.ListedColumns != null) return table.ListedColumns.Select(c => new SourceColumn(c, "")).ToList();
        if (depth > MaxDepth || DerivedTables.SelectItems(table.Body) is not { } items) return Array.Empty<SourceColumn>();

        var columns = new List<SourceColumn>();
        Dictionary<string, CompletionSource.Source>? inner = null;
        foreach (var item in items)
        {
            if (!item.IsStar)
            {
                columns.Add(new SourceColumn(item.Name!, ""));
                continue;
            }
            inner ??= CompletionSource.Sources(table.Body); // what this SELECT reads (CTE names still resolve through the whole script)
            var expanded = item.Qualifier != null
                ? inner.TryGetValue(item.Qualifier, out var one) ? new[] { one } : Array.Empty<CompletionSource.Source>()
                : inner.Values.Distinct().ToArray();
            foreach (var source in expanded)
                columns.AddRange(await ColumnsAsync(source, depth + 1));
        }
        return columns;
    }
}
