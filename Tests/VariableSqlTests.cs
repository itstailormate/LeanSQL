using LeanSQL.Builder;
using Xunit;
using TSql170Parser = Microsoft.SqlServer.TransactSql.ScriptDom.TSql170Parser; // only this: ScriptDom also has a CaseExpression

namespace LeanSQL.Tests;

/// <summary>The SQL of the variables of Visual Query: their DECLARE statements, and the values that use them.</summary>
public class VariableSqlTests
{
    private readonly Query _query = new();
    private readonly BuilderTable _orders;

    public VariableSqlTests() => _orders = Block.AddTable("Shop", "dbo", "Orders", new BuilderColumn[]
    {
        new() { Name = "Id", Type = "int" },
        new() { Name = "Created", Type = "date" },
        new() { Name = "Country", Type = "nchar(2)" }
    }, 0, 0);

    private QueryBlock Block => _query.Parts[0];

    private QueryVariable Declare(string name, string type, string value = "")
    {
        var variable = new QueryVariable { Name = name, Type = type, Value = value };
        _query.Variables.Items.Add(variable);
        return variable;
    }

    private ColumnRef Column(string name) => new(_orders, name);

    /// <summary>The SQL of the query. SQL Server must be able to parse it.</summary>
    private string Sql()
    {
        var sql = SqlGenerator.Generate(_query);
        new TSql170Parser(initialQuotedIdentifiers: true).Parse(new System.IO.StringReader(sql), out var errors);
        Assert.True(errors.Count == 0, errors.Count == 0 ? "" : $"{errors[0].Message}\n{sql}");
        return sql;
    }

    private string Where(CompareOp op, string value, string column = "Country", string value2 = "")
    {
        Block.Filters.Clear();
        Block.Filters.Add(new ColumnCondition { Left = Column(column), Op = op, Value = value, Value2 = value2 });
        return Sql().Split("WHERE ")[1].TrimEnd(';');
    }

    [Fact]
    public void Declarations_come_first_in_their_sequence()
    {
        Declare("@From", "date", "2026-12-01");
        Declare("@To", "date", "=DATEADD(MONTH, 1, @From)");
        Declare("@Country", "nchar(2)", "HU");
        Declare("@Max", "int", "5");
        Declare("@Empty", "int");
        Declare("@Null", "int", "NULL");
        Assert.Equal("""
            DECLARE @From date = '2026-12-01';
            DECLARE @To date = DATEADD(MONTH, 1, @From);
            DECLARE @Country nchar(2) = N'HU';
            DECLARE @Max int = 5;
            DECLARE @Empty int;
            DECLARE @Null int = NULL;

            SELECT *
            FROM dbo.Orders AS o;
            """.ReplaceLineEndings("\n"), Sql());
    }

    [Fact]
    public void The_signature_and_the_layout_line_stay_at_the_top()
    {
        Declare("@x", "int", "1");
        var lines = SqlGenerator.Generate(_query, signed: true, layout: true).Split('\n');
        Assert.Equal(CanvasLayout.Signature, lines[0]);
        Assert.StartsWith("-- LeanSQL layout: ", lines[1]);
        Assert.Equal("DECLARE @x int = 1;", lines[2]);
        Assert.Equal("", lines[3]);
        Assert.StartsWith("SELECT", lines[4]);
    }

    [Fact]
    public void Without_variables_the_sql_is_the_same_as_before() => Assert.Equal("SELECT *\nFROM dbo.Orders AS o;", Sql());

    [Fact]
    public void A_declared_name_is_a_variable_in_each_comparison()
    {
        Declare("@Land", "nchar(2)", "HU");
        Declare("@n", "int", "1");
        Assert.Equal("o.Country = @Land", Where(CompareOp.Equal, "@Land"));
        Assert.Equal("o.Country = @land", Where(CompareOp.Equal, " @land "));
        Assert.Equal("o.Id IN (1, @n)", Where(CompareOp.In, "1, @n", "Id"));
        Assert.Equal("o.Id BETWEEN @n AND 9", Where(CompareOp.Between, "@n", "Id", "9"));
    }

