using System.IO;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>settings.json that the app cannot read: the history is off, and the file of the user stays safe. All files are in a temp folder.</summary>
public sealed class AppSettingsTests : TempFolderTests
{
    private string FilePath => PathOf("settings.json");

    private AppSettings LoadLocked()
    {
        using var other = Lock(FilePath);
        return AppSettings.Load(Folder);
    }

    [Fact]
    public void A_first_start_has_the_default_settings()
    {
        var settings = AppSettings.Load(Folder);
        Assert.Equal((true, SettingsFile.Read), (settings.KeepHistory, settings.File));
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Settings_come_back_after_a_save()
    {
        var settings = AppSettings.Load(Folder);
        settings.KeepHistory = false;
        settings.HistoryRuns = 25;
        settings.Save();
        var again = AppSettings.Load(Folder);
        Assert.Equal((false, 25, SettingsFile.Read), (again.KeepHistory, again.HistoryRuns, again.File));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")] // a crash of Windows can leave an empty file
    [InlineData("{\"Theme\":\"Purple\"}")]
    public void A_damaged_file_switches_the_history_off(string text)
    {
        File.WriteAllText(FilePath, text);
        var settings = AppSettings.Load(Folder);
        Assert.Equal((false, SettingsFile.Damaged), (settings.KeepHistory, settings.File));
        Assert.Equal(text, File.ReadAllText(FilePath + ".bad"));
    }

    [Theory]
    [InlineData(',', ',')]
    [InlineData(';', ';')]
    [InlineData('\t', '\t')]
    [InlineData('"', ',')]
    public void The_separator_of_a_csv_comes_back_after_a_save(char separator, char expected)
    {
        var settings = AppSettings.Load(Folder);
        settings.CsvSeparator = separator;
        settings.Save();
        Assert.Equal(expected, AppSettings.Load(Folder).CsvSeparator);
    }

    [Fact]
    public void After_a_damaged_file_the_settings_save_again()
    {
        File.WriteAllText(FilePath, "{");
        var settings = AppSettings.Load(Folder);
        settings.HistoryRuns = 25;
        settings.Save();
        Assert.Equal((25, SettingsFile.Read), (AppSettings.Load(Folder).HistoryRuns, AppSettings.Load(Folder).File));
    }

    [Fact]
    public void A_locked_file_switches_the_history_off()
    {
        File.WriteAllText(FilePath, "{\"KeepHistory\":true}");
        var settings = LoadLocked();
        Assert.Equal((false, SettingsFile.Locked), (settings.KeepHistory, settings.File));
    }

    [Fact]
    public void A_file_that_was_locked_is_never_replaced()
    {
        const string text = "{\"HistoryRuns\":25}";
        File.WriteAllText(FilePath, text);
        LoadLocked().Save();
        Assert.Equal(text, File.ReadAllText(FilePath));
    }
}
