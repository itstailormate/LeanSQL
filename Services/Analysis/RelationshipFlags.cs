namespace LeanSQL.Services.Analysis;

/// <summary>What the schema map's side panel says about a foreign key. Pure.</summary>
public static class RelationshipFlags
{
    /// <summary>Some index on the child table starts with exactly the foreign key's columns, in order.</summary>
    public static bool Indexed(DatabasePicture p, AnalysedForeignKey fk) =>
        p.Indexes.Any(i => i.ObjectId == fk.ChildId && i.KeyColumnIds.Count >= fk.Columns.Count &&
                           fk.Columns.Select((c, n) => i.KeyColumnIds[n] == c.Child).All(x => x));

    /// <summary>"indexed" or "no index", then cascade, self, not trusted, disabled as they apply.</summary>
    public static string Describe(DatabasePicture p, AnalysedForeignKey fk)
    {
        var parts = new List<string> { Indexed(p, fk) ? "indexed" : "no index" };
        if (fk.CascadeDelete || fk.CascadeUpdate) parts.Add("cascade");
        if (fk.IsSelf) parts.Add("self");
        if (fk.NotTrusted) parts.Add("not trusted");
        if (fk.Disabled) parts.Add("disabled");
        return string.Join(", ", parts);
    }

    /// <summary>The foreign key's columns on one side, by name, comma-separated.</summary>
    public static string ColumnNames(DatabasePicture p, int tableId, IEnumerable<int> columnIds) =>
        string.Join(", ", columnIds.Select(id => p.Table(tableId)?.Column(id)?.Name ?? $"#{id}"));
}
