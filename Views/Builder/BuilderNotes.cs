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

    /// <summary>A join that is not in the SQL, because its later source has no ON clause.</summary>
    public static string? NotWritten(QueryBlock block) =>
        block.Tables.Count > 0 && FromPlan.For(block).NotWritten is [var join, ..]
            ? $"The join between {join.First.Alias} and {join.Second.Alias} can't be written. Join one of them to another source."
            : null;

    private static string? Users(IReadOnlyList<string> users, string what) =>
        users.Count == 0 ? null : $"{List(users)} still use{(users.Count == 1 ? "s" : "")} {what}";

    private static string List(IEnumerable<string> names) => string.Join(", ", names.Distinct());
}
