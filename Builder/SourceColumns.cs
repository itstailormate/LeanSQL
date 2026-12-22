namespace LeanSQL.Builder;

/// <summary>
/// The columns of a table or a function. <paramref name="Complete"/> is false if the app could not read them. Then the list has
/// only the columns that the query names.
/// </summary>
public sealed record SourceColumns(IReadOnlyList<BuilderColumn> List, bool Complete)
{
    public static readonly SourceColumns None = All(Array.Empty<BuilderColumn>());

    public static SourceColumns All(IReadOnlyList<BuilderColumn> columns) => new(columns, Complete: true);

    public static SourceColumns Some(IReadOnlyList<BuilderColumn> columns) => new(columns, Complete: false);
}
