using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Autocomplete matches and sources, and the detection of calls for the parameter hint.</summary>
public class EditorHelpTests
{
    [Fact]
    public void Every_listed_function_has_a_signature() =>
        Assert.DoesNotContain(SqlWords.Functions, f => FunctionCatalog.Find(f) == null);

    [Fact]
    public void Aliases_are_read_with_and_without_AS()
    {
        var sources = CompletionSource.Sources("SELECT * FROM dbo.Orders o JOIN Shop.dbo.OrderItems AS oi ON oi.OrderId = o.Id WHERE 1 = 1");
        Assert.Equal("Orders", sources["o"].Table);
        Assert.Equal("dbo.OrderItems".Split('.')[1], sources["oi"].Table);
        Assert.Equal("Shop.dbo.OrderItems", sources["oi"].FullName);
        Assert.False(sources.ContainsKey("WHERE"));
    }

    [Fact]
    public void Prefix_matches_come_first_then_by_kind()
    {
        var entries = new[]
        {
            new CompletionEntry("ORDER", EntryKind.Keyword, ""),
            new CompletionEntry("OrderId", EntryKind.Column, ""),
            new CompletionEntry("dbo.Orders", EntryKind.Table, ""),
            new CompletionEntry("oi", EntryKind.Alias, ""),
            new CompletionEntry("CustomerOrder", EntryKind.Column, "")
        };
        Assert.Equal(new[] { "OrderId", "dbo.Orders", "ORDER", "CustomerOrder" },
            CompletionSource.Filter(entries, "ord").Select(e => e.Text));
        Assert.Equal("oi", CompletionSource.Filter(entries, "oi")[0].Text);
    }

    [Theory]
    [InlineData("end", "END")]
    [InlineData("orders", "dbo.Orders")]
    [InlineData("en", "EndDate")]
    public void A_complete_word_comes_first(string typed, string first)
    {
        var entries = new[]
        {
            new CompletionEntry("EndDate", EntryKind.Column, ""),
            new CompletionEntry("OrdersTotal", EntryKind.Column, ""),
            new CompletionEntry("dbo.Orders", EntryKind.Table, ""),
            new CompletionEntry("END", EntryKind.Keyword, "")
        };
        Assert.Equal(first, CompletionSource.Filter(entries, typed)[0].Text);
    }

    [Theory]
    [InlineData("END", EntryKind.Keyword, "end", false, true)]
    [InlineData("EndDate", EntryKind.Column, "end", false, false)] // the user selected a different entry
    [InlineData("COUNT", EntryKind.Function, "COUNT", false, false)] // a function gets its brackets
    [InlineData("END", EntryKind.Keyword, "END", true, false)] // the cursor is in EndDate: do not split the word
    [InlineData("dbo.Orders", EntryKind.Table, "Orders", false, false)] // the entry adds the schema
    public void Enter_after_a_complete_word_makes_a_new_line(string text, EntryKind kind, string word, bool letterFollows, bool newLine)
    {
        Assert.Equal(newLine, CompletionSource.EnterMakesNewLine(new CompletionEntry(text, kind, ""), word, letterFollows));
    }

    [Theory]
    [InlineData("SELECT DATEADD(DAY, |", "DATEADD", 1)]
    [InlineData("SELECT DATEADD(DAY, LEN(x|", "LEN", 0)]
    [InlineData("SELECT DATEADD(DAY, LEN(x), |", "DATEADD", 2)]
    [InlineData("SELECT CONCAT('a, (b', |", "CONCAT", 1)]
    [InlineData("SELECT COALESCE ( |", "COALESCE", 0)]
    public void The_call_at_the_caret(string text, string name, int argument)
    {
        var caret = text.IndexOf('|');
        var call = SignatureHelp.CallAt(text.Remove(caret, 1), caret);
        Assert.NotNull(call);
        Assert.Equal(name, call.Value.Name);
        Assert.Equal(argument, call.Value.Argument);
    }

