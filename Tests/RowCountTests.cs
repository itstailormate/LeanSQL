using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

public class RowCountTests
{
    [Theory]
    [InlineData(0, "0 rows")]
    [InlineData(1, "1 row")]
    [InlineData(2, "2 rows")]
    public void One_row_is_not_rows(long count, string text) => Assert.Equal(text, ResultText.RowCount(count));
}
