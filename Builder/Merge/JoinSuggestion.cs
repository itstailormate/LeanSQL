namespace LeanSQL.Builder.Merge;

/// <summary>Finds the columns that join a query to a block or filter it, and tells if a join can repeat rows. Pure.</summary>
internal static class JoinSuggestion
{
    /// <summary>
    /// The pairs with the same name and a type that fits. For a grouped query, these are all the columns that it groups by, because
    /// only together they give one row. For other queries, it is the one pair that is most like a key: tables often have more columns with
    /// the same name (EndDate, Status) that do not belong in a join.
    /// </summary>
    public static IReadOnlyList<JoinPair> For(QueryBlock main, QueryBlock target)
    {
        var matches = Matches(main, target);
        var pairs = main.IsGrouped ? matches : matches.Where(m => m.Score > 0).OrderByDescending(m => m.Score).Take(1);
        return pairs.Select(m => m.Pair).ToList();
    }

    /// <summary>
    /// The one pair for a filter: the columns that are most like a key. If the query has only one column, an equal name is sufficient.
    /// </summary>
    public static JoinPair? ForFilter(QueryBlock main, QueryBlock target) =>
        Matches(main, target).OrderByDescending(m => m.Score).FirstOrDefault(m => m.Score > 0 || Named(main).Count == 1).Pair;

    /// <summary>The columns with the same name and a type that fits.</summary>
    private static IReadOnlyList<(JoinPair Pair, int Score)> Matches(QueryBlock main, QueryBlock target) =>
        Named(main)
            .Where(c => c.Output is not { Agg: not Aggregate.None })
            .Select(c => (Column: c, Target: Match(c, target)))
            .Where(m => m.Target != null)
            .Select(m => (Pair: new JoinPair(m.Column.Name, m.Target!), Score: Score(m.Column, m.Target!)))
            .ToList();

    /// <summary>
    /// True if the query certainly has no more than one row for the same values of the columns. False if the app cannot know it.
    /// </summary>
    public static bool IsUnique(QueryBlock main, IEnumerable<string> columns)
    {
        if (main.IsRaw) return false;
        var joined = columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = Named(main);
        if (main.IsGrouped)
            return all.Where(c => c.Output is { Agg: Aggregate.None } o && !SqlGenerator.IsConstant(o)).All(c => joined.Contains(c.Name));
        if (main.Distinct && all.All(c => joined.Contains(c.Name))) return true;

        if (main.Tables is not [{ Kind: SourceKind.Table } table]) return false;
        var key = table.Columns.Where(c => c.IsPrimaryKey).ToList();
        return key.Count > 0 && key.All(k => all.Any(c => c.Source == k && c.Output is not { Steps.Count: > 0 } && joined.Contains(c.Name)));
    }

    /// <summary>A column of the result. <paramref name="Source"/> is the column of the table that it shows, if there is one.</summary>
    private sealed record NamedColumn(string Name, string Type, BuilderColumn? Source, OutputColumn? Output);

    private static IReadOnlyList<NamedColumn> Named(QueryBlock main)
    {
        var columns = main.ResultColumns();
        if (main.IsRaw) return columns.Select(c => new NamedColumn(c.Name, c.Type, null, null)).ToList();
        if (main.Outputs.Count == 0) return main.Tables.SelectMany(t => t.Columns).Select(c => new NamedColumn(c.Name, c.Type, c, null)).ToList();
        return main.Outputs
            .Select((o, i) => new NamedColumn(columns[i].Name, columns[i].Type, o.Ref is { } r ? r.Table.Column(r.Column) : null, o)).ToList();
    }

    /// <summary>The column of the target with the same name. A key comes before other columns.</summary>
    private static ColumnRef? Match(NamedColumn column, QueryBlock target) =>
        target.Tables
            .Select(t => (Table: t, Column: t.FindColumn(column.Name)))
            .Where(t => t.Column != null && Fits(column.Type, t.Column.Type))
            .OrderByDescending(t => IsKey(t.Column))
            .Select(t => new ColumnRef(t.Table, t.Column!.Name))
            .FirstOrDefault();

    /// <summary>2 for a key, 1 for a name that ends with Id, 0 for a column that does not join.</summary>
    private static int Score(NamedColumn column, ColumnRef target)
    {
        // Each table can have an Id, and they do not belong together. A date in a key is usually for the history of a row.
        if (column.Name.Equals("Id", StringComparison.OrdinalIgnoreCase) || Family(column.Type) == "date") return 0;
        if (IsKey(column.Source) || IsKey(target.Table.Column(target.Column))) return 2;
        return column.Name.EndsWith("Id", StringComparison.Ordinal) || column.Name.EndsWith("ID", StringComparison.Ordinal) ||
               column.Name.EndsWith("_id", StringComparison.Ordinal) ? 1 : 0;
    }

    private static bool IsKey(BuilderColumn? column) => column is { IsPrimaryKey: true } or { IsForeignKey: true };

    /// <summary>The types can be compared without an error. A type that the app does not know fits with all types.</summary>
    internal static bool Fits(string a, string b) => Family(a) is not { } first || Family(b) is not { } second || first == second;

    /// <summary>The two columns are certainly texts, so SQL Server compares them with a collation.</summary>
    internal static bool AreTexts(string a, string b) => Family(a) == "text" && Family(b) == "text";

    private static string? Family(string type) => TypedValue.BaseType(type) switch
    {
        "" or "expression" => null,
        "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "time" => "date",
        "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "sysname" => "text",
        _ when TypedValue.IsNumericType(type) => "number",
        var other => other
    };
}
