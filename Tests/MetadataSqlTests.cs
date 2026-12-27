using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL text that LeanSQL writes for a table: its quoted name and "Select top 1000 rows".</summary>
public class MetadataSqlTests
{
    [Fact]
    public void TwoPartName_Quoted() =>
        Assert.Equal("[sales].[Invoice Line]", Metadata.TwoPartName("sales", "Invoice Line"));

    [Fact]
    public void SelectTop_AllColumns() =>
        Assert.Equal("SELECT TOP (1000) *\nFROM [dbo].[Result];\n", Metadata.SelectTop("dbo", "Result"));

    [Fact]
    public void SelectTop_PickedColumns_Quoted() =>
        Assert.Equal("SELECT TOP (1000) [ResultId], [Order Date]\nFROM [dbo].[Odd]]Name];\n",
            Metadata.SelectTop("dbo", "Odd]Name", new[] { "ResultId", "Order Date" }));

    [Fact]
    public void SelectTop_NoPickedColumns_IsAllColumns() =>
        Assert.Equal(Metadata.SelectTop("dbo", "Result"), Metadata.SelectTop("dbo", "Result", Array.Empty<string>()));
}
