using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Names, warnings, uses and new names of the variables of Visual Query, and the list for @.</summary>
public class VariableRuleTests
{
    private readonly Query _query = new();
    private readonly BuilderTable _orders;

    private static readonly BuilderColumn[] IdOnly = { new() { Name = "Id", Type = "int" } };

    public VariableRuleTests() => _orders = Block.AddTable("Shop", "dbo", "Orders", IdOnly, 0, 0);

    private QueryBlock Block => _query.Parts[0];
    private ColumnRef Id => new(_orders, "Id");

    private QueryVariable Declare(string name, string type = "int", string value = "")
    {
        var variable = new QueryVariable { Name = name, Type = type, Value = value };
        _query.Variables.Items.Add(variable);
        return variable;
    }

    // ───────────────────────────── names and warnings ─────────────────────────────

    [Theory]
    [InlineData("From", "@From")]
    [InlineData(" @From ", "@From")]
    [InlineData("@idő_1", "@idő_1")]
    [InlineData("", null)]
    [InlineData("@", null)]
    [InlineData("1x", null)]
    [InlineData("@@x", null)]
    [InlineData("my name", null)]
    public void Names(string typed, string? name) => Assert.Equal(name, VariableRules.CleanName(typed));

    [Fact]
    public void A_new_name_is_free()
    {
        Declare("@variable1");
        Assert.Equal("@Variable2", VariableRules.NewName(_query.Variables));
    }

    [Theory]
    [InlineData("nvarchar", "nvarchar without a length keeps only 1 character. Type a length, for example nvarchar(100).")]
    [InlineData("CHAR", "CHAR without a length keeps only 1 character. Type a length, for example CHAR(100).")]
    [InlineData(" ", "Pick or type a type.")]
    [InlineData("nvarchar(100)", null)]
    [InlineData("decimal", null)]
    [InlineData("date", null)]
    public void Type_warnings(string type, string? warning) => Assert.Equal(warning, VariableRules.Problem(_query.Variables, Declare("@x", type)));

    [Theory]
    [InlineData("@b", "Uses @b, which is declared below it. Move this row down.")]
    [InlineData("=@b + 1", "Uses @b, which is declared below it. Move this row down.")]
    [InlineData("=@a + 1", "The value of @a uses @a itself.")]
    [InlineData("=@z", "Uses @z, which isn't declared.")]
    [InlineData("=@first", null)]
    [InlineData("DATEADD(DAY, 1, @b)", "Uses @b, which is declared below it. Move this row down.")] // without the "="
    [InlineData("@home", "Uses @home, which isn't declared.")] // an int cannot be this text
    [InlineData("=@@SPID", null)]
    [InlineData("='@b'", null)]
    public void Value_warnings(string value, string? warning)
    {
        Declare("@first");
        var a = Declare("@a", value: value);
        Declare("@b");
        Assert.Equal(warning, VariableRules.Problem(_query.Variables, a));
    }

    [Theory]
    [InlineData("UPPER(@x)", "This is saved as text. If it is SQL, start it with =.")]
    [InlineData("=UPPER('a')", null)]
    [InlineData("@home", null)]
    [InlineData("Budapest (HU)", null)]
    public void A_text_that_looks_like_sql_gets_a_warning(string value, string? warning) =>
        Assert.Equal(warning, VariableRules.Problem(_query.Variables, Declare("@t", "nvarchar(50)", value)));

    [Fact]
    public void Sql_without_the_equals_sign_gets_the_new_name()
    {
        var from = Declare("@From", "date", "2026-12-01");
        var to = Declare("@To", "date", "DATEADD(MONTH, 1, @From)");
        Assert.Equal(new[] { "the value of @To" }, VariableUses.Of(_query, "@From"));
        VariableUses.Rename(_query, from, "@Start");
        Assert.Equal("DATEADD(MONTH, 1, @Start)", to.Value);
        _query.Variables.Items.Reverse();
        Assert.Equal("Uses @Start, which is declared below it. Move this row down.", VariableRules.Problem(_query.Variables, to));
    }

