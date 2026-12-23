namespace LeanSQL.Builder.Merge;

/// <summary>A column of the added query, and a column of the target that must be equal.</summary>
public sealed record JoinPair(string Column, ColumnRef Target);

/// <summary>
/// The merged query. <paramref name="Block"/> is the changed or new block. The box of the added query is in it, or for a filter, in the
/// subselect of the new condition.
/// </summary>
/// <param name="Place">Where the added query went, in words after "was added": "to Main query", "as Part 2".</param>
public sealed record MergeResult(Query Query, QueryBlock Block, BuilderTable Box, string Place, IReadOnlyList<MergeNote> Notes);

/// <summary>
/// One way to use a query in a different one. Each use has its own selections, thus its own Apply. The window needs only the members here
/// to offer a use. Pure.
/// </summary>
public abstract class MergeUse
{
    private protected MergeUse(AddedQuery added) => Added = added;

    private protected AddedQuery Added { get; }

    /// <summary>What the use does, in words for the user.</summary>
    public abstract string Help { get; }

    /// <summary>True if the added query gets a name that the user can change.</summary>
    public virtual bool NeedsName => true;

    /// <summary>Why this block of the target cannot use the query in this way, in words for the user. Null if it can.</summary>
    public virtual string? WhyNot(QueryBlock target) => null;
}
