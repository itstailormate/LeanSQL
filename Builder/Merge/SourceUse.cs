using LeanSQL.Builder.Import;

namespace LeanSQL.Builder.Merge;

/// <summary>The selections of the user for a source.</summary>
/// <param name="Target">The block of the target query that gets the box.</param>
/// <param name="Name">The name of the new CTE or subselect.</param>
/// <param name="Show">The columns of the added query that the target shows.</param>
public sealed record SourceChoices(QueryBlock Target, string Name, JoinKind Join, IReadOnlyList<JoinPair> Pairs, IReadOnlyList<string> Show);

/// <summary>The query becomes a CTE or a subselect with a box, and joins the sources of the block.</summary>
public sealed class SourceUse : MergeUse
{
    private readonly bool _isCte;

    internal SourceUse(AddedQuery added, bool isCte) : base(added) => _isCte = isCte;

    public override string Help => _isCte
        ? "A step with a name at the top of the query. Other parts can use it too."
        : "A SELECT inside FROM, in this one place.";

    /// <summary>The columns that belong together, as far as their names and types tell it.</summary>
    public IReadOnlyList<JoinPair> SuggestedPairs(QueryBlock target) => JoinSuggestion.For(Added.Main, target);

    /// <summary>The reason why more columns would break the target block. Null if it can get more columns.</summary>
    public string? FixedColumns(QueryBlock target) =>
        target.Role == BlockRole.Part && Added.Pair.To.Parts.Count > 1 ? "the parts of a UNION need the same number of columns"
        : target.ColumnList != null ? "its column names are listed after its name"
        : target.Parent?.Filters.Any(f => f is SubqueryCondition { Column: not null } s && s.Subquery == target) == true
            ? "a subselect for IN returns one column"
        : null;

    /// <summary>The target query with the added one. The name must be free: <see cref="QueryMerge.NameProblem"/>.</summary>
    public MergeResult Apply(SourceChoices choices)
    {
        var draft = new MergeDraft(Added, choices.Target, choices.Name);
        var block = draft.Block;
        var isFirst = block.Tables.Count == 0;
        var groups = block.IsGrouped || block.Distinct;
        var show = ShownColumns(draft, choices);
        if (!isFirst) TypedColumns.WriteAliases(draft, Added.Columns);

        var box = AddBox(draft);
        ShowColumns(draft, box, show);
        if (show.Count > 0 && groups)
            draft.Notes.Warn($"{draft.Label} groups its rows or removes duplicates. The new columns take part in that, so the number of rows can " +
                             "change.");
        if (!isFirst) AddJoin(draft, box, choices);
        return draft.Result(block, box, $"to {draft.Label}");
    }

    private BuilderTable AddBox(MergeDraft draft)
    {
        var block = draft.Block;
        var sql = SqlGenerator.Block(draft.Merged, block); // before the new source
        var box = block.AddSource(_isCte ? draft.AddCte() : draft.AddSubselect(block));
        // Typed SQL in the block can use the alias of a source outside it. A new source with the same alias would hide that source.
        box.Alias = QueryMerge.Free(box.Alias, a => AliasUse.Uses(sql, a) || block.Tables.Any(t => t != box && IsSame(t.Alias, a)));
        return box;
    }

    // ───────────────────────────── columns ─────────────────────────────

    /// <summary>
    /// The columns to show. A block without ticks shows all columns, also those of a new source. So its own columns get ticks first, and only
    /// the selected new ones come after them.
    /// </summary>
    private IReadOnlyList<string> ShownColumns(MergeDraft draft, SourceChoices choices)
    {
        var block = draft.Block;
        var showsAll = block.Tables.Count > 0 && block.Outputs.Count == 0;
        if (showsAll && block.HasAllColumns)
        {
            block.TickAllColumns();
            showsAll = false;
            draft.Notes.Add($"{draft.Label} shows all columns (*). They get ticks now, so that only the new columns that you select come along.");
        }
        if (showsAll)
            draft.Notes.Warn($"{draft.Label} shows all columns (*), and LeanSQL doesn't know all of them. So all columns of {draft.Name} show too, " +
                             "also without a tick.");
        if ((showsAll || choices.Show.Count > 0) && FixedColumns(choices.Target) is { } reason)
            draft.Notes.Warn($"{draft.Label} gets more columns, but {reason}. SQL Server gives an error.");
        return showsAll ? Array.Empty<string>() : choices.Show;
    }

    /// <summary>
    /// Shows the new columns. The columns that the block already shows keep their names, because other blocks can read them. If a new one
    /// has the same name, it gets a different one.
    /// </summary>
    private static void ShowColumns(MergeDraft draft, BuilderTable box, IReadOnlyList<string> show)
    {
        var outputs = draft.Block.Outputs;
        var taken = draft.Block.OutputNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = new List<string>();
        foreach (var column in show)
        {
            var output = new OutputColumn { Ref = new ColumnRef(box, column) };
            if (!taken.Add(column))
            {
                output.Alias = QueryMerge.Free($"{column}_{box.Alias}", n => taken.Contains(n) || show.Any(s => IsSame(s, n)));
                taken.Add(output.Alias);
                renamed.Add($"{column} becomes {output.Alias}");
            }
            outputs.Add(output);
        }
        if (renamed.Count > 0)
            draft.Notes.Add($"{draft.Label} already shows columns with the same name. The new ones get a different name: " +
                            $"{string.Join(", ", renamed)}.");
    }

    // ───────────────────────────── the join ─────────────────────────────

    private void AddJoin(MergeDraft draft, BuilderTable box, SourceChoices choices)
    {
        // The columns can belong to more than one table. Each table gets its own join, and the SQL puts all of them in one ON clause.
        foreach (var pairs in choices.Pairs.GroupBy(p => p.Target.Table))
            draft.Block.SetJoin(new Join
            {
                First = draft.Column(pairs.First().Target).Table,
                Second = box,
                Kind = choices.Join,
                Conditions = pairs.Select(p => new ColumnCondition { Left = new ColumnRef(box, p.Column), RightColumn = draft.Column(p.Target) })
                    .ToList<Condition>()
            });

        var columns = choices.Pairs.Select(p => p.Column).ToList();
        if (columns.Count == 0)
            draft.Notes.Warn($"There is no join, so each row of {draft.Label} is combined with each row of {draft.Name}. Add a join here or on the " +
                             "canvas.");
        else if (Added.Pair.From.Parts.Count > 1 || !JoinSuggestion.IsUnique(Added.Main, columns))
            draft.Notes.Warn($"If {draft.Name} has more than one row for the same {string.Join(" and ", columns)}, rows of {draft.Label} repeat.");
        draft.NoteCollation(choices.Pairs, "open the join and click + COLLATE");
    }

    private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
