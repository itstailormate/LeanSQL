using LeanSQL.Builder;

namespace LeanSQL.Services;

/// <summary>The columns of the database tables, in the form that the query builder uses.</summary>
public static class BuilderCatalog
{
    /// <summary>
    /// The column lookup for an import, as (database, schema, table) → columns. Returns null if the app cannot read the
    /// columns. Then the import uses the columns that the query names.
    /// </summary>
    /// <remarks>
    /// Uses the shared catalog cache, the same as autocomplete and SmartAssist (empty in the cache means that the app
    /// cannot read them).
    /// </remarks>
    public static Func<string, string, string, Task<IReadOnlyList<BuilderColumn>?>> ColumnsOf(ServerSession session) =>
        async (database, schema, table) =>
            await SqlCatalog.ColumnsAsync(session, database, schema, table) is { Count: > 0 } columns ? ToBuilder(columns) : null;

    public static IReadOnlyList<BuilderColumn> ToBuilder(IEnumerable<Metadata.ColumnInfo> columns) =>
        columns.Select(c => new BuilderColumn { Name = c.Name, Type = c.Type, IsPrimaryKey = c.IsPrimaryKey, IsForeignKey = c.IsForeignKey }).ToList();
}
