using System.IO;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The foreign key flags on the schema map, and the CSV exports of the analysis window.</summary>
public class AnalysisExportTests
{
    private static AnalysedTable T(int id, string schema, string name, long rows = 0, params AnalysedColumn[] cols) =>
        new(id, schema, name, name.Contains('_') ? name[..name.IndexOf('_')] : name, rows, 0, 0, cols);

    private static AnalysedColumn C(int ord, string name, string type = "int", short max = 4, bool key = false, bool nullable = false) =>
        new(ord, name, type, max, nullable, key);

    private static AnalysedForeignKey Fk(int child, int parent, (int, int)[] cols, bool notTrusted = false, bool disabled = false,
        bool cascade = false) => new("FK_" + child + "_" + parent, child, parent, cols, notTrusted, disabled, cascade, false);

    private static DatabasePicture P(AnalysedTable[] tables, AnalysedForeignKey[]? fks = null, AnalysedIndex[]? ix = null) =>
        new("srv", "db", tables, fks ?? [], ix ?? []);

    private static string Write(Action<TextWriter> write)
    {
        using var w = new StringWriter { NewLine = "\n" };
        write(w);
        return w.ToString();
    }

    [Fact]
    public void Indexed_ExactPrefixMatch()
    {
        var fk = Fk(2, 1, [(3, 1)]);
        Assert.True(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(2, "IX", [3, 5], false, false, false)]), fk));
        Assert.False(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(2, "IX", [5, 3], false, false, false)]), fk));
        Assert.False(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(1, "IX", [3], false, false, false)]), fk));
    }

    [Fact]
    public void Indexed_CompositeOrderMatters()
    {
        var fk = Fk(2, 1, [(3, 1), (4, 2)]);
        Assert.False(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(2, "IX", [4, 3], false, false, false)]), fk));
        Assert.True(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(2, "IX", [3, 4, 9], false, false, false)]), fk));
        Assert.False(RelationshipFlags.Indexed(P([], [fk], [new AnalysedIndex(2, "IX", [3], false, false, false)]), fk));
    }

    [Fact]
    public void Describe_AllFlags()
    {
        var fk = new AnalysedForeignKey("FK", 1, 1, [(2, 1)], NotTrusted: true, Disabled: true, CascadeDelete: true, CascadeUpdate: false);
        Assert.Equal("no index, cascade, self, not trusted, disabled", RelationshipFlags.Describe(P([], [fk]), fk));
        var plain = Fk(2, 1, [(1, 1)]);
        Assert.Equal("indexed", RelationshipFlags.Describe(P([], [plain], [new AnalysedIndex(2, "PK", [1], true, true, false)]), plain));
    }

    [Fact]
    public void Csv_EscapesCommaQuoteNewline()
    {
        var text = Write(w => ResultText.WriteCsv(w, ["a,b", "c"], [new string?[] { "x\"y", "line1\nline2" }, new string?[] { null, "plain" }]));
        Assert.Equal("\"a,b\",c\n\"x\"\"y\",\"line1\nline2\"\n,plain\n", text);
    }

    [Fact]
    public void ColumnRows_HeaderAndOrder_AsMatesQuery()
    {
        var p = P([
            T(1, "dbo", "WEB_Z", rows: 5, C(2, "b"), C(1, "a", key: true)),
            T(2, "zzz", "WEB_A", rows: 3, C(1, "Name", "nvarchar", 100, nullable: true)),
            T(3, "dbo", "Order", rows: 0, C(1, "x", "varchar", -1)),
        ]);
        var lines = Write(w => AnalysisExport.ColumnRows(w, p)).TrimEnd('\n').Split('\n');
        Assert.Equal("table_schema,table_name,app_prefix,ordinal_position,column_name,data_type,max_length,is_nullable," +
                     "in_pk_or_unique_index,row_count", lines[0]);
        Assert.Equal(new[]
        {
            "dbo,Order,Order,1,x,varchar,-1,0,0,0",
            "zzz,WEB_A,WEB,1,Name,nvarchar,100,1,0,3",
            "dbo,WEB_Z,WEB,1,a,int,4,0,1,5",
            "dbo,WEB_Z,WEB,2,b,int,4,0,0,5",
        }, lines[1..]);
    }

    [Fact]
    public void ColumnRows_Empty_HeaderOnly()
    {
        var lines = Write(w => AnalysisExport.ColumnRows(w, P([]))).TrimEnd('\n').Split('\n');
        Assert.Single(lines);
    }

    [Fact]
    public void TableSummary_KeepsGivenOrder()
    {
        var p = P([T(1, "dbo", "A", rows: 4, C(1, "a")), T(2, "dbo", "B", rows: 0, C(1, "b", key: true))]);
        var lines = new[] { OverviewStats.Line(p.Table(2)!, GroupBy.Schema), OverviewStats.Line(p.Table(1)!, GroupBy.Schema) };
        var text = Write(w => AnalysisExport.TableSummary(w, lines)).TrimEnd('\n').Split('\n');
        Assert.Equal("table,group,rows,columns,declared_width_bytes,max_columns,used_kb,reserved_kb,kb_per_row,has_key", text[0]);
        Assert.StartsWith("dbo.B,dbo,0,", text[1]);
        Assert.EndsWith(",,1", text[1]);
        Assert.StartsWith("dbo.A,dbo,4,", text[2]);
    }

    [Fact]
    public void Relationships_GuessedRowsCarryScore_RealRowsBlank()
    {
        var p = P(
            [T(1, "dbo", "Customer", 0, C(1, "CustomerId", key: true)), T(2, "shop", "Parcel", 0, C(1, "ParcelId", key: true), C(2, "CustomerId"), C(3, "Other"))],
            [new AnalysedForeignKey("FK_Parcel_Customer", 2, 1, [(2, 1)], false, false, false, false)]);
        var guessed = new[] { new GuessedLink(2, 3, 1, 1, 80, "why") };
        var lines = Write(w => AnalysisExport.Relationships(w, p, guessed)).TrimEnd('\n').Split('\n');
        Assert.Equal("child_table,child_columns,parent_table,parent_columns,name,flags,guessed_score", lines[0]);
        Assert.Equal("shop.Parcel,CustomerId,dbo.Customer,CustomerId,FK_Parcel_Customer,no index,", lines[1]);
        Assert.Equal("shop.Parcel,Other,dbo.Customer,CustomerId,,guessed,80", lines[2]);
    }
}
