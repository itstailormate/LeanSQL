using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.History;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The app shows numbers in the format of Windows. In these tests, that is the German format: 1.234,5.</summary>
public class NumberFormatTests
{
    /// <summary>All other tests expect 1,234.5. Thus, they do not depend on the settings of the PC.</summary>
    [ModuleInitializer]
    internal static void SetFormatOfTheTests() => CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public NumberFormatTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE"); // for this test only

    [Fact]
    public void The_Performance_Analyzer_uses_the_format_of_Windows()
    {
        Assert.Equal("18.204", PlanFormat.Rows(18_204));
        Assert.Equal("1,6 M", PlanFormat.Rows(1_604_388));
        Assert.Equal("1,5 KB", PlanFormat.Bytes(1536));
        Assert.Equal("18.204", PlanFormat.Number(18_204));
        Assert.Equal("1,2 s", PlanFormat.Ms(1_200));
        Assert.Equal("0,003", PlanFormat.Cost(0.0032831));
    }

    [Fact]
    public void Times_use_the_format_of_Windows()
    {
        Assert.Equal("0:01,2", PlanFormat.Time(TimeSpan.FromSeconds(1.2)));
        Assert.Equal("00:00:01,200", PlanFormat.Clock(TimeSpan.FromSeconds(1.2)));
        Assert.Equal("0,8 s", HistoryRow.DurationText(TimeSpan.FromSeconds(0.84)));
    }

    [Fact]
    public void The_clock_of_a_run_keeps_its_hours() => Assert.Equal("25:00:00,000", PlanFormat.Clock(TimeSpan.FromHours(25)));

    [Fact]
    public void A_text_of_the_app_has_no_number_with_a_fixed_format()
    {
        var found = Sources("Views", "Services", "Builder").SelectMany(f => File.ReadLines(f)
            .Where(l => !l.TrimStart().StartsWith("//") && Regex.IsMatch(l, @"""[^""]*\d,\d{3}\b[^""]*"""))
            .Select(l => Path.GetFileName(f) + ": " + l.Trim()));
        Assert.Empty(found);
    }

    /// <summary>WPF formats the value of a binding as US English, if the binding does not have a culture.</summary>
    [Fact]
    public void Each_binding_with_a_number_format_has_the_culture_of_Windows()
    {
        var bindings = Sources("Views").SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{Binding [^""]*StringFormat=[^""]*""|new Binding\([^)]*\) \{[^\n]*StringFormat[^\n]*")
            .Select(m => Path.GetFileName(f) + ": " + m.Value)).Where(b => !b.Contains("'• {0}'")).ToList(); // a text, not a number
        Assert.NotEmpty(bindings);
        Assert.All(bindings, b => Assert.Contains("ConverterCulture", b));
    }

    private static IEnumerable<string> Sources(params string[] folders) => folders
        .SelectMany(f => Directory.EnumerateFiles(Path.Combine(DocumentationTests.Repository(), f), "*.*", SearchOption.AllDirectories))
        .Where(f => f.EndsWith(".xaml") || f.EndsWith(".cs"));
}
