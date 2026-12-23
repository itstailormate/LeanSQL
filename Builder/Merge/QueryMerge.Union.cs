namespace LeanSQL.Builder.Merge;

/// <summary>The selections of the user for a UNION part.</summary>
/// <param name="Name">The name of the CTE, if <see cref="QueryMerge.UnionNeedsCte"/> is true. If not, it has no function.</param>
public sealed record UnionChoices(string Name, SetOperator Operator);

/// <summary>Two columns at the same position. SQL Server puts them in one column of the result.</summary>
/// <param name="Fits">False if their types are certainly of a different sort, for example a date and a number.</param>
public sealed record UnionPair(BuilderColumn Target, BuilderColumn Added, bool Fits);

/// <summary>A query as one more part of the result of a different one: UNION ALL, UNION, EXCEPT or INTERSECT.</summary>
public sealed partial class QueryMerge
{
    /// <summary>
    /// Why the query cannot be a part of the result. Null if it can. <paramref name="target"/> is the block that the user selected.
    /// </summary>
    public string? WhyNoUnion(QueryBlock target)
    {
        var first = _to.Parts[0];
        if (target.Role != BlockRole.Part)
            return $"This combines full results, and {_to.Label(target)} is only a step of {_toTitle}. Select the main query first.";
        if (first.Tables.Count == 0 && !first.IsRaw) return "The query that gets it is empty, so there is nothing to combine with.";
        if (QueryEnd.Of(_to.Suffix).Offset.Length > 0)
            return $"{_toTitle} uses OFFSET. It would then select from the rows of both queries, so you would get different rows.";
        if (_to.Parts.Count == 1 && first.UseTop && _to.OrderBy.Count > 0)
            return $"{_toTitle} uses TOP together with ORDER BY. The sort would then be for both queries, so TOP would take different rows.";
        var (there, here) = (first.ColumnCount, Columns.Count);
        return KnowsAllColumns && there != here
            ? $"{_toTitle} has {there} column{(there == 1 ? "" : "s")}, and {_fromTitle} has {here}. Both need the same number."
            : null;
    }

    /// <summary>
    /// True for a query that is SQL text. A part on the canvas is one SELECT, so the text becomes a CTE, and the new part reads it.
    /// </summary>
    public bool UnionNeedsCte => _added.Ready.Parts[0].IsRaw;

    /// <summary>The columns in pairs, as SQL Server combines them: by position, not by name.</summary>
    public IReadOnlyList<UnionPair> UnionColumns() =>
        _to.Parts[0].ResultColumns().Zip(Columns, (a, b) => new UnionPair(a, b, JoinSuggestion.Fits(a.Type, b.Type))).ToList();

    /// <summary>What the operator does, in words for the user.</summary>
    public string Meaning(SetOperator op) => op switch
    {
        SetOperator.Union => "The rows of both. Equal rows show one time.",
        SetOperator.Except => $"Only the rows of {_toTitle} that {_fromTitle} doesn't have. Equal rows show one time.",
        SetOperator.Intersect => $"Only the rows that {_toTitle} and {_fromTitle} both have. Equal rows show one time.",
        _ => "All rows of both, also equal ones. This is the fastest, because SQL Server doesn't compare the rows."
    };

    private bool KnowsAllColumns => _to.Parts[0].HasAllColumns && _main.HasAllColumns;

    /// <summary>The target query with one more part at its end. Call this only if also <see cref="WhyNoUnion"/> is null.</summary>
    public MergeResult ApplyUnion(UnionChoices choices)
    {
        var notes = _added.Notes.ToList();
        var to = QueryCopy.Full(_added.Target.Query, staysInDatabase: true).Query;
        NoteColumns(notes);
        NoteIntersect(to, choices.Operator, notes);
        NoteCollation(UnionColumns().Select(p => (p.Target.Name, p.Target.Type, p.Added.Type)),
            "add the step COLLATE to it under ƒ Formatting", notes);
        if (to.Parts.Count == 1) SortByResult(to, notes); // with more parts, this is done

        var part = UnionNeedsCte ? AddPartWithCte(to, choices.Name.Trim(), notes) : QueryCopy.AddAsPart(_added.Ready, to);
        to.SetOps[^1] = choices.Operator;
        return new MergeResult(to, part, part.Tables[0], $"as {to.Label(part)}", notes);
    }

