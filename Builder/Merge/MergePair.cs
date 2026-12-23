namespace LeanSQL.Builder.Merge;

/// <summary>The two queries, and their titles for the user. <paramref name="To"/> gets a copy of <paramref name="From"/>.</summary>
internal sealed record MergePair(Query From, string FromTitle, Query To, string ToTitle)
{
    /// <summary>The database where the merged query runs. An empty target does not have its own one.</summary>
    public string? Database => To.Database ?? From.Database;

    /// <summary>The database of the added query, if the target runs in a different one.</summary>
    public string? OtherDatabase =>
        From.Database is { } a && To.Database is { } b && !a.IsSameName(b) ? a : null;
}

/// <summary>The query cannot go into the other one. The message is the reason, in words for the user.</summary>
internal sealed class MergeRefused(string reason) : Exception(reason);
