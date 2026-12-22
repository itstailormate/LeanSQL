using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The catalog read of the database analysis window, and the picture that the app builds from its rows.</summary>
public class AnalysisPictureTests
{
    private static ColumnRow Col(int id, string table, int ordinal, string column = "c", string type = "int", short max = 4,
        bool key = false, long? rows = 0, string schema = "dbo") =>
        new(id, schema, table, table.Split('_')[0], ordinal, column, type, max, false, key, rows);

    private static DatabasePicture Build(IEnumerable<ColumnRow> cols, IEnumerable<SizeRow>? sizes = null,
        IEnumerable<FkRow>? fks = null, IEnumerable<IndexColumnRow>? ix = null) =>
        PictureBuilder.Build("srv", "db", cols, sizes ?? [], fks ?? [], ix ?? []);

    [Fact]
    public void CatalogSql_Read_HasNoSchemaFilter() => Assert.DoesNotContain("s.name NOT IN", CatalogSql.Read);

    [Fact]
    public void CatalogSql_Read_KeyIgnoresFilteredIndexes() => Assert.Contains("has_filter = 0", CatalogSql.Read);

    [Fact]
    public void CatalogSql_Read_HasNoOrderByInColumnsSet()
    {
        var first = CatalogSql.Read[..CatalogSql.Read.IndexOf(';')];
        Assert.DoesNotContain("ORDER BY", first, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CatalogSql_Read_IndexesSkipHypotheticalAndDisabled()
    {
        Assert.Contains("i.is_hypothetical = 0", CatalogSql.Read);
        Assert.Contains("i.is_disabled = 0", CatalogSql.Read);
    }

    [Fact]
    public void CatalogSql_Keys_OnlyKeyColumnsOfLiveIndexes()
    {
        // INCLUDE and partitioning columns (key_ordinal 0), disabled indexes and hypothetical indexes do not make a column a key.
        var first = CatalogSql.Read[..CatalogSql.Read.IndexOf(';')];
        Assert.Contains("ic.key_ordinal > 0", first);
        Assert.Contains("i.is_hypothetical = 0", first);
        Assert.Contains("i.is_disabled = 0", first);
    }

    [Fact]
    public void CatalogSql_ReadAndOpenQuery_ShareTheColumnQuery()
    {
        // One copy of the mapping query. The first statement of the read is the statement of Open query, with
        // object_id added and without the ORDER BY.
        var first = CatalogSql.Read[..CatalogSql.Read.IndexOf(';')];
        var open = CatalogSql.OpenQuery[CatalogSql.OpenQuery.IndexOf("SELECT", StringComparison.Ordinal)..CatalogSql.OpenQuery.IndexOf("ORDER BY", StringComparison.Ordinal)];
        static string Squash(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("SELECT t.object_id, " + Squash(open)["SELECT ".Length..], Squash(first));
    }

    [Fact]
    public void CatalogSql_OpenQuery_KeepsMatesOrderBy()
    {
        Assert.Contains("ORDER BY app_prefix, table_name, ordinal_position", CatalogSql.OpenQuery);
        Assert.Contains("has_filter = 0", CatalogSql.OpenQuery);
        Assert.DoesNotContain("s.name NOT IN", CatalogSql.OpenQuery);
    }

    [Fact]
    public void Build_GroupsColumnsByTable_InOrdinalOrder()
    {
        var p = Build([Col(1, "A", 2, "a2"), Col(2, "B", 1, "b1"), Col(1, "A", 1, "a1"), Col(2, "B", 2, "b2")]);
        Assert.Equal(new[] { "a1", "a2" }, p.Table(1)!.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "b1", "b2" }, p.Table(2)!.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Build_SizesInKb_PagesTimesEight()
    {
        var p = Build([Col(1, "A", 1)], [new SizeRow(1, 12, 10)]);
        Assert.Equal(80, p.Table(1)!.UsedKb);
        Assert.Equal(96, p.Table(1)!.ReservedKb);
    }

    [Fact]
    public void Build_NullCountsBecomeZero()
    {
        var p = Build([Col(1, "A", 1, rows: null), Col(2, "B", 1, rows: null)], [new SizeRow(1, null, null)]);
        Assert.Equal(0, p.Table(1)!.Rows);
        Assert.Equal(0, p.Table(1)!.UsedKb);
        Assert.Equal(0, p.Table(1)!.ReservedKb);
        Assert.Equal(0, p.Table(2)!.UsedKb); // no size row
    }

    [Fact]
    public void Build_CompositeFk_ColumnsInOrdinalOrder()
    {
        var p = Build([Col(1, "A", 1), Col(2, "B", 1)], fks:
        [
            // The rows come in a random sequence. The flags are on the foreign key, thus each row of the key has them.
            new FkRow("FK_A_B", 1, 2, 2, 20, 200, true, false, 1, 0),
            new FkRow("FK_A_B", 1, 2, 1, 10, 100, true, false, 1, 0),
        ]);
        var fk = Assert.Single(p.ForeignKeys);
        Assert.Equal((10, 100), fk.Columns[0]);
        Assert.Equal((20, 200), fk.Columns[1]);
        Assert.True(fk.NotTrusted);
        Assert.True(fk.CascadeDelete);
        Assert.False(fk.CascadeUpdate);
        Assert.False(fk.IsSelf);
    }

    [Fact]
    public void Build_Indexes_KeyColumnsInKeyOrder()
    {
        var p = Build([Col(1, "A", 1)], ix:
        [
            new IndexColumnRow(1, 3, "IX_A", 2, 5, false, true, false),
            new IndexColumnRow(1, 3, "IX_A", 1, 7, false, true, false),
        ]);
        var ix = Assert.Single(p.Indexes);
        Assert.Equal(new[] { 7, 5 }, ix.KeyColumnIds);
        Assert.True(ix.IsUnique);
    }

    [Fact]
    public void Table_DeclaredWidth_SkipsMaxColumns()
    {
        var p = Build([Col(1, "A", 1, type: "int", max: 4), Col(1, "A", 2, type: "nvarchar", max: 100),
                       Col(1, "A", 3, type: "nvarchar", max: -1)]);
        Assert.Equal(104, p.Table(1)!.DeclaredWidth);
        Assert.Equal(1, p.Table(1)!.MaxColumns);
    }

    [Fact]
    public void Table_HasKey_WhenAnyColumnInKey()
    {
        var p = Build([Col(1, "A", 1), Col(1, "A", 2, key: true), Col(2, "B", 1)]);
        Assert.True(p.Table(1)!.HasKey);
        Assert.False(p.Table(2)!.HasKey);
    }

    [Fact]
    public void Picture_Schemas_SortedDistinct()
    {
        var p = Build([Col(1, "A", 1, schema: "z"), Col(2, "B", 1, schema: "a"), Col(3, "C", 1, schema: "z")]);
        Assert.Equal(new[] { "a", "z" }, p.Schemas);
    }
}