    [Fact]
    public void Other_warnings()
    {
        var x = Declare("@x");
        x.IsUndeclared = true;
        Assert.Equal("Not declared in your SQL: check the type.", VariableRules.Problem(_query.Variables, x));
        _query.Variables.Setup = "DECLARE @X int";
        Assert.Equal("@x is declared twice.", VariableRules.Problem(_query.Variables, x));
    }

    // ───────────────────────────── uses and new names ─────────────────────────────

    [Fact]
    public void Each_location_is_found_and_gets_the_new_name()
    {
        var x = Declare("@From");
        var y = Declare("@y", value: "=@From + 1");
        var customers = Block.AddTable("Shop", "dbo", "Customers", IdOnly, 0, 0);
        var on = new ColumnCondition { Left = new ColumnRef(customers, "Id"), Value = "@from" };
        Block.SetJoin(new Join { First = _orders, Second = customers, Conditions = { on } });
        var list = new ColumnCondition { Left = Id, Op = CompareOp.In, Value = "1, =ISNULL(@From, 2), @From" };
        var sql = new SqlCondition { Sql = "o.Id > @From OR o.Id = '@From' -- @From" };
        Block.Filters.AddRange(new Condition[] { list, sql });
        var having = new ColumnCondition { Left = Id, Agg = Aggregate.Count, Op = CompareOp.Between, Value = "1", Value2 = "@From" };
        Block.GroupFilters.Add(having);
        var calculated = new OutputColumn { Expression = "@From + @FromDate" };
        var leg = new CaseLeg { When = { new ColumnCondition { Left = Id, Value = "@From" } }, Then = "@From" };
        var choice = new CaseExpression { Legs = { leg }, Else = "@From" };
        var step = new FormatStep { Kind = FormatKind.Coalesce, Fallbacks = "@From, 0" };
        Block.Outputs.AddRange(new[] { calculated, new OutputColumn { Case = choice }, new OutputColumn { Ref = Id, Steps = { step } } });
        Block.UseTop = true;
        Block.TopValue = "@From";
        var sort = new SortItem { Raw = "o.Id % @From" };
        _query.OrderBy.Add(sort);
        _query.Suffix = "OFFSET @From ROWS";
        var cte = _query.AddCte();
        cte.RawSql = "SELECT @From AS A";

        Assert.Equal(new[]
        {
            "the value of @y", "the SQL of Cte1", "TOP in Main query", "a column of Main query", "WHERE of Main query",
            "HAVING of Main query", "the join of o and c in Main query", "ORDER BY", "the text after ORDER BY"
        }, VariableUses.Of(_query, "@FROM"));

        Assert.True(VariableUses.Rename(_query, x, "@Start"));
        Assert.Equal("@Start", x.Name);
        Assert.Equal("=@Start + 1", y.Value);
        Assert.Equal("@Start", on.Value);
        Assert.Equal("1, =ISNULL(@Start, 2), @Start", list.Value);
        Assert.Equal("o.Id > @Start OR o.Id = '@From' -- @From", sql.Sql);
        Assert.Equal("@Start", having.Value2);
        Assert.Equal("@Start + @FromDate", calculated.Expression);
        Assert.Equal(("@Start", "@Start", "@Start"), (leg.When[0].Value, leg.Then, choice.Else));
        Assert.Equal("@Start, 0", step.Fallbacks);
        Assert.Equal("@Start", Block.TopValue);
        Assert.Equal("o.Id % @Start", sort.Raw);
        Assert.Equal("OFFSET @Start ROWS", _query.Suffix);
        Assert.Equal("SELECT @Start AS A", cte.RawSql);
        Assert.Empty(VariableUses.Of(_query, "@From"));
    }

