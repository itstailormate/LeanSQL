using LeanSQL.Builder.Import;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// A query that is ready for its place in a different one. All that does not depend on the selections of the user is done: the variables,
/// the names of the CTEs, the names of the databases, and the ORDER BY. The two original queries never change. Pure.
/// </summary>
/// <param name="Query">The added query. Its first part is the SELECT to use, also if the original had more parts.</param>
/// <param name="Target">A copy of the target query, with the variables of the added one.</param>
/// <param name="Main">The first part of the original, with its boxes, also if it is SQL text in <paramref name="Query"/>.</param>
/// <param name="Notes">The changes until now.</param>
/// <param name="TakenNames">The names that a new CTE or subselect cannot have.</param>
internal sealed record AddedQuery(MergePair Pair, Query Query, QueryCopy Target, QueryBlock Main, IReadOnlyList<MergeNote> Notes,
    IReadOnlySet<string> TakenNames)
{
    /// <summary>The columns of the added query. Empty if the app does not know them.</summary>
    public IReadOnlyList<BuilderColumn> Columns { get; } = Main.ResultColumns();

    /// <summary>The canvas cannot show the query as one SELECT.</summary>
    public bool IsText => Query.Parts[0].IsRaw;

    /// <exception cref="MergeRefused">The query cannot go into the other one.</exception>
    public static AddedQuery Prepare(MergePair pair, bool readsOtherDatabases)
    {
        var added = QueryCopy.Full(pair.From, staysInDatabase: true).Query;
        var target = QueryCopy.Full(pair.To, staysInDatabase: true); // a new CTE is before the first table, and it must not move the query
        if (added.IsEmpty || (added.Parts[0].Tables.Count == 0 && !added.Parts[0].IsRaw))
            throw new MergeRefused($"{pair.FromTitle} has no tables in its main query.");

        var names = MergeNames.Of(pair);
        var end = QueryEnd.Of(pair.From.Suffix);
        if (end.For.Length > 0)
            throw new MergeRefused($"{pair.FromTitle} ends with \u201c{end.For}\u201d. SQL Server doesn't allow that inside another query.");
        if (pair.OtherDatabase is { } other && !readsOtherDatabases)
            throw new MergeRefused($"{pair.FromTitle} runs in the database {other}, and {pair.ToTitle} runs in {pair.To.Database}. A query on " +
                                   "Azure SQL Database can't read from two databases.");
        MergeVariables.Check(pair);

        var notes = new MergeNotes();
        target.Query.DefaultDatabase ??= pair.From.Database; // an empty query does not have a database
        added.DefaultDatabase = target.Query.Database;       // now each table on the canvas of a different database tells its database
        names.Change(added, notes);
        MergeVariables.Add(added, target.Query, notes);
        if (pair.OtherDatabase is { } database)
            notes.Add($"The tables of {pair.FromTitle} get the name of their database ({database}), because {pair.ToTitle} runs in " +
                      $"{pair.To.Database}.");
        OneSelect.Make(added, end, pair, notes);

        var main = QueryCopy.Of(pair.From).Parts[0];
        OneSelect.NameColumns(main);
        var taken = names.All.Concat(added.Ctes.Select(c => c.Name!))
            .Concat(pair.To.AllBlocks().Where(b => b.Role == BlockRole.Subquery).Select(b => b.Name!));
        return new AddedQuery(pair, added, target, main, notes.All, taken.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }
}
