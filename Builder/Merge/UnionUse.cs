namespace LeanSQL.Builder.Merge;

/// <summary>Two columns at the same position. SQL Server puts them in one column of the result.</summary>
/// <param name="Fits">False if their types are certainly of a different sort, for example a date and a number.</param>
public sealed record UnionPair(BuilderColumn Target, BuilderColumn Added, bool Fits);

/// <summary>The query becomes one more part of the result: UNION ALL, UNION, EXCEPT or INTERSECT.</summary>
public sealed class UnionUse : MergeUse
{
    private readonly Query _to;
    private readonly string _toTitle;
    private readonly string _fromTitle;

    internal UnionUse(AddedQuery added) : base(added) => (_to, _toTitle, _fromTitle) = (added.Pair.To, added.Pair.ToTitle, added.Pair.FromTitle);

    public override string Help => "One more part of the result. Its rows are combined with the rows that are there.";

    /// <summary>
    /// A part has no name. But a part on the canvas is one SELECT, so a query that is SQL text becomes a CTE first, and the new part reads it.
    /// </summary>
    public override bool NeedsName => Added.IsText;

    /// <summary>Why this block of the target cannot use the query in this way, in words for the user. Null if it can.</summary>
    public string? WhyNot(QueryBlock target)
    {
        var first = _to.Parts[0];
        if (target.Role != BlockRole.Part)
            return $"This combines full results, and {_to.Label(target)} is only a step of {_toTitle}. Select the main query first.";
        if (first.Tables.Count == 0 && !first.IsRaw) return "The query that gets it is empty, so there is nothing to combine with.";
        if (QueryEnd.Of(_to.Suffix).Offset.Length > 0)
            return $"{_toTitle} uses OFFSET. It would then select from the rows of both queries, so you would get different rows.";
        if (_to.Parts.Count == 1 && first.UseTop && _to.OrderBy.Count > 0)
            return $"{_toTitle} uses TOP together with ORDER BY. The sort would then be for both queries, so TOP would take different rows.";
        var (there, here) = (first.ColumnCount, Added.Columns.Count);
        return KnowsAllColumns && there != here
            ? $"{_toTitle} has {there} column{(there == 1 ? "" : "s")}, and {_fromTitle} has {here}. Both need the same number."
            : null;
    }

    /// <summary>The columns in pairs, as SQL Server combines them: by position, not by name.</summary>
    public IReadOnlyList<UnionPair> Columns() =>
        _to.Parts[0].ResultColumns().Zip(Added.Columns, (a, b) => new UnionPair(a, b, JoinSuggestion.Fits(a.Type, b.Type))).ToList();

    /// <summary>What the operator does, in words for the user.</summary>
    public string Meaning(SetOperator op) => op switch
    {
        SetOperator.Union => "The rows of both. Equal rows show one time.",
        SetOperator.Except => $"Only the rows of {_toTitle} that {_fromTitle} doesn't have. Equal rows show one time.",
        SetOperator.Intersect => $"Only the rows that {_toTitle} and {_fromTitle} both have. Equal rows show one time.",
        _ => "All rows of both, also equal ones. This is the fastest, because SQL Server doesn't compare the rows."
    };

    private bool KnowsAllColumns => _to.Parts[0].HasAllColumns && Added.Main.HasAllColumns;

    /// <summary>The target query with one more part at its end. Call this only if <see cref="WhyNot"/> is null.</summary>
    /// <param name="name">The name of the CTE, if <see cref="NeedsName"/> is true. If not, it has no function.</param>
    public MergeResult Apply(string name, SetOperator op)
    {
        var draft = new MergeDraft(Added, _to.Parts[0], name);
        NoteColumns(draft);
        NoteIntersect(draft, op);
        draft.NoteCollation(Columns().Select(p => ((BuilderColumn?)p.Added, (BuilderColumn?)p.Target)),
            "add the step COLLATE to it under ƒ Formatting");
        if (draft.Merged.Parts.Count == 1) SortByResult(draft); // with more parts, this is done

        var part = Added.IsText ? AddPartWithCte(draft) : draft.AddPart();
        draft.Merged.SetOps[^1] = op;
        return draft.Result(part, part.Tables[0], $"as {draft.Merged.Label(part)}");
    }

    private static QueryBlock AddPartWithCte(MergeDraft draft)
    {
        var cte = draft.AddCte();
        var part = draft.Merged.AddPart();
        part.AddSource(cte);
        if (part.HasAllColumns) part.TickAllColumns();
        draft.Notes.Add($"The SQL text becomes the CTE {draft.Name}, and the new {draft.Merged.Label(part)} reads it.");
        return part;
    }

    private void NoteColumns(MergeDraft draft)
    {
        if (!KnowsAllColumns)
            draft.Notes.Warn("LeanSQL doesn't know all columns here. Make sure that both queries have the same number of columns, in the same " +
                             "order.");
        var different = Columns().Where(p => !p.Fits)
            .Select(p => $"{p.Target.Name} ({p.Target.Type}) and {p.Added.Name} ({p.Added.Type})").ToList();
        if (different.Count > 0)
            draft.Notes.Warn($"The types of {string.Join(", ", different)} don't fit together. SQL Server converts one of them, and that can give " +
                             "an error.");
    }

    /// <summary>INTERSECT comes before UNION and EXCEPT, the same as × comes before +.</summary>
    private void NoteIntersect(MergeDraft draft, SetOperator op)
    {
        var query = draft.Merged;
        if (op != SetOperator.Intersect || query.SetOps.All(o => o == SetOperator.Intersect)) return;
        draft.Notes.Warn($"SQL Server does INTERSECT before UNION and EXCEPT. So it compares {_fromTitle} only with {query.Label(query.Parts[^1])}, " +
                         "not with the full result.");
    }

    /// <summary>
    /// ORDER BY of a UNION can only use the columns of the result. A sort by a column that shows stays, and the other ones go.
    /// </summary>
    private void SortByResult(MergeDraft draft)
    {
        var (first, sorts) = (draft.Block, draft.Merged.OrderBy);
        if (first.Outputs.Count == 0 && first.HasAllColumns && sorts.Any(s => s.Column != null))
        {
            first.TickAllColumns();
            draft.Notes.Add($"{_toTitle} shows all columns (*). They get ticks now, so that the sort can stay.");
        }
        foreach (var sort in sorts.Where(s => s.Column != null))
            if (first.Outputs.FirstOrDefault(o => o.IsPlainColumn && o.Ref == sort.Column) is { } output)
                (sort.Output, sort.Column) = (output, null);

        // A number is the position of a column in the result, so it can stay.
        var gone = sorts.Where(s => s.Raw is { } raw ? !raw.Trim().All(char.IsDigit) : s.Output == null).ToList();
        sorts.RemoveAll(gone.Contains);
        if (gone.Count > 0)
            draft.Notes.Warn($"The sort by {string.Join(", ", gone.Select(s => s.Raw ?? SqlGenerator.Column(s.Column!)))} is left out. With a " +
                             "UNION, SQL Server can only sort by columns that the result shows.");
        if (sorts.Count > 0) draft.Notes.Add($"The sort of {_toTitle} is now for the full result.");
    }
}