    [Fact]
    public async Task An_apply_call_gets_the_new_name()
    {
        var result = await SqlImport.ImportAsync("SELECT s.value FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, @sep) s", "Shop",
            (_, _, _) => Task.FromResult<IReadOnlyList<BuilderColumn>?>(new BuilderColumn[] { new() { Name = "Tags", Type = "nvarchar(200)" } }));
        var separator = new QueryVariable { Name = "@sep", Type = "nchar(1)", Value = "," };
        result.Query.Variables.Items.Add(separator);
        Assert.Equal(new[] { "the APPLY s in Main query" }, VariableUses.Of(result.Query, "@sep"));
        VariableUses.Rename(result.Query, separator, "@by");
        Assert.Contains("STRING_SPLIT(o.Tags, @by)", SqlGenerator.Generate(result.Query));
    }

    [Theory]
    [InlineData("mail @From me")]
    [InlineData("'@From'")]
    [InlineData("@FromDate")]
    public void Text_does_not_use_the_variable(string value)
    {
        var x = Declare("@From");
        var filter = new ColumnCondition { Left = Id, Value = value };
        Block.Filters.Add(filter);
        Assert.Empty(VariableUses.Of(_query, "@From"));
        Assert.False(VariableUses.Rename(_query, x, "@Start"));
        Assert.Equal(value, filter.Value);
    }

    [Fact]
    public void A_text_that_the_sql_does_not_contain_now_follows_the_name_but_does_not_count_as_a_use()
    {
        var x = Declare("@From");
        Block.TopValue = "@From"; // TOP is off
        var filter = new ColumnCondition { Left = Id, Op = CompareOp.IsNull, Value = "@From" };
        Block.Filters.Add(filter);
        Assert.Empty(VariableUses.Of(_query, "@From"));
        VariableUses.Rename(_query, x, "@Start");
        Assert.Equal(("@Start", "@Start"), (Block.TopValue, filter.Value));
    }

    // ───────────────────────────── the list for @ ─────────────────────────────

    private static readonly VariableChoice[] Known =
    {
        new("@Country", "nchar(2)"), new("@From", "date"), new("@FromId", "int"), new("@To", "datetime2")
    };

    /// <summary>"start: names" for the text with | as the caret.</summary>
    private static string? List(string text, bool isSql = false, string type = "")
    {
        var caret = text.IndexOf('|');
        return VariableChoices.For(Known, text.Remove(caret, 1), caret, isSql, type) is { } match
            ? $"{match.Start}: {string.Join(" ", match.Choices.Select(c => c.Name))}"
            : null;
    }

    [Theory]
    [InlineData("@|", "0: @Country @From @FromId @To")]
    [InlineData("@fr|", "0: @From @FromId")]
    [InlineData("@From|", "0: @From @FromId")]
    [InlineData("@FromId|", null)] // complete
    [InlineData("@x|", null)]
    [InlineData("1, @t|", "3: @To")]
    [InlineData("=ISNULL(@t|, 1)", "8: @To")]
    [InlineData("1, =ISNULL(@t|, 1)", "11: @To")]
    [InlineData("mail @t|", null)] // a text
    [InlineData("a@t|", null)]
    [InlineData("@@t|", null)]
    [InlineData("'@t|'", null)]
    [InlineData("@t|o", null)] // in a word
    [InlineData("|", null)]
    public void The_list_in_a_value_box(string text, string? list) => Assert.Equal(list, List(text));

    [Fact]
    public void In_sql_a_variable_can_be_everywhere() => Assert.Equal("7: @To", List("o.Id > @t|", isSql: true));

    [Fact]
    public void Similar_types_come_first() => Assert.Equal("0: @From @To @Country @FromId", List("@|", type: "date"));

    [Fact]
    public void A_value_of_a_variable_offers_only_the_variables_above_it()
    {
        Declare("@a");
        var b = Declare("@b");
        _query.Variables.Setup = "DECLARE @s int";
        Assert.Equal(new[] { "@s", "@a" }, VariableChoices.Of(_query.Variables, b).Select(c => c.Name));
        Assert.Equal(3, VariableChoices.Of(_query.Variables).Count);
    }
}