    [Theory]
    [InlineData("SELECT LEN(x) |")]
    [InlineData("SELECT 'LEN(|")]
    [InlineData("SELECT x -- LEN(|")]
    [InlineData("SELECT x FROM t WHERE (|")]
    [InlineData("SELECT x /* a /* b */ LEN(|")] // the outer comment is still open
    public void No_call_at_the_caret(string text)
    {
        var caret = text.IndexOf('|');
        var call = SignatureHelp.CallAt(text.Remove(caret, 1), caret);
        Assert.True(call == null || FunctionCatalog.Find(call.Value.Name) == null);
    }

    [Fact]
    public void A_comment_in_a_comment_does_not_change_the_argument() =>
        Assert.Equal(1, SignatureHelp.CallAt("SELECT COALESCE(a, /* b, /* c */ d, */ e", 40)!.Value.Argument);

    [Fact]
    public void A_bracket_in_a_nested_comment_does_not_end_a_CTE()
    {
        var cte = DerivedTables.Find("WITH a AS (SELECT Id /* x /* y */ ) */ FROM t) SELECT 1")["a"];
        Assert.Equal(new[] { "Id" }, DerivedTables.SelectItems(cte.Body)!.Select(i => i.Name));
    }

    [Fact]
    public void A_trailing_ellipsis_parameter_repeats()
    {
        var concat = FunctionCatalog.Find("CONCAT")!;
        Assert.Equal(2, concat.ParameterAt(5));
        Assert.Equal(-1, FunctionCatalog.Find("LEN")!.ParameterAt(3));
    }

    // ───────────────────────────── CTEs and subselects ─────────────────────────────

    private const string CteScript = """
        WITH OrderIds AS (
            SELECT DISTINCT p.OrderId FROM dbo.OrderParameters AS p
        ),
        OP (Id, Kind) AS (
            SELECT oi.OrderId, ct.Value FROM OrderIds AS oi JOIN dbo.OrderParameters ct ON ct.OrderId = oi.OrderId
        ),
        Everything AS (SELECT o.*, 1 AS One FROM dbo.Orders o)
        SELECT op.Id, x.Total
        FROM OP op
        JOIN (SELECT o.Id, o.Total AS Total FROM dbo.Orders o) AS x ON x.Id = op.Id
        WHERE op.
        """;

    private static readonly Func<string, string, string, Task<List<SourceColumn>>> FakeCatalog = (_, _, table) =>
        Task.FromResult(table == "Orders"
            ? new List<SourceColumn> { new("Id", "int"), new("Total", "money") }
            : new List<SourceColumn>());

    [Fact]
    public void Ctes_and_subselects_are_found_while_the_query_is_half_typed()
    {
        var derived = DerivedTables.Find(CteScript);
        Assert.Equal(new[] { "OrderIds", "OP", "Everything", "x" }, derived.Keys);
        Assert.True(derived["OP"].IsCte);
        Assert.Equal(new[] { "Id", "Kind" }, derived["OP"].ListedColumns);
        Assert.False(derived["x"].IsCte);
    }

    [Fact]
    public async Task Cte_and_subselect_columns_resolve_through_aliases_and_stars()
    {
        var derived = DerivedTables.Find(CteScript);
        var sources = CompletionSource.Sources(CteScript, derived);
        var resolver = new ColumnResolver(derived, "Shop", FakeCatalog);

        Assert.Equal(new[] { "Id", "Kind" }, (await resolver.ColumnsAsync(sources["op"])).Select(c => c.Name));
        Assert.Equal(new[] { "OrderId" }, (await resolver.ColumnsAsync(sources["oi"])).Select(c => c.Name));
        Assert.Equal(new[] { "Id", "Total" }, (await resolver.ColumnsAsync(sources["x"])).Select(c => c.Name));
        Assert.Equal(new[] { "Id", "Total", "One" }, (await resolver.DerivedColumnsAsync(derived["Everything"])).Select(c => c.Name));
    }

    [Fact]
    public void A_cte_still_being_typed_has_no_columns_yet()
    {
        var derived = DerivedTables.Find("WITH Half AS (SELECT a, b FROM");
        Assert.True(derived.ContainsKey("Half"));
        Assert.Null(DerivedTables.SelectItems(derived["Half"].Body));
    }
}
