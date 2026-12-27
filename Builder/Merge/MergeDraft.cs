namespace LeanSQL.Builder.Merge;

/// <summary>
/// The merged query while a use builds it: a new copy of the target, the selected block in it, the name for the added query, and the
/// notes. Thus, each change of a selection starts from the original again. Pure.
/// </summary>
internal sealed class MergeDraft
{
    private readonly AddedQuery _added;
    private readonly QueryCopy _copy;
    private readonly int _ctePosition; // for the CTEs that the added query reads: before the CTE that gets it, or after all of them

    /// <param name="selected">A block of the original target.</param>
    public MergeDraft(AddedQuery added, QueryBlock selected, string name)
    {
        _added = added;
        // It stays in its database, because a new CTE comes before the first table, and must not move the query.
        _copy = QueryCopy.Full(added.Pair.To, staysInDatabase: true);
        Merged.DefaultDatabase = added.Pair.Database;
        Merged.Variables.CopyFrom(added.Variables);
        Block = _copy.BlockOf(selected);
        Name = name.Trim();
        Notes = new MergeNotes(added.Notes);
        var top = Query.TopLevel(Block);
        _ctePosition = top.Role == BlockRole.Cte ? Merged.Ctes.IndexOf(top) : Merged.Ctes.Count;
    }

    public Query Merged => _copy.Query;
    public QueryBlock Block { get; }
    public string Name { get; }
    public MergeNotes Notes { get; }

    /// <summary>The name of the selected block, for the user.</summary>
    public string Label => Merged.Label(Block);

    /// <summary>The column of the copy for a column of the original target.</summary>
    public ColumnRef Column(ColumnRef selected) => _copy.ColumnOf(selected);

    public QueryBlock AddCte() => QueryCopy.AddMain(_added.Query, Merged, Merged.AddCte, Name, _ctePosition);
    public QueryBlock AddSubselect(QueryBlock parent) =>
        QueryCopy.AddMain(_added.Query, Merged, () => Merged.NewSubquery(parent), Name, _ctePosition);
    public QueryBlock AddPart() => QueryCopy.AddMain(_added.Query, Merged, Merged.AddPart, name: null, Merged.Ctes.Count);

    /// <summary>
    /// The app does not know the collation of a column, and two databases often have a different one. Thus, it tells the solution before
    /// SQL Server gives an error.
    /// </summary>
    public void NoteCollation(IEnumerable<(BuilderColumn? Added, BuilderColumn? Target)> compared, string solution)
    {
        if (_added.Pair.OtherDatabase == null) return;
        var texts = compared.Where(c => c.Added != null && c.Target != null && JoinSuggestion.AreTexts(c.Added.Type, c.Target.Type))
            .Select(c => c.Added!.Name).ToList();
        if (texts.Count > 0)
            Notes.Add($"{string.Join(" and ", texts)}: text from two databases. If SQL Server reports a collation conflict, {solution}.");
    }

    /// <summary>The same for pairs of columns that the user selected.</summary>
    public void NoteCollation(IEnumerable<JoinPair> pairs, string solution) =>
        NoteCollation(pairs.Select(p => (_added.Columns.FirstOrDefault(c => c.Name == p.Column), p.Target.Table.Column(p.Target.Column))), solution);

    /// <param name="block">The block that the user sees after that.</param>
    /// <param name="box">The box of the added query.</param>
    /// <param name="place">Where the added query went: "to Main query", "as Part 2".</param>
    public MergeResult Result(QueryBlock block, BuilderTable box, string place) => new(Merged, block, box, place, Notes.All);
}
