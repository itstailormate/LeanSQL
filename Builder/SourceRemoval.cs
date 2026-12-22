namespace LeanSQL.Builder;

/// <summary>A source that the user removed, and the block that it was in.</summary>
public sealed record RemovedSource(QueryBlock Block, BuilderTable Source);

/// <summary>
/// What a removal took out of the query: the sources that the user removed, and the calls that went with them because they read
/// from them.
/// </summary>
public sealed record SourceRemoval(IReadOnlyList<RemovedSource> Sources, IReadOnlyList<BuilderTable> Calls);
