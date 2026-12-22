using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using LeanSQL.Native;

namespace LeanSQL.Services;

public enum ThemeKind { Dark, Light }

/// <summary>
/// Controls the look of the app. A theme is two resource dictionaries (the Windows Fluent theme and
/// the LeanSQL palette in Themes/&lt;Kind&gt;.xaml). It also includes items that cannot use DynamicResource:
/// the title bar and the syntax colours of the editor. All other items update automatically.
/// </summary>
public static class Theme
{
    // The index of each dictionary in the MergedDictionaries of App.xaml.
    private const int FluentSlot = 0;
    private const int PaletteSlot = 1;

    private static readonly string[] SyntaxColorNames = { "Comment", "String", "Keyword", "Function", "Type", "Number", "Variable" };

    // The parsed dictionaries and highlighting for each theme. The parse of the Fluent XAML is the slow part of a theme change.
    private static readonly Dictionary<ThemeKind, (ResourceDictionary Fluent, ResourceDictionary Palette)> Dictionaries = new();
    private static readonly Dictionary<ThemeKind, IHighlightingDefinition?> Highlightings = new();

    public static ThemeKind Current { get; private set; } = ThemeKind.Dark;

    /// <summary>T-SQL highlighting in the colours of the current theme.</summary>
    public static IHighlightingDefinition? SqlHighlighting { get; private set; }

    /// <summary>Occurs after a theme change, for the few items that keep colours directly.</summary>
    public static event EventHandler? Changed;

    public static void Apply(ThemeKind kind)
    {
        var (fluent, palette) = DictionariesFor(kind);
        var merged = Application.Current.Resources.MergedDictionaries;
        merged[FluentSlot] = fluent;
        merged[PaletteSlot] = palette;

        Current = kind;
        if (!Highlightings.TryGetValue(kind, out var highlighting))
            Highlightings[kind] = highlighting = BuildSqlHighlighting(); // reads the palette that was merged now
        SqlHighlighting = highlighting;
        foreach (Window window in Application.Current.Windows)
            TitleBar.SetDark(window, kind == ThemeKind.Dark);

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Gives a window the title bar of the current theme.</summary>
    public static void Attach(Window window)
    {
        TitleBar.SetDark(window, Current == ThemeKind.Dark); // does nothing until the window has a handle
        window.SourceInitialized += (_, _) => TitleBar.SetDark(window, Current == ThemeKind.Dark);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Parses a theme before it is necessary (call this when the app is idle). Thus, a change to this theme is fast.</summary>
    public static void Preload(ThemeKind kind) => DictionariesFor(kind);

    private static (ResourceDictionary Fluent, ResourceDictionary Palette) DictionariesFor(ThemeKind kind)
    {
        if (!Dictionaries.TryGetValue(kind, out var pair))
            Dictionaries[kind] = pair = (
                Load($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{kind}.xaml"),
                Load($"pack://application:,,,/LeanSQL;component/Themes/{kind}.xaml"));
        return pair;
    }

    private static ResourceDictionary Load(string uri) => new() { Source = new Uri(uri, UriKind.Absolute) };

    private static IHighlightingDefinition? BuildSqlHighlighting()
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("LeanSQL.Resources.TSQL.xshd");
        if (stream == null) return null;

        var xshd = new StreamReader(stream).ReadToEnd();
        foreach (var name in SyntaxColorNames)
        {
            var color = ((SolidColorBrush)Brush("Syntax." + name)).Color;
            xshd = xshd.Replace("$" + name + "\"", $"#{color.R:X2}{color.G:X2}{color.B:X2}\"");
        }

        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
