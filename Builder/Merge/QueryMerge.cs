namespace LeanSQL.Builder.Merge;

/// <summary>A change that the merge makes, in words for the user. A warning can change the rows or needs a decision.</summary>
public sealed record MergeNote(string Text, bool IsWarning = false);

/// <summary>A condition of the join: a column of the added query equals a column of the target.</summary>
public sealed record JoinPair(string Column, ColumnRef Target);

/// <summary>What the added query becomes, if it is a source with a box.</summary>
public enum MergeKind { Cte, Subselect }

/// <summary>The selections of the user.</summary>
/// <param name="Target">The block of the target query that gets the box.</param>
/// <param name="Name">The name of the new CTE or subselect.</param>
/// <param name="Show">The columns of the added query that the target shows.</param>
public sealed record MergeChoices(MergeKind Kind, QueryBlock Target, string Name, JoinKind Join, IReadOnlyList<JoinPair> Pairs,
    IReadOnlyList<string> Show);

/// <summary>
/// The merged query. <paramref name="Block"/> is the changed or new block. The box of the added query is in it, or for a filter, in the
/// subselect of the new condition.
/// </summary>
/// <param name="Place">Where the added query went, in words after "was added": "to Main query", "as Part 2".</param>
public sealed record MergeResult(Query Query, QueryBlock Block, BuilderTable Box, string Place, IReadOnlyList<MergeNote> Notes);

/// <summary>
/// Uses a query in a different one, as a CTE, a subselect, a filter or a UNION part. The merge operates on copies. Thus, the two queries
/// never change, and the SQL that the window shows is the SQL that the user gets. Pure.
/// </summary>
public sealed partial class QueryMerge
{
    private const int MaxNameLength = 128;
    private const int MaxSuggestedLength = 100; // a number after it must also fit

    private readonly Query _to;
    private readonly string _fromTitle;
    private readonly string _toTitle;
    private readonly AddedQuery _added;
    private readonly QueryBlock _main; // the first part of the added query, before it can become SQL text
    private readonly bool _isOneSelect;

    /// <param name="to">The query that gets the other one. It can be empty.</param>
    /// <param name="readsOtherDatabases">False for Azure SQL Database, which has no names such as SalesDb.dbo.Orders.</param>
    public QueryMerge(Query from, string fromTitle, Query to, string toTitle, bool readsOtherDatabases = true)
    {
        (_to, _fromTitle, _toTitle) = (to, fromTitle, toTitle);
        _main = QueryCopy.Of(from).Parts[0];
        _isOneSelect = from.Parts.Count == 1;
        AddedQuery.WriteColumns(_main);
        Columns = _main.ResultColumns();
        Targets = to.AllBlocks().Where(b => !b.IsRaw).ToList();
        _added = new AddedQuery(from, fromTitle, to, toTitle, readsOtherDatabases);
        WhyNot = _added.WhyNot ?? (Targets.Count == 0 ? $"All parts of {toTitle} are kept as SQL, so there is no canvas for the box." : null);
    }

    /// <summary>Why the query cannot be added, in words for the user. Null if it can.</summary>
    public string? WhyNot { get; }

    /// <summary>The columns of the added query. Empty if the app does not know them.</summary>
    public IReadOnlyList<BuilderColumn> Columns { get; }

    /// <summary>The blocks of the target that can get the box. A SELECT that is kept as written cannot.</summary>
    public IReadOnlyList<QueryBlock> Targets { get; }

    // ───────────────────────────── the choices ─────────────────────────────

    /// <summary>What is wrong with the name of the new CTE or subselect. Null if there is nothing wrong.</summary>
    public string? NameProblem(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Type a name.";
        if (name.Length > MaxNameLength) return $"Use {MaxNameLength} characters or fewer.";
        return _added.TakenNames.Contains(name) ? $"{name} is already used. Type a different name." : null;
    }

    /// <summary>A free name: the title of the query without spaces.</summary>
    public string SuggestedName() =>
        Free(string.Concat(_fromTitle.Where(char.IsLetterOrDigit).Take(MaxSuggestedLength)), n => NameProblem(n) != null);

    /// <summary>The columns that belong together, as far as their names and types tell it.</summary>
    public IReadOnlyList<JoinPair> SuggestedPairs(QueryBlock target) => JoinSuggestion.For(_main, target);

