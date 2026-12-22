using System.Globalization;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The reader that a result column gets from its .NET type.</summary>
public class ValueFormatTests
{
    [Fact]
    public void CommonTypes_GetATypedReader() => Assert.NotNull(ValueFormat.TypedReader(typeof(int)));

    [Fact]
    public void NoType_GetsTheGeneralReader()
    {
        // geography / hierarchyid: without Microsoft.SqlServer.Types, SqlClient cannot name a .NET type and gives null.
        // Before, the app used this value as a dictionary key, and the full run failed (ArgumentNullException 'key').
        Assert.Null(ValueFormat.TypedReader(null));
    }

    [Fact]
    public void UnknownType_GetsTheGeneralReader() => Assert.Null(ValueFormat.TypedReader(typeof(Uri)));

    // The texts of SSMS for the same moment.
    [Theory]
    [InlineData("date", 0, "2026-12-22")]
    [InlineData("smalldatetime", 0, "2026-12-22 09:05:07")]
    [InlineData("datetime", 3, "2026-12-22 09:05:07.123")]
    [InlineData("datetime2", 7, "2026-12-22 09:05:07.1234567")]
    [InlineData("datetime2", 3, "2026-12-22 09:05:07.123")]
    [InlineData("datetime2", 0, "2026-12-22 09:05:07")]
    [InlineData("DateTime2", 1, "2026-12-22 09:05:07.1")]
    public void Dates_show_what_their_type_holds(string type, int scale, string text) =>
        Assert.Equal(text, Moment.ToString(ValueFormat.DatePattern(type, scale), CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(7, "2026-12-22 09:05:07.1234567 +01:00")]
    [InlineData(0, "2026-12-22 09:05:07 +01:00")]
    public void An_offset_stays(int scale, string text) => Assert.Equal(text,
        new DateTimeOffset(Moment, TimeSpan.FromHours(1)).ToString(ValueFormat.DatePattern("datetimeoffset", scale), CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(7, "09:05:07.1234567")]
    [InlineData(2, "09:05:07.12")]
    [InlineData(0, "09:05:07")]
    public void A_time_has_the_decimals_of_its_column(int scale, string text) =>
        Assert.Equal(text, Moment.TimeOfDay.ToString(ValueFormat.DatePattern("time", scale), CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("int")]
    [InlineData("sql_variant")]
    public void Other_types_have_no_date_pattern(string type) => Assert.Null(ValueFormat.DatePattern(type, 7));

    private static readonly DateTime Moment = new DateTime(2026, 12, 22, 9, 5, 7).AddTicks(1234567);
}
