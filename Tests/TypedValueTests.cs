using LeanSQL.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The values that the user types in the builder, as SQL: numbers, text, lists and "=expr".</summary>
public class TypedValueTests
{
    [Theory]
    [InlineData("5", "5")]
    [InlineData("-1.50", "-1.50")]
    [InlineData("1,000", "N'1,000'")] // "THEN 1,000" is not valid SQL
    [InlineData("1,5", "N'1,5'")]
    [InlineData("O'Brien", "N'O''Brien'")]
    [InlineData("'as typed'", "'as typed'")]
    [InlineData("n'as typed'", "n'as typed'")]
    [InlineData("=GETDATE()", "GETDATE()")]
    [InlineData("null", "NULL")]
    [InlineData(" ", "NULL")]
    public void Result_values(string typed, string sql) => Assert.Equal(sql, TypedValue.ForResult(typed));

    [Theory]
    [InlineData("5", "int", "5")]
    [InlineData("5", "varchar(10)", "'5'")]
    [InlineData("5", "nvarchar(10)", "N'5'")]
    [InlineData("1,000", "decimal(18,2)", "'1,000'")] // SQL Server then tells that the value is not a number
    [InlineData("", "varchar(10)", "''")]
    [InlineData("=o.Id", "int", "o.Id")]
    [InlineData("Győző", "", "N'Győző'")] // the app does not know the type (a #temp table): without N, a Latin1 database loses ő
    [InlineData("Győző", "expression", "N'Győző'")]
    [InlineData("Győző", "varchar(10)", "'Győző'")] // with N, SQL Server possibly does not use the index
    public void Column_values(string typed, string type, string sql) => Assert.Equal(sql, TypedValue.ForColumn(typed, type));

    [Fact]
    public void A_count_is_a_number_for_all_column_types() => Assert.Equal("10", TypedValue.ForColumn("10", "nvarchar(10)", numeric: true));

    [Theory]
    [InlineData("a, 'b, c', d", new[] { "a", "'b, c'", "d" })]
    [InlineData("=ISNULL(a, b), 2", new[] { "=ISNULL(a, b)", "2" })]
    [InlineData("=[x, y], 2", new[] { "=[x, y]", "2" })]
    [InlineData("1,, 2,", new[] { "1", "2" })]
    [InlineData("a), b", new[] { "a)", "b" })]
    public void Lists_split_only_on_the_outer_commas(string list, string[] parts) => Assert.Equal(parts, TypedValue.SplitList(list));

    [Fact]
    public void An_in_list_can_contain_a_function_call()
    {
        var columns = SourceColumns.All(new BuilderColumn[] { new() { Name = "Id", Type = "int" } });
        var table = new BuilderTable { Name = "Orders", Alias = "o", OwnColumns = columns };
        var condition = new ColumnCondition { Left = new ColumnRef(table, "Id"), Op = CompareOp.In, Value = "=ISNULL(o.A, o.B), 2" };
        Assert.Equal("o.Id IN (ISNULL(o.A, o.B), 2)", SqlGenerator.ConditionText(new Query(), condition));
    }
}
