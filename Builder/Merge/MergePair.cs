namespace LeanSQL.Builder.Merge;

/// <summary>The two queries, and their titles for the user. <paramref name="To"/> gets a copy of <paramref name="From"/>.</summary>
internal sealed record MergePair(Query From, string FromTitle, Query To, string ToTitle)
{
    /// <summary>The database of the added query, if the target runs in a different one.</summary>
    public string? OtherDatabase =>
        From.Database is { } a && To.Database is { } b && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? a : null;
}

/// <summary>The query cannot go into the other one. The message is the reason, in words for the user.</summary>
internal sealed class MergeRefused(string reason) : Exception(reason);
