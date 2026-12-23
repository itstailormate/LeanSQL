using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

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

/// <summary>The selections of the user for a filter: "column IN (the added query)", or NOT IN.</summary>
/// <param name="Target">The block of the target query that gets the condition.</param>
/// <param name="Name">The name of the subselect with the added query.</param>
public sealed record FilterChoices(QueryBlock Target, string Name, JoinPair Pair, bool Not);

/// <summary>
/// The merged query. <paramref name="Block"/> is the changed block. The box of the added query is in it, or for a filter, in the subselect
/// of the new condition.
/// </summary>
public sealed record MergeResult(Query Query, QueryBlock Block, BuilderTable Box, IReadOnlyList<MergeNote> Notes);

/// <summary>
/// Uses a query in a different one, as a CTE, a subselect or a filter. The merge operates on copies. Thus, the two queries never change, and the
/// SQL that the window shows is the SQL that the user gets. Pure.
/// </summary>
public sealed class QueryMerge
{
    private const int MaxNameLength = 128;
    private const int MaxSuggestedLength = 100; // a number after it must also fit

    private readonly Query _to;
    private readonly string _fromTitle;
    private readonly AddedQuery _added;
    private readonly QueryBlock _main; // the first part of the added query, before it can become SQL text
    private readonly bool _isOneSelect;

    /// <param name="to">The query that gets the other one. It can be empty.</param>
    /// <param name="readsOtherDatabases">False for Azure SQL Database, which has no names such as SalesDb.dbo.Orders.</param>
    public QueryMerge(Query from, string fromTitle, Query to, string toTitle, bool readsOtherDatabases = true)
    {
        (_to, _fromTitle) = (to, fromTitle);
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

    /// <summary>The two columns that a filter compares. Null if no pair is certain enough.</summary>
    public JoinPair? SuggestedFilter(QueryBlock target) => JoinSuggestion.ForFilter(_main, target);

    /// <summary>Why the query cannot filter this block. Null if it can.</summary>
    public string? WhyNoFilter(QueryBlock target) =>
        Columns.Count == 0 ? $"LeanSQL doesn't know the columns of {_fromTitle}, so there is nothing to compare."
        : !target.AllColumns().Any() ? $"{_to.Label(target)} has no columns to compare yet."
        : null;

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
        return new MergeResult(to, block, box, notes);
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

        var box = block.AddSource(source,
            hadSources ? block.Tables.Max(t => t.X) + CanvasLayout.BoxWidth + CanvasLayout.ColumnGap : CanvasLayout.Margin,
            hadSources ? block.Tables.Min(t => t.Y) : CanvasLayout.Margin);
        block.Outputs.AddRange(show.Select(column => new OutputColumn { Ref = new ColumnRef(box, column) }));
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
        return box;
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
    /// The columns to show. A block without ticks shows all columns. With only the new ticks it would lose its own columns, so they get
    /// ticks first.
    /// </summary>
    private IReadOnlyList<string> ShownColumns(Query to, QueryBlock block, MergeChoices choices, bool hadSources, List<MergeNote> notes)
    {
        if (choices.Show.Count == 0) return choices.Show;
        if (FixedColumns(choices.Target) is { } reason)
            notes.Add(new MergeNote($"{to.Label(block)} gets more columns, but {reason}. SQL Server gives an error.", IsWarning: true));
        if (block.Outputs.Count > 0 || !hadSources) return choices.Show;
        if (!block.HasAllColumns)
        {
            notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*), and LeanSQL doesn't know all of them. So the new columns are " +
                                    "part of the * too, without ticks."));
            return Array.Empty<string>();
        }
        block.Outputs.AddRange(block.AllColumns().Select(c => new OutputColumn { Ref = c }));
        notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*). They get ticks now, so that you can add the new ones."));
        return choices.Show;
    }

    // ───────────────────────────── the filter ─────────────────────────────

    /// <summary>
    /// The target query with one more condition in WHERE. The added query stays complete in its own subselect, because without its other
    /// columns it could group its rows differently. Call this only if also <see cref="WhyNoFilter"/> is null.
    /// </summary>
    public MergeResult ApplyFilter(FilterChoices choices)
    {
        var notes = _added.Notes.ToList();
        var name = choices.Name.Trim();
        var (target, block, position) = CopyTarget(choices.Target);
        var to = target.Query;
        if (IsOr(to, block)) PutInBrackets(to, block, notes);

        var list = to.NewSubquery(block);
        list.Name = Free($"{name} list", _added.TakenNames.Contains);
        block.Filters.Add(new SubqueryCondition { Column = ColumnIn(target, choices.Pair.Target), Not = choices.Not, Subquery = list });

        var box = list.AddSource(QueryCopy.AddAsSubselect(_added.Ready, to, list, name, position), CanvasLayout.Margin, CanvasLayout.Margin);
        var column = new ColumnRef(box, choices.Pair.Column);
        list.Outputs.Add(new OutputColumn { Ref = column });
        if (choices.Not)
        {
            list.Filters.Add(new ColumnCondition { Left = column, Op = CompareOp.IsNotNull });
            notes.Add(new MergeNote($"Empty values (NULL) of {name} are left out of the list. With one of them in it, NOT IN gives no rows at all."));
            if (!IsNeverNull(choices.Target, choices.Pair.Target))
                notes.Add(new MergeNote($"Rows of {to.Label(block)} where {choices.Pair.Target} is empty (NULL) don't show. SQL Server can't tell " +
                                        "if they are in the list.", IsWarning: true));
        }
        if (block.Role == BlockRole.Part && to.Parts.Count > 1)
            notes.Add(new MergeNote($"Only {to.Label(block)} is filtered. The other parts keep all their rows."));
        return new MergeResult(to, block, box, notes);
    }

    /// <summary>True if WHERE is "a OR b" at its top level. One more AND would then belong to b only.</summary>
    private static bool IsOr(Query q, QueryBlock block) =>
        block.Filters.Count > 0 &&
        SqlImport.Parse($"SELECT 1\n{SqlGenerator.WhereText(q, block)}").Batches[0].Statements[0] is SelectStatement
        {
            QueryExpression: QuerySpecification
            {
                WhereClause.SearchCondition: BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or }
            }
        };

    /// <summary>The list of filters has no groups. Thus, "(a OR b)" is one condition as SQL, the same as after an import.</summary>
    private static void PutInBrackets(Query q, QueryBlock block, List<MergeNote> notes)
    {
        var all = new SqlCondition { Sql = SqlGenerator.InBrackets(q, block.Filters) };
        block.Filters.Clear();
        block.Filters.Add(all);
        notes.Add(new MergeNote($"The filters of {q.Label(block)} use OR. They become one SQL condition in brackets, so that the new filter counts " +
                                "for all rows."));
    }

    /// <summary>True for a key of the only source. In a join, also a key can be NULL.</summary>
    private static bool IsNeverNull(QueryBlock block, ColumnRef column) =>
        block.Tables.Count == 1 && column.Table.Column(column.Column) is { IsPrimaryKey: true };

    // ───────────────────────────── names ─────────────────────────────

    /// <summary>The name, or the name with the first number that makes it free.</summary>
    internal static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (var n = 2; ; n++)
            if (!isTaken($"{name}{n}")) return $"{name}{n}";
    }
}