    [Fact]
    public void Other_text_with_an_at_sign_stays_text()
    {
        Declare("@Land", "nchar(2)", "HU");
        Assert.Equal("o.Country = N'@home'", Where(CompareOp.Equal, "@home"));
        Assert.Equal("o.Country = '@Land'", Where(CompareOp.Equal, "'@Land'"));
        Assert.Equal("o.Country = N'to @Land'", Where(CompareOp.Equal, "to @Land"));
    }

    [Fact]
    public void A_value_can_use_only_the_variables_above_it()
    {
        Declare("@a", "nvarchar(10)", "@b");
        Declare("@b", "nvarchar(10)", "@a");
        Assert.StartsWith("DECLARE @a nvarchar(10) = N'@b';\nDECLARE @b nvarchar(10) = @a;\n", Sql());
    }

    [Theory]
    [InlineData("date", "DATEADD(MONTH, 1, @a)", "DATEADD(MONTH, 1, @a)")]
    [InlineData("datetime2(3)", " SYSDATETIME() ", "SYSDATETIME()")]
    [InlineData("int", "@a + 1", "@a + 1")]
    [InlineData("uniqueidentifier", "NEWID()", "NEWID()")]
    [InlineData("date", "2026-12-01", "'2026-12-01'")]
    [InlineData("nvarchar(50)", "DATEADD(MONTH, 1, @a)", "N'DATEADD(MONTH, 1, @a)'")] // a text type can hold this text
    [InlineData("nvarchar(50)", "=UPPER(@a)", "UPPER(@a)")]
    public void Sql_needs_no_equals_sign_if_the_type_cannot_hold_such_a_text(string type, string value, string sql)
    {
        Declare("@a", "int", "1");
        Declare("@b", type, value);
        Assert.Contains($"DECLARE @b {type} = {sql};\n", Sql());
    }

    [Theory]
    [InlineData("NVARCHAR(50)", "Győr", "N'Győr'")]
    [InlineData("[nvarchar](50)", "Győr", "N'Győr'")]
    [InlineData("sysname", "Orders", "N'Orders'")]
    [InlineData("VARCHAR(50)", "Pest", "'Pest'")]
    [InlineData("INT", "5", "5")]
    [InlineData("dbo.UpdateNote", "a(b)", "'a(b)'")] // not a date type
    public void The_type_can_have_capitals_and_brackets(string type, string value, string sql)
    {
        Declare("@x", type, value);
        Assert.StartsWith($"DECLARE @x {type} = {sql};\n", Sql());
    }

    [Fact]
    public void A_name_that_goes_from_the_setup_sql_stays_a_variable()
    {
        _query.Variables.Setup = "DECLARE @c nchar(2) = N'HU'";
        Assert.Equal("o.Country = @c", Where(CompareOp.Equal, "@c"));
        Assert.Null(VariableRules.SetupProblem(_query));

        _query.Variables.Setup = "DECLARE @cc nchar(2) = N'HU'";
        Assert.Equal("o.Country = @c", Where(CompareOp.Equal, "@c")); // SQL Server tells that it is not declared
        Assert.Equal("@c is still used (WHERE of Main query), but it isn't declared any more.", VariableRules.SetupProblem(_query));
        Assert.Equal(new[] { "@cc" }, VariableChoices.Of(_query.Variables).Select(v => v.Name));

        Declare("@c", "nchar(2)", "DK");
        Assert.Null(VariableRules.SetupProblem(_query));
    }