    private QueryBlock AddPartWithCte(Query to, string name, List<MergeNote> notes)
    {
        var cte = QueryCopy.AddAsCte(_added.Ready, to, name, to.Ctes.Count);
        var part = to.AddPart();
        var box = part.AddSource(cte, CanvasLayout.Margin, CanvasLayout.Margin);
        if (cte.HasAllColumns) part.Outputs.AddRange(box.Columns.Select(c => new OutputColumn { Ref = new ColumnRef(box, c.Name) }));
        notes.Add(new MergeNote($"The SQL text becomes the CTE {name}, and the new {to.Label(part)} reads it."));
        return part;
    }

    private void NoteColumns(List<MergeNote> notes)
    {
        if (!KnowsAllColumns)
            notes.Add(new MergeNote("LeanSQL doesn't know all columns here. Make sure that both queries have the same number of columns, in the " +
                                    "same order.", IsWarning: true));
        var different = UnionColumns().Where(p => !p.Fits)
            .Select(p => $"{p.Target.Name} ({p.Target.Type}) and {p.Added.Name} ({p.Added.Type})").ToList();
        if (different.Count > 0)
            notes.Add(new MergeNote($"The types of {string.Join(", ", different)} don't fit together. SQL Server converts one of them, and that " +
                                    "can give an error.", IsWarning: true));
    }

    /// <summary>INTERSECT comes before UNION and EXCEPT, the same as × comes before +.</summary>
    private void NoteIntersect(Query to, SetOperator op, List<MergeNote> notes)
    {
        if (op != SetOperator.Intersect || to.SetOps.All(o => o == SetOperator.Intersect)) return;
        notes.Add(new MergeNote($"SQL Server does INTERSECT before UNION and EXCEPT. So it compares {_fromTitle} only with " +
                                $"{to.Label(to.Parts[^1])}, not with the full result.", IsWarning: true));
    }

    /// <summary>
    /// ORDER BY of a UNION can only use the columns of the result. A sort by a column that shows stays, and the other ones go.
    /// </summary>
    private void SortByResult(Query to, List<MergeNote> notes)
    {
        if (to.OrderBy.Count == 0) return;
        var first = to.Parts[0];
        if (first.Outputs.Count == 0 && first.HasAllColumns && to.OrderBy.Any(s => s.Column != null))
        {
            first.Outputs.AddRange(first.AllColumns().Select(c => new OutputColumn { Ref = c }));
            notes.Add(new MergeNote($"{_toTitle} shows all columns (*). They get ticks now, so that the sort can stay."));
        }
        foreach (var sort in to.OrderBy.Where(s => s.Column != null))
            if (first.Outputs.FirstOrDefault(o => o.Ref == sort.Column && o.Agg == Aggregate.None && o.Steps.Count == 0) is { } output)
                (sort.Output, sort.Column) = (output, null);

        // A number is the position of a column in the result, so it can stay.
        var gone = to.OrderBy.Where(s => s.Raw is { } raw ? !raw.Trim().All(char.IsDigit) : s.Output == null).ToList();
        to.OrderBy.RemoveAll(gone.Contains);
        if (gone.Count > 0)
            notes.Add(new MergeNote($"The sort by {string.Join(", ", gone.Select(s => s.Raw ?? SqlGenerator.Column(s.Column!)))} is left out. With a " +
                                    "UNION, SQL Server can only sort by columns that the result shows.", IsWarning: true));
        if (to.OrderBy.Count > 0) notes.Add(new MergeNote($"The sort of {_toTitle} is now for the full result."));
    }
}