    /// <summary>The reason why more columns would break the target block. Null if it can get more columns.</summary>
    public string? FixedColumns(QueryBlock target) =>
        target.Role == BlockRole.Part && _to.Parts.Count > 1 ? "the parts of a UNION need the same number of columns"
        : target.ColumnList != null ? "its column names are listed after its name"
        : target.Parent?.Filters.Any(f => f is SubqueryCondition { Column: not null } s && s.Subquery == target) == true
            ? "a subselect for IN returns one column"
        : null;

    // ───────────────────────────── the merge ─────────────────────────────

    /// <summary>The target query with the added one. Call this only if <see cref="WhyNot"/> and <see cref="NameProblem"/> are null.</summary>
    public MergeResult Apply(MergeChoices choices)
    {
        var notes = _added.Notes.ToList();
        var name = choices.Name.Trim();
        var (target, block, position) = CopyTarget(choices.Target);
        var to = target.Query;
        var source = choices.Kind == MergeKind.Cte
            ? QueryCopy.AddAsCte(_added.Ready, to, name, position)
            : QueryCopy.AddAsSubselect(_added.Ready, to, block, name, position);
        var pairs = choices.Pairs.Select(p => p with { Target = ColumnIn(target, p.Target) }).ToList();
        var box = AddBox(to, block, source, choices, pairs, notes);
        return new MergeResult(to, block, box, $"to {to.Label(block)}", notes);
    }

    /// <summary>A new copy of the target, the selected block in it, and the position for the CTEs that the added query reads.</summary>
    private (QueryCopy Target, QueryBlock Block, int Position) CopyTarget(QueryBlock selected)
    {
        var target = QueryCopy.Full(_added.Target.Query, staysInDatabase: true);
        var block = target.BlockOf(_added.Target.BlockOf(selected));
        var top = Query.TopLevel(block);
        return (target, block, top.Role == BlockRole.Cte ? target.Query.Ctes.IndexOf(top) : target.Query.Ctes.Count);
    }

    private ColumnRef ColumnIn(QueryCopy target, ColumnRef selected) => target.ColumnOf(_added.Target.ColumnOf(selected));

    private BuilderTable AddBox(Query to, QueryBlock block, QueryBlock source, MergeChoices choices, IReadOnlyList<JoinPair> joined,
        List<MergeNote> notes)
    {
        var hadSources = block.Tables.Count > 0;
        var groups = block.IsGrouped || block.Distinct;
        var show = ShownColumns(to, block, choices, hadSources, notes);
        if (hadSources) TypedColumns.WriteAliases(to, block, Columns.Select(c => c.Name), choices.Name.Trim(), notes);

        var box = block.AddSource(source,
            hadSources ? block.Tables.Max(t => t.X) + CanvasLayout.BoxWidth + CanvasLayout.ColumnGap : CanvasLayout.Margin,
            hadSources ? block.Tables.Min(t => t.Y) : CanvasLayout.Margin);
        MakeAliasFree(to, block, box);
        AddOutputs(to, block, box, show, notes);
        if (show.Count > 0 && groups)
            notes.Add(new MergeNote($"{to.Label(block)} groups its rows or removes duplicates. The new columns take part in that, so the number of " +
                                    "rows can change.", IsWarning: true));

        // The columns can belong to more than one table. Each table gets its own join, and the SQL puts all of them in one ON clause.
        foreach (var pairs in joined.GroupBy(p => p.Target.Table))
            block.SetJoin(new Join
            {
                First = pairs.Key,
                Second = box,
                Kind = choices.Join,
                Conditions = pairs.Select(p => new ColumnCondition { Left = new ColumnRef(box, p.Column), RightColumn = p.Target })
                    .ToList<Condition>()
            });
        NoteOnRows(to, block, choices, hadSources, notes);
        NoteCollation(choices.Pairs, "open the join and click + COLLATE", notes);
        return box;
    }