    [Fact]
    public void A_preview_does_not_limit_the_variables()
    {
        _query.Variables.Setup = "DECLARE @s int = 0;\nSELECT @s = @s + Id FROM dbo.Orders;";
        var sql = Sql();
        var preview = SqlGenerator.ForPreview(_query, sql);
        Assert.StartsWith("SET ROWCOUNT 0; DECLARE @s int = 0;\nSELECT @s = @s + Id FROM dbo.Orders; SET ROWCOUNT 100;\n\nSELECT *", preview);
        Assert.Equal(sql.Split('\n').Length, preview.Split('\n').Length); // the lines of an error stay correct
        _query.Variables.Setup = "";
        Assert.Equal(Sql(), SqlGenerator.ForPreview(_query, Sql()));
    }

    [Fact]
    public void Variables_work_in_case_coalesce_join_having_and_top()
    {
        Declare("@n", "int", "1");
        var columns = new BuilderColumn[] { new() { Name = "Id", Type = "int" } };
        var customers = Block.AddTable("Shop", "dbo", "Customers", columns, 0, 0);
        var on = new ColumnCondition { Left = new ColumnRef(customers, "Id"), Value = "@n" };
        Block.SetJoin(new Join { First = _orders, Second = customers, Conditions = { on } });
        var leg = new CaseLeg { When = { new ColumnCondition { Left = Column("Id"), Value = "@n" } }, Then = "@n" };
        Block.Outputs.Add(new OutputColumn { Alias = "C", Case = new CaseExpression { Legs = { leg }, Else = "@n" } });
        var step = new FormatStep { Kind = FormatKind.Coalesce, Fallbacks = "@n, 0" };
        Block.Outputs.Add(new OutputColumn { Ref = Column("Id"), Alias = "F", Steps = { step } });
        Block.GroupFilters.Add(new ColumnCondition { Left = Column("Id"), Agg = Aggregate.Count, Op = CompareOp.Greater, Value = "@n" });
        Block.UseTop = true;
        Block.TopValue = "@n";
        var sql = ImportCheck.Flat(Sql());
        Assert.Contains("SELECT TOP (@n) ", sql);
        Assert.Contains("ON c.Id = @n", sql);
        Assert.Contains("WHEN o.Id = @n THEN @n ELSE @n END", sql);
        Assert.Contains("COALESCE(o.Id, @n, 0)", sql);
        Assert.Contains("HAVING COUNT(o.Id) > @n", sql);
    }

    [Fact]
    public void The_query_does_not_group_on_a_variable()
    {
        Declare("@n", "int", "1");
        Block.Outputs.Add(new OutputColumn { Expression = "@n", Alias = "N" });
        Block.Outputs.Add(new OutputColumn { Ref = Column("Country") });
        Block.Outputs.Add(new OutputColumn { Ref = Column("Id"), Agg = Aggregate.Count, Alias = "Rows" });
        Assert.EndsWith("GROUP BY o.Country;", Sql());
    }

    [Theory]
    [InlineData(FlowStage.Sources)]
    [InlineData(FlowStage.Columns)]
    [InlineData(FlowStage.Result)]
    public void Each_preview_declares_the_variables(FlowStage stage)
    {
        Declare("@n", "int", "1");
        Assert.StartsWith("DECLARE @n int = 1;\n\nSELECT", SqlGenerator.PreviewUpTo(_query, stage, Block));
    }

    [Theory]
    [InlineData("DECLARE @s int = 1; SET @s += 1", "DECLARE @s int = 1; SET @s += 1;\nDECLARE @n int = @s;\n")]
    [InlineData("DECLARE @s int = 1 -- one", "DECLARE @s int = 1 -- one\n;\nDECLARE @n int = @s;\n")]
    public void Setup_sql_comes_before_the_rows_and_its_variables_count(string setup, string start)
    {
        _query.Variables.Setup = setup;
        Declare("@n", "int", "@s");
        Assert.StartsWith(start, Sql());
        Assert.Equal("o.Id = @S", Where(CompareOp.Equal, "@S", "Id"));
    }
}
