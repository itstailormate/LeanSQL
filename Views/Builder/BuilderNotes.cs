using LeanSQL.Builder;
using LeanSQL.Builder.Import;

namespace LeanSQL.Views.Builder;

/// <summary>The texts of the hint on the canvas after a change. Each text is null if there is nothing to tell. Pure.</summary>
internal static class BuilderNotes
{
    /// <summary>The notes that have a text, in one line.</summary>
    public static string? Join(params string?[] notes) =>
        notes.OfType<string>().ToList() is { Count: > 0 } texts ? string.Join(" ", texts) : null;

    /// <summary>The calls that went with a source.</summary>
    public static string? Removed(SourceRemoval removal) => removal.Calls.Count == 0 ? null :
        $"Also removed: {List(removal.Calls.Select(c => c.Alias))}, because {(removal.Calls.Count == 1 ? "it reads" : "they read")} " +
        $"from {List(removal.Sources.Select(s => s.Source.Alias))}.";

    /// <summary>The subselects whose SQL still uses a source that is gone.</summary>
    public static string? StillUsed(Query query, SourceRemoval removal) =>
        Join(removal.Sources.Select(s => Users(AliasUse.InSubselects(query, s.Block, s.Source.Alias),
            $"{s.Source.Alias}, which is no longer there.")).ToArray());

    /// <summary>The subselects whose SQL still uses the alias from before a rename.</summary>
    public static string? OldAlias(IReadOnlyList<string> users, string old) => Users(users, $"the old alias {old}. Change it there.");

    /// <summary>The items that went with the columns of a call, and the calls that still read such a column.</summary>
    public static string? Changed(CallChange change, string alias) => Join(
        change.Removed == 0 ? null
            : $"Removed {change.Removed} item{(change.Removed == 1 ? "" : "s")} (outputs, conditions or sorts) " +
              $"on columns that {alias} no longer has.",
        change.Broken.Count == 0 ? null
            : $"{List(change.Broken.Select(t => t.Alias))} still read{(change.Broken.Count == 1 ? "s" : "")} a column that {alias} " +
              "no longer has. Edit the call.");

    /// <summary>The joins that got the type of an edited join (refer to <see cref="FromPlan.ShareKind"/>).</summary>
    public static string? SameType((JoinKind Kind, IReadOnlyList<Join> Changed) shared)
    {
        if (shared.Changed.Count == 0) return null;
        var pairs = shared.Changed.Select(j => $"{j.First.Alias} and {j.Second.Alias}");
        var type = shared.Kind.ToString().ToUpperInvariant();
        return shared.Changed.Count == 1
            ? $"The join between {pairs.First()} is now {type} too, because both joins share one ON clause."
            : $"The joins between {string.Join(", ", pairs)} are now {type} too, because all these joins share one ON clause.";
    }

    /// <summary>The sorts that had to go, with the reason. Without a sort, TOP does not select specific rows.</summary>
    public static string? LostSorts(Query query, IReadOnlyList<LostSort> lost)
    {
        if (lost.Count == 0) return null;
        var texts = lost.GroupBy(s => s.Reason).Select(g => $"The sort by {List(g.Select(s => s.Name))} is removed, because " + g.Key switch
        {
            SortLoss.MoreParts => "a query with more than one part can only sort by what it returns.",
            SortLoss.Grouped => "a grouped query can't sort by a column that it doesn't group by.",
            SortLoss.Distinct => "a DISTINCT query can only sort by what it returns.",
            _ => "that column is gone."
        });
        return Join(texts.Append(HasTop(query) && query.OrderBy.Count == 0 ? "TOP now takes any rows." : null).ToArray());
    }

    /// <summary>After the second part: the sort of the first part became the sort of the full result.</summary>
    public static string? SortOfAllParts(Query query) =>
        query.Parts.Count == 2 && query.OrderBy.Count > 0 && HasTop(query)
            ? "The sort is now for all parts. TOP of part 1 takes any rows."
            : null;

    private static bool HasTop(Query query) => query.Parts[0] is { UseTop: true } first && first.TopValue.Trim().Length > 0;

    /// <summary>A join that is not in the SQL, because its later source has no ON clause.</summary>
    public static string? NotWritten(QueryBlock block) =>
        block.Tables.Count > 0 && FromPlan.For(block).NotWritten is [var join, ..]
            ? $"The join between {join.First.Alias} and {join.Second.Alias} can't be written. Join one of them to another source."
            : null;

    private static string? Users(IReadOnlyList<string> users, string what) =>
        users.Count == 0 ? null : $"{List(users)} still use{(users.Count == 1 ? "s" : "")} {what}";

    private static string List(IEnumerable<string> names) => string.Join(", ", names.Distinct());
}
