namespace LeanSQL.Services.Analysis;

/// <summary>Set 1 of the catalog read: one row for each column (the column query and object_id).</summary>
public sealed record ColumnRow(int ObjectId, string Schema, string Table, string Prefix, int Ordinal, string Column, string Type,
    short MaxLength, bool Nullable, bool InKey, long? Rows);

/// <summary>Set 2: the pages of each table (8 KB each).</summary>
public sealed record SizeRow(int ObjectId, long? ReservedPages, long? UsedPages);

/// <summary>
/// Set 3: one row for each foreign key column pair. The actions are the same as in sys.foreign_keys (0 = no action, 1 =
/// cascade).
/// </summary>
public sealed record FkRow(string Name, int ChildId, int ParentId, int Ordinal, int ChildColumn, int ParentColumn,
    bool NotTrusted, bool Disabled, byte DeleteAction, byte UpdateAction);

/// <summary>Set 4: one row for each index key column.</summary>
public sealed record IndexColumnRow(int ObjectId, int IndexId, string Index, int KeyOrdinal, int ColumnId, bool IsPrimaryKey,
    bool IsUnique, bool HasFilter);

/// <summary>Changes the rows of the catalog read into a <see cref="DatabasePicture"/>. Pure.</summary>
public static class PictureBuilder
{
    private const long PageKb = 8;

    public static DatabasePicture Build(string server, string database, IEnumerable<ColumnRow> columns, IEnumerable<SizeRow> sizes,
        IEnumerable<FkRow> fks, IEnumerable<IndexColumnRow> indexColumns)
    {
        var sizeById = new Dictionary<int, SizeRow>();
        foreach (var s in sizes) sizeById[s.ObjectId] = s;

        var tables = columns
            .GroupBy(c => c.ObjectId)
            .Select(g =>
            {
                var first = g.First();
                var size = sizeById.GetValueOrDefault(g.Key);
                var cols = g.OrderBy(c => c.Ordinal)
                    .Select(c => new AnalysedColumn(c.Ordinal, c.Column, c.Type, c.MaxLength, c.Nullable, c.InKey))
                    .ToList();
                return new AnalysedTable(g.Key, first.Schema, first.Table, first.Prefix, first.Rows ?? 0,
                    (size?.ReservedPages ?? 0) * PageKb, (size?.UsedPages ?? 0) * PageKb, cols);
            })
            .OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var foreignKeys = fks
            .GroupBy(f => (f.ChildId, f.Name))
            .Select(g =>
            {
                var first = g.First();
                var pairs = g.OrderBy(f => f.Ordinal).Select(f => (f.ChildColumn, f.ParentColumn)).ToList();
                return new AnalysedForeignKey(first.Name, first.ChildId, first.ParentId, pairs, first.NotTrusted, first.Disabled,
                    first.DeleteAction == 1, first.UpdateAction == 1);
            })
            .ToList();

        var indexes = indexColumns
            .GroupBy(i => (i.ObjectId, i.IndexId))
            .Select(g =>
            {
                var first = g.First();
                return new AnalysedIndex(first.ObjectId, first.Index, g.OrderBy(i => i.KeyOrdinal).Select(i => i.ColumnId).ToList(),
                    first.IsPrimaryKey, first.IsUnique, first.HasFilter);
            })
            .ToList();

        return new DatabasePicture(server, database, tables, foreignKeys, indexes);
    }
}
