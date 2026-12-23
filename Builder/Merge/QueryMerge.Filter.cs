using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>The selections of the user for a filter: "column IN (the added query)", or NOT IN.</summary>
/// <param name="Target">The block of the target query that gets the condition.</param>
/// <param name="Name">The name of the subselect with the added query.</param>
public sealed record FilterChoices(QueryBlock Target, string Name, JoinPair Pair, bool Not);

/// <summary>A query as a filter of a different one.</summary>
public sealed partial class QueryMerge
{
    /// <summary>The two columns that a filter compares. Null if no pair is certain enough.</summary>
    public JoinPair? SuggestedFilter(QueryBlock target) => JoinSuggestion.ForFilter(_main, target);

    /// <summary>Why the query cannot filter this block. Null if it can.</summary>
    public string? WhyNoFilter(QueryBlock target) =>
        Columns.Count == 0 ? $"LeanSQL doesn't know the columns of {_fromTitle}, so there is nothing to compare."
        : !target.AllColumns().Any() ? $"{_to.Label(target)} has no columns to compare yet."
        : null;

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
        NoteCollation(new[] { choices.Pair }, "open the subselect of the filter, and add the step COLLATE to its column under ƒ Formatting", notes);
        if (block.Role == BlockRole.Part && to.Parts.Count > 1)
            notes.Add(new MergeNote($"Only {to.Label(block)} is filtered. The other parts keep all their rows."));
        return new MergeResult(to, block, box, $"to {to.Label(block)} as a filter", notes);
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
}
