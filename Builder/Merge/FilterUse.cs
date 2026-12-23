using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>The selections of the user for a filter: "column IN (the added query)", or NOT IN.</summary>
/// <param name="Target">The block of the target query that gets the condition.</param>
/// <param name="Name">The name of the subselect with the added query.</param>
public sealed record FilterChoices(QueryBlock Target, string Name, JoinPair Pair, bool Not);

/// <summary>The query filters a block: one more condition in WHERE.</summary>
public sealed class FilterUse : MergeUse
{
    internal FilterUse(AddedQuery added) : base(added) { }

    public override string Help => "A condition in WHERE. It only keeps or drops rows: no new columns, and no row repeats.";

    public override string? WhyNot(QueryBlock target) =>
        Added.Columns.Count == 0 ? $"LeanSQL doesn't know the columns of {Added.Pair.FromTitle}, so there is nothing to compare."
        : !target.AllColumns().Any() ? $"{Added.Pair.To.Label(target)} has no columns to compare yet."
        : null;

    /// <summary>The two columns to compare. Null if no pair is certain enough.</summary>
    public JoinPair? SuggestedPair(QueryBlock target) => JoinSuggestion.ForFilter(Added.Main, target);

    /// <summary>
    /// The target query with the condition. The added query stays complete in its own subselect, because without its other columns it could
    /// group its rows differently. Call this only if <see cref="WhyNot"/> is null.
    /// </summary>
    public MergeResult Apply(FilterChoices choices)
    {
        var draft = new MergeDraft(Added, choices.Target, choices.Name);
        var block = draft.Block;
        if (IsOr(draft.Merged, block)) PutInBrackets(draft);

        var list = draft.Merged.NewSubquery(block);
        list.Name = QueryMerge.Free($"{draft.Name} list", Added.TakenNames.Contains);
        block.Filters.Add(new SubqueryCondition { Column = draft.Column(choices.Pair.Target), Not = choices.Not, Subquery = list });
        var box = list.AddSource(draft.AddSubselect(list));
        var column = new ColumnRef(box, choices.Pair.Column);
        list.Outputs.Add(new OutputColumn { Ref = column });
        if (choices.Not) LeaveOutNull(draft, list, column, choices);

        draft.NoteCollation(new[] { choices.Pair }, "open the subselect of the filter, and add the step COLLATE to its column under ƒ Formatting");
        if (block.Role == BlockRole.Part && draft.Merged.Parts.Count > 1)
            draft.Notes.Add($"Only {draft.Label} is filtered. The other parts keep all their rows.");
        return draft.Result(block, box, $"to {draft.Label} as a filter");
    }

    private static void LeaveOutNull(MergeDraft draft, QueryBlock list, ColumnRef column, FilterChoices choices)
    {
        list.Filters.Add(new ColumnCondition { Left = column, Op = CompareOp.IsNotNull });
        draft.Notes.Add($"Empty values (NULL) of {draft.Name} are left out of the list. With one of them in it, NOT IN gives no rows at all.");
        if (!IsNeverNull(choices.Target, choices.Pair.Target))
            draft.Notes.Warn($"Rows of {draft.Label} where {choices.Pair.Target} is empty (NULL) don't show. SQL Server can't tell if they are in " +
                             "the list.");
    }

    /// <summary>True for a key of the only source. In a join, also a key can be NULL.</summary>
    private static bool IsNeverNull(QueryBlock block, ColumnRef column) =>
        block.Tables.Count == 1 && column.Table.Column(column.Column) is { IsPrimaryKey: true };

    /// <summary>True if WHERE is "a OR b" at its top level. One more AND would then belong to b only.</summary>
    private static bool IsOr(Query q, QueryBlock block) =>
        block.Filters.Count > 0 &&
        SqlImport.FirstSelect($"SELECT 1\n{SqlGenerator.WhereText(q, block)}") is
        {
            QueryExpression: QuerySpecification
            {
                WhereClause.SearchCondition: BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or }
            }
        };

    /// <summary>The list of filters has no groups. Thus, "(a OR b)" is one condition as SQL, the same as after an import.</summary>
    private static void PutInBrackets(MergeDraft draft)
    {
        var filters = draft.Block.Filters;
        var all = new SqlCondition { Sql = SqlGenerator.InBrackets(draft.Merged, filters) };
        filters.Clear();
        filters.Add(all);
        draft.Notes.Add($"The filters of {draft.Label} use OR. They become one SQL condition in brackets, so that the new filter counts for all " +
                        "rows.");
    }
}
