using System.Text.RegularExpressions;
using System.Windows.Media;
using LeanSQL.Builder;
using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>The types of autocomplete entries, in their list sequence if the matches are equally good.</summary>
public enum EntryKind { Alias, Column, Table, Function, Type, Keyword }

/// <summary>One autocomplete entry: the inserted text, the text in the list, and the text in the side panel.</summary>
public sealed record CompletionEntry(string Text, EntryKind Kind, string Detail, string? Display = null)
{
    public string Label => Display ?? Text;

    /// <summary>The name part that the app compares with the typed text: Orders in dbo.Orders.</summary>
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
/// The autocomplete entries at a point in a query: the aliases and columns of the tables that the query
/// reads, the tables and views of the database, built-in functions, types and keywords. This has no side effects, but it uses
/// the catalog. The app loads the catalog one time for each server and database, and all tabs share it.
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

        // Aliases first: if you type "oi", the list must show oi, not all columns that contain "oi".
        foreach (var (alias, source) in sources)
        {
            var isAlias = !string.Equals(alias, source.Table, StringComparison.OrdinalIgnoreCase);
            var of = derived.GetValueOrDefault(source.Table) is { } d && source.Schema == null ? $"{d.Name} ({d.KindText})" : source.FullName;
            if (isAlias) entries.Add(new CompletionEntry(SqlGenerator.Name(alias), EntryKind.Alias, $"alias of {of}", $"{alias} → {of}"));
        }

        // CTEs and subselects, with the columns that they return.
        foreach (var d in derived.Values)
        {
            var columns = string.Join(", ", (await resolver.DerivedColumnsAsync(d)).Select(c => c.Name));
            var detail = $"{d.KindText}{(columns.Length > 0 ? "\n" + columns : "")}";
            entries.Add(d.IsCte
                ? new CompletionEntry(SqlGenerator.Name(d.Name), EntryKind.Table, detail, $"{d.Name}  (CTE)")
                : new CompletionEntry(SqlGenerator.Name(d.Name), EntryKind.Alias, detail, $"{d.Name} → (subselect)"));
        }

        // The columns of the sources that the query uses (one entry for each name, with a list of the sources that have it).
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

    /// <summary>Loads the table list in the background. Thus, the first list opens quickly.</summary>
    public static void Preload(ServerSession session, string database) => _ = SqlCatalog.ObjectsAsync(session, database);

    /// <summary>
    /// The entries that match the typed text. First the names that start with it, then the names that contain it.
    /// In each group: aliases, columns, tables, functions, types and keywords, then in alphabetical sequence.
    /// </summary>
    public static List<CompletionEntry> Filter(IEnumerable<CompletionEntry> entries, string typed, int limit = 300)
    {
        if (typed.Length == 0)
            return entries.OrderBy(e => e.Kind).ThenBy(e => e.Text, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();

        static int Score(CompletionEntry e, string typed)
        {
            var name = e.Text.Trim('[', ']');
            var last = e.LastPart.Trim('[', ']');
            if (name.Equals(typed, StringComparison.OrdinalIgnoreCase) || last.Equals(typed, StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) || last.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 1;
            return name.Contains(typed, StringComparison.OrdinalIgnoreCase) ? 2 : -1;
        }

        return entries.Select(e => (Entry: e, Score: Score(e, typed)))
            .Where(x => x.Score >= 0)
            .OrderBy(x => x.Score).ThenBy(x => x.Entry.Kind).ThenBy(x => x.Entry.Text.Length).ThenBy(x => x.Entry.Text, StringComparer.OrdinalIgnoreCase)
            .Take(limit).Select(x => x.Entry).ToList();
    }

    /// <summary>
    /// True if Enter closes the list and makes a new line, because the word is complete: END stays END. A function gets its brackets.
    /// If a letter follows the cursor, a new line would split the word.
    /// </summary>
    public static bool EnterMakesNewLine(CompletionEntry selected, string word, bool letterFollows) =>
        !letterFollows && selected.Kind != EntryKind.Function && selected.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── the query's sources ─────────────────────────────

    public sealed record Source(string? Database, string? Schema, string Table, string Alias)
    {
        public string FullName => string.Join(".", new[] { Database, Schema, Table }.Where(p => !string.IsNullOrEmpty(p)));
    }

    /// <summary>
    /// The sources that the query reads, by alias and by name: FROM / JOIN / APPLY / UPDATE / INTO name [AS] alias (a table,
    /// a view or a CTE), and also each subselect in FROM by its alias.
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

/// <summary>A column of a source: its name, and its type if known ("" for a calculated column of a CTE).</summary>
public sealed record SourceColumn(string Name, string Type);

/// <summary>
/// The columns of the sources of a query. Tables and views come from the catalog. CTEs and subselects come from the SELECT
/// in them (first their own column list. A * expands from the sources of that SELECT, to a few levels).
/// </summary>
public sealed class ColumnResolver(
    IReadOnlyDictionary<string, DerivedTable> derived,
    string database,
    Func<string, string, string, Task<List<SourceColumn>>> catalog)
{
    private const int MaxDepth = 4; // CTEs that read CTEs that read … (and a recursive CTE that reads itself)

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
            inner ??= CompletionSource.Sources(table.Body); // the sources that this SELECT reads (CTE names still resolve through the full script)
            var expanded = item.Qualifier != null
                ? inner.TryGetValue(item.Qualifier, out var one) ? new[] { one } : Array.Empty<CompletionSource.Source>()
                : inner.Values.Distinct().ToArray();
            foreach (var source in expanded)
                columns.AddRange(await ColumnsAsync(source, depth + 1));
        }
        return columns;
    }
}
