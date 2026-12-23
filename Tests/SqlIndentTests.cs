using LeanSQL.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>SQL in brackets moves to the right, but a text in quotes keeps its value.</summary>
public class SqlIndentTests
{
    [Theory]
    [InlineData("a\nb", "    a\n    b")]
    [InlineData("a\r\n\nb", "    a\r\n    \n    b")]
    [InlineData("x = 'a\nb'\ny", "    x = 'a\nb'\n    y")]
    [InlineData("x = 'it''s\nb'\ny", "    x = 'it''s\nb'\n    y")]
    [InlineData("[a]]\nb]\ny", "    [a]]\nb]\n    y")]
    [InlineData("\"a\nb\"\ny", "    \"a\nb\"\n    y")]
    [InlineData("x -- it's\ny", "    x -- it's\n    y")]
    [InlineData("/* it's /* a */ b' */\ny", "    /* it's /* a */ b' */\n    y")]
    [InlineData("a - b / c\ny", "    a - b / c\n    y")]
    [InlineData("'not closed\ny", "    'not closed\ny")]
    [InlineData("", "    ")]
    public void Only_a_text_keeps_its_line(string sql, string expected) => Assert.Equal(expected, SqlIndent.Of(sql));
}
