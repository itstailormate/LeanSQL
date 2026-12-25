using System.IO;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The start option --test-data: a test never reads or changes the real data of the user.</summary>
public class DataLocationTests
{
    private static readonly string Real =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeanSQL");

    [Fact]
    public void A_normal_start_uses_the_folder_of_the_user()
    {
        var normal = DataLocation.From(Array.Empty<string>());
        Assert.Equal((Real, "LeanSQL:"), (normal.Folder, normal.PasswordPrefix));
    }

    [Fact]
    public void Other_arguments_change_nothing() =>
        Assert.Equal(DataLocation.From(Array.Empty<string>()), DataLocation.From(new[] { @"C:\Temp\orders.sql" }));

    [Fact]
    public void Test_data_has_its_own_folder_and_passwords()
    {
        var test = DataLocation.From(new[] { "--test-data", @"C:\Temp\LeanSQL test" });
        Assert.Equal((@"C:\Temp\LeanSQL test", @"C:\Temp\LeanSQL test"), (test.Folder, test.DocumentationFolder));
        Assert.False(test.PasswordPrefix.StartsWith("LeanSQL:", StringComparison.Ordinal)); // the real app lists and deletes all of these
    }

    [Theory]
    [InlineData("--test-data")]
    [InlineData("--test-data", "")]
    [InlineData("--test-data", "relative")]
    public void A_wrong_folder_never_falls_back_to_the_real_data(params string[] args) =>
        Assert.Throws<ArgumentException>(() => DataLocation.From(args));
}
