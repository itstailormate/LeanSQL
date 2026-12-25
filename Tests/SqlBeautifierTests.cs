using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

public class SqlBeautifierTests
{
    private static string Lines(params string[] lines) => string.Join("\n", lines);

    [Fact]
    public void Clauses_lists_and_conditions()
    {
        Assert.Equal(Lines(
                "SELECT a,",
                "    b",
                "FROM t",
                "WHERE x = 1",
                "    AND y BETWEEN 1 AND 2"),
            SqlBeautifier.Format("select a,b from t where x=1 and y between 1 and 2"));
    }

    [Fact]
    public void Joins_subselects_case_and_comments()
    {
        const string sql = """
            select a.id, case when a.total >= 100 then 'Big' else 'Small' end as size, count(*) n
            from act a inner join dbo.customers c on c.id = a.id and c.active = 1 left join (select x.id from x where x.y <> 2) sub on sub.id=a.id
            -- keep me
            where a.id in (1,2,3) order by size desc offset 0 rows fetch next 5 rows only
            """;
        Assert.Equal(Lines(
                "SELECT a.id,",
                "    CASE",
                "        WHEN a.total >= 100 THEN 'Big'",
                "        ELSE 'Small'",
                "    END AS size,",
                "    COUNT(*) n",
                "FROM act a",
                "INNER JOIN dbo.customers c",
                "    ON c.id = a.id",
                "    AND c.active = 1",
                "LEFT JOIN (",
                "    SELECT x.id",
                "    FROM x",
                "    WHERE x.y <> 2",
                ") sub",
                "    ON sub.id = a.id",
                "    -- keep me",
                "WHERE a.id IN (1, 2, 3)",
                "ORDER BY size DESC",
                "OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY"),
            SqlBeautifier.Format(sql));
    }

    [Fact]
    public void Names_strings_and_signs_are_kept()
    {
        Assert.Equal(Lines(
                "SELECT o.Next,",
                "    'select from' AS [From]",
                "FROM dbo.Orders o",
                "WHERE CONVERT(int, o.Qty) >= -5"),
            SqlBeautifier.Format("select o.Next, 'select from' as [From] from dbo.Orders o where convert(int, o.Qty) >= -5"));
    }

    [Fact]
    public void Continuation_lines_keep_the_selection_indent()
    {
        Assert.Equal("SELECT a\n        FROM t", SqlBeautifier.Format("select a from t", baseIndent: "        "));
    }

    [Fact]
    public void Unreadable_sql_is_reported() =>
        Assert.Throws<FormatException>(() => SqlBeautifier.Format("select 'unterminated"));

    [Fact]
    public void The_text_after_a_selection_does_not_move_into_a_comment()
    {
        const string selected = "    DELETE FROM dbo.Samples -- old ones\r\n    ";
        Assert.EndsWith("FROM dbo.Samples -- old ones\r\n    WHERE Id = 5", SqlBeautifier.Format(selected, "    ") + "WHERE Id = 5");
    }

    [Theory]
    [InlineData("\r\n  ", "")]
    [InlineData("", "\r\n\r\n")]
    [InlineData(" ", " ")]
    public void The_white_space_at_the_ends_of_a_selection_stays(string start, string end)
    {
        Assert.Equal($"{start}SELECT 1{end}", SqlBeautifier.Format($"{start}select 1{end}"));
    }

    [Theory]
    [InlineData("  \r\n\t")]
    [InlineData("")]
    public void Only_white_space_does_not_change(string text) => Assert.Equal(text, SqlBeautifier.Format(text));

    [Fact]
    public void The_number_of_a_GO_stays_on_its_line()
    {
        Assert.Equal(Lines("SELECT 1", "GO 5", "SELECT 2", "GO", "SELECT 3"),
            SqlBeautifier.Format("select 1\nGO 5\nselect 2\ngo\nselect 3"));
    }
}
