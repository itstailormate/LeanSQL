using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL types that the OPENJSON writer guesses from the values of a key.</summary>
public class TypeGuessTests
{
    /// <summary>The guess for the values of a JSON array.</summary>
    private static string Guess(string values)
    {
        using var doc = JsonDocument.Parse($"[{values}]");
        var list = doc.RootElement.EnumerateArray().ToList();
        return TypeGuess.For(new KeySample(new[] { "a" }, list, list.Count));
    }

    [Theory]
    [InlineData("true, false", "bit")]
    [InlineData("1, 2147483647", "int")]
    [InlineData("-5", "int")]
    [InlineData("2147483648", "bigint")]
    [InlineData("9223372036854775808", "decimal(38,0)")]
    [InlineData("12.5, 7", "decimal(18,2)")]
    [InlineData("89900.0", "decimal(18,2)")]
    [InlineData("1.234", "decimal(18,3)")]
    [InlineData("12345678901234567.89", "decimal(19,2)")]
    [InlineData("1e5", "float")]
    [InlineData("\"2026-12-22\"", "date")]
    [InlineData("\"2026-12-22\", \"2026-12-22T10:00:00\"", "datetime2")]
    [InlineData("\"2026-12-22T10:00:00.1234567\"", "datetime2")]
    [InlineData("\"2026-12-22T10:00:00Z\"", "datetimeoffset")]
    [InlineData("\"2026-12-22T10:00:00+01:00\", \"2026-12-22\"", "datetimeoffset")]
    [InlineData("\"2026-13-45\"", "nvarchar(max)")]
    [InlineData("\"Q4\"", "nvarchar(max)")]
    [InlineData("1, \"x\"", "nvarchar(max)")]
    [InlineData("true, 1", "nvarchar(max)")]
    [InlineData("", "nvarchar(max)")]
    [InlineData("[1]", "nvarchar(max) AS JSON")]
    [InlineData("{}", "nvarchar(max) AS JSON")]
    public void The_type_holds_all_values(string values, string type) => Assert.Equal(type, Guess(values));

    /// <summary>SQL Server cuts a text that is longer than its type, without an error.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5000)]
    public void A_text_has_no_limit_because_a_later_row_can_be_longer(int length) =>
        Assert.Equal("nvarchar(max)", Guess($"\"{new string('x', length)}\""));

    [Fact]
    public void The_user_can_still_choose_a_shorter_text()
    {
        string[] shorter = ["nvarchar(50)", "nvarchar(200)", "nvarchar(4000)"];
        Assert.Equal(shorter, TypeGuess.Choices("nvarchar(max)").Intersect(shorter));
    }

    [Fact]
    public void The_guess_is_the_first_choice_and_shows_one_time()
    {
        Assert.Equal("decimal(18,3)", TypeGuess.Choices("decimal(18,3)")[0]);
        Assert.Single(TypeGuess.Choices("int"), t => t == "int");
    }
}