    /// <summary>
    /// The alias must also be free in the subselects around the block and inside it, because they can read each other's sources. Typed SQL can
    /// have an alias that the app does not know. Thus, the box does not take a name that is before a dot there.
    /// </summary>
    private static void MakeAliasFree(Query q, QueryBlock block, BuilderTable box)
    {
        var top = Query.TopLevel(block);
        var others = q.AllBlocks().Where(b => Query.TopLevel(b) == top && b != box.Block && b.Parent != box.Block).ToHashSet();
        var typed = QueryTexts.Of(q).Where(t => t.IsWritten && t.Block is { } own && others.Contains(own));
        var taken = others.SelectMany(b => b.Tables).Where(t => t != box).Select(t => t.Alias)
            .Concat(typed.SelectMany(t => TypedColumns.NamesBeforeDots(t.Text))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        box.Alias = Free(box.Alias, taken.Contains);
    }

    /// <summary>
    /// Shows the columns. The columns that the block already shows keep their names, because other blocks can read them. If a new one has
    /// the same name, it gets a different one.
    /// </summary>
    private static void AddOutputs(Query q, QueryBlock block, BuilderTable box, IReadOnlyList<string> show, List<MergeNote> notes)
    {
        var taken = block.OutputNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = new List<string>();
        foreach (var column in show)
        {
            var output = new OutputColumn { Ref = new ColumnRef(box, column) };
            if (!taken.Add(column))
            {
                output.Alias = Free($"{column}_{box.Alias}", n => taken.Contains(n) || show.Contains(n, StringComparer.OrdinalIgnoreCase));
                taken.Add(output.Alias);
                renamed.Add($"{column} becomes {output.Alias}");
            }
            block.Outputs.Add(output);
        }
        if (renamed.Count > 0)
            notes.Add(new MergeNote($"{q.Label(block)} already shows columns with the same name. The new ones get a different name: " +
                                    $"{string.Join(", ", renamed)}."));
    }

    /// <summary>The app does not know the collation of a column. Two databases often have a different one.</summary>
    private void NoteCollation(IEnumerable<JoinPair> pairs, string solution, List<MergeNote> notes) =>
        NoteCollation(pairs.Select(p => (p.Column, Columns.FirstOrDefault(c => c.Name == p.Column)?.Type ?? "",
            p.Target.Table.Column(p.Target.Column)?.Type ?? "")), solution, notes);

    private void NoteCollation(IEnumerable<(string Name, string Type, string OtherType)> columns, string solution, List<MergeNote> notes)
    {
        if (_added.OtherDatabase == null) return;
        var texts = columns.Where(c => JoinSuggestion.AreTexts(c.Type, c.OtherType)).Select(c => c.Name).ToList();
        if (texts.Count > 0)
            notes.Add(new MergeNote($"{string.Join(" and ", texts)}: text from two databases. If SQL Server reports a collation conflict, " +
                                    $"{solution}."));
    }

    private void NoteOnRows(Query to, QueryBlock block, MergeChoices choices, bool hadSources, List<MergeNote> notes)
    {
        if (!hadSources) return;
        if (choices.Pairs.Count == 0)
            notes.Add(new MergeNote($"There is no join, so each row of {to.Label(block)} is combined with each row of {choices.Name.Trim()}. " +
                                    "Add a join here or on the canvas.", IsWarning: true));
        else if (!_isOneSelect || !JoinSuggestion.IsUnique(_main, choices.Pairs.Select(p => p.Column)))
        {
            var columns = string.Join(" and ", choices.Pairs.Select(p => p.Column));
            notes.Add(new MergeNote($"If {choices.Name.Trim()} has more than one row for the same {columns}, rows of {to.Label(block)} repeat.",
                IsWarning: true));
        }
    }

    /// <summary>
    /// The columns to show. A block without ticks shows all columns, also those of a new source. So its own columns get ticks first, and only
    /// the selected new ones come after them.
    /// </summary>
    private IReadOnlyList<string> ShownColumns(Query to, QueryBlock block, MergeChoices choices, bool hadSources, List<MergeNote> notes)
    {
        var showsAll = hadSources && block.Outputs.Count == 0;
        if (showsAll && block.HasAllColumns)
        {
            block.Outputs.AddRange(block.AllColumns().Select(c => new OutputColumn { Ref = c }));
            notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*). They get ticks now, so that only the new columns that you select " +
                                    "come along."));
            showsAll = false;
        }
        if (showsAll)
            notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*), and LeanSQL doesn't know all of them. So all columns of " +
                                    $"{choices.Name.Trim()} show too, also without a tick.", IsWarning: true));
        if ((showsAll || choices.Show.Count > 0) && FixedColumns(choices.Target) is { } reason)
            notes.Add(new MergeNote($"{to.Label(block)} gets more columns, but {reason}. SQL Server gives an error.", IsWarning: true));
        return showsAll ? Array.Empty<string>() : choices.Show;
    }

    // ───────────────────────────── names ─────────────────────────────

    /// <summary>The name, or the name with the first number that makes it free.</summary>
    internal static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (var n = 2; ; n++)
            if (!isTaken($"{name}{n}")) return $"{name}{n}";
    }
}
