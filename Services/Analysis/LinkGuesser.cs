namespace LeanSQL.Services.Analysis;

/// <summary>A link that the schema map guesses from names. It is never a real foreign key, and it never moves the layout.</summary>
public sealed record GuessedLink(int ChildId, int ChildColumn, int ParentId, int ParentColumn, int Score, string Reason);

/// <summary>
/// Guesses links from column names to tables with a key on one column (§9 of the design; date and time key columns are not used).
/// The scores: the name of the key itself (95), or for a bare ID key, the table name + Id / _Id (90). Singular/plural
/// form −5. The table name
/// without its app prefix −10. Same schema +5. Child column with an index +5. More than one matching table −25. The maximum is 100.
/// There is never a link for: a type mismatch, a column with a real foreign key, a column that is the single-column primary
/// key of its own table, a pair that a real foreign key already joins (in one of the two directions), the own table of
/// the column, generic names.
/// The method returns only scores of <see cref="DrawFrom"/> or more. Pure.
/// </summary>
public static class LinkGuesser
{
    public const int DrawFrom = 75;

    public static IReadOnlyList<string> GenericNames { get; } =
        ["Id", "Code", "Name", "Type", "Status", "CreatedBy", "ModifiedBy", "UpdatedBy"];

    private static readonly HashSet<string> Generic = new(GenericNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>Date and time types. They are never a key column for guessing.</summary>
    private static readonly HashSet<string> DateTypes = new(StringComparer.OrdinalIgnoreCase)
        { "date", "time", "datetime", "datetime2", "smalldatetime", "datetimeoffset" };

    /// <summary>
    /// The key of each table for guessing: its primary key without date and time columns, if exactly one column stays. Thus, a
    /// history table with the key (EndDate, PERSONID) gets the key PERSONID. A key with only dates is not a key.
    /// </summary>
    private static IEnumerable<(AnalysedTable Table, AnalysedColumn Key)> Keys(DatabasePicture p)
    {
        foreach (var index in p.Indexes.Where(i => i.IsPrimaryKey))
        {
            if (p.Table(index.ObjectId) is not { } table) continue;
            var keyColumns = index.KeyColumnIds.Select(table.Column).OfType<AnalysedColumn>().Where(c => !DateTypes.Contains(c.DataType)).ToList();
            if (keyColumns.Count == 1) yield return (table, keyColumns[0]);
        }
    }

    /// <summary>A name that points to a parent key, with its base score and the words for the reason.</summary>
    private sealed record Target(AnalysedTable Table, AnalysedColumn Key, int Score, string Reason);

    /// <param name="samePrefixOnly">Only between tables with the same app prefix (a Database Analyzer setting). Then the
    /// penalty "more than one table can match" also counts only tables with that prefix.</param>
    public static IReadOnlyList<GuessedLink> Guess(DatabasePicture p, bool samePrefixOnly = false)
    {
        var targets = new Dictionary<string, List<Target>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, Target t)
        {
            if (Generic.Contains(name)) return;
            if (!targets.TryGetValue(name, out var list)) targets[name] = list = new List<Target>();
            list.Add(t);
        }

        var keys = Keys(p).ToList();
        foreach (var (table, key) in keys)
        {
            Add(key.Name, new Target(table, key, 95, $"{key.Name} is the key of {table.Name}"));
            if (!key.Name.Equals("Id", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (var (form, penalty, words) in TableNameForms(table.Name))
            {
                var reason = $"matches table {table.Name} (+Id){words}";
                Add(form + "Id", new Target(table, key, 90 - penalty, reason));
                Add(form + "_Id", new Target(table, key, 90 - penalty, reason));
            }
        }

        var hasFk = p.ForeignKeys.SelectMany(f => f.Columns.Select(c => (f.ChildId, c.Child))).ToHashSet();
        // The key of a table is always the "one" side of a shared name, never a pointer. Without this rule, tables
        // that share a key name (1:1 extension tables, RowId in all tables) get 100% guesses in the two directions.
        var ownKey = keys.Select(k => (k.Table.ObjectId, k.Key.Ordinal)).ToHashSet();
        // Column pairs that a real foreign key already joins, in one of the two directions.
        var realPairs = p.ForeignKeys.SelectMany(f => f.Columns.SelectMany(c => new[]
            { (f.ChildId, c.Child, f.ParentId, c.Parent), (f.ParentId, c.Parent, f.ChildId, c.Child) })).ToHashSet();
        var indexedFirst = p.Indexes.Where(i => i.KeyColumnIds.Count > 0).Select(i => (i.ObjectId, i.KeyColumnIds[0])).ToHashSet();

        var result = new List<GuessedLink>();
        foreach (var child in p.Tables)
        foreach (var column in child.Columns)
        {
            if (Generic.Contains(column.Name) || hasFk.Contains((child.ObjectId, column.Ordinal)) ||
                ownKey.Contains((child.ObjectId, column.Ordinal))) continue;
            if (!targets.TryGetValue(column.Name, out var candidates)) continue;

            // The best match for each parent table. The own table of the column and other types never count.
            var perParent = candidates
                .Where(t => t.Table.ObjectId != child.ObjectId &&
                            (!samePrefixOnly || string.Equals(t.Table.Prefix, child.Prefix, StringComparison.OrdinalIgnoreCase)) &&
                            !realPairs.Contains((child.ObjectId, column.Ordinal, t.Table.ObjectId, t.Key.Ordinal)) &&
                            string.Equals(t.Key.DataType, column.DataType, StringComparison.OrdinalIgnoreCase))
                .GroupBy(t => t.Table.ObjectId)
                .Select(g => g.MaxBy(t => t.Score)!)
                .ToList();
            if (perParent.Count == 0) continue;

            var indexed = indexedFirst.Contains((child.ObjectId, column.Ordinal));
            foreach (var t in perParent)
            {
                var score = t.Score;
                var reason = $"{column.Name}: {t.Reason}";
                if (string.Equals(t.Table.Schema, child.Schema, StringComparison.OrdinalIgnoreCase)) { score += 5; reason += ", same schema"; }
                if (indexed) { score += 5; reason += ", column indexed"; }
                if (perParent.Count > 1) { score -= 25; reason += $", {perParent.Count} tables could match"; }
                score = Math.Min(score, 100);
                if (score >= DrawFrom)
                    result.Add(new GuessedLink(child.ObjectId, column.Ordinal, t.Table.ObjectId, t.Key.Ordinal, score, reason));
            }
        }
        return result;
    }

    /// <summary>The table name as written, its singular/plural forms (−5), and the same names without the app prefix (−10).</summary>
    private static IEnumerable<(string Form, int Penalty, string Words)> TableNameForms(string table)
    {
        var bases = new List<(string Name, int Penalty, string Words)> { (table, 0, "") };
        var underscore = table.IndexOf('_');
        if (underscore > 0 && underscore < table.Length - 1) bases.Add((table[(underscore + 1)..], 10, ", no prefix"));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, penalty, words) in bases)
        {
            if (seen.Add(name)) yield return (name, penalty, words);
            foreach (var other in OtherNumber(name))
                if (seen.Add(other)) yield return (other, penalty + 5, ", plural" + words);
        }
    }

    /// <summary>
    /// Orders → Order, Categories → Category, Status → Statu (this is not a problem: no column has the name StatuId).
    /// Also the opposite direction.
    /// </summary>
    private static IEnumerable<string> OtherNumber(string name)
    {
        if (name.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && name.Length > 3) yield return name[..^3] + "y";
        else if (name.EndsWith('s') || name.EndsWith('S')) { if (name.Length > 1) yield return name[..^1]; }
        else if (name.EndsWith('y') || name.EndsWith('Y')) yield return name[..^1] + "ies";
        else yield return name + "s";
    }
}
