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
/// Owns the look of the app. A theme is two resource dictionaries (Windows' Fluent theme and
/// LeanSQL's palette in Themes/&lt;Kind&gt;.xaml) plus things that can't follow DynamicResource:
/// the title bar and the editor's syntax colours. Everything else updates on its own.
/// </summary>
public static class Theme
{
    // Index of each dictionary in App.xaml's MergedDictionaries.
    private const int FluentSlot = 0;
    private const int PaletteSlot = 1;

    private static readonly string[] SyntaxColorNames = { "Comment", "String", "Keyword", "Function", "Type", "Number", "Variable" };

    // Parsed dictionaries and highlighting per theme: parsing Fluent's XAML is the slow part of a switch.
    private static readonly Dictionary<ThemeKind, (ResourceDictionary Fluent, ResourceDictionary Palette)> Dictionaries = new();
    private static readonly Dictionary<ThemeKind, IHighlightingDefinition?> Highlightings = new();

    public static ThemeKind Current { get; private set; } = ThemeKind.Dark;

    /// <summary>T-SQL highlighting in the current theme's colours.</summary>
    public static IHighlightingDefinition? SqlHighlighting { get; private set; }

    /// <summary>Raised after a theme switch, for the few things that hold colours directly.</summary>
    public static event EventHandler? Changed;

    public static void Apply(ThemeKind kind)
    {
        var (fluent, palette) = DictionariesFor(kind);
        var merged = Application.Current.Resources.MergedDictionaries;
        merged[FluentSlot] = fluent;
        merged[PaletteSlot] = palette;

        Current = kind;
        if (!Highlightings.TryGetValue(kind, out var highlighting))
            Highlightings[kind] = highlighting = BuildSqlHighlighting(); // reads the palette just merged
        SqlHighlighting = highlighting;
        foreach (Window window in Application.Current.Windows)
            TitleBar.SetDark(window, kind == ThemeKind.Dark);

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Gives a window the title bar of the current theme.</summary>
    public static void Attach(Window window)
    {
        TitleBar.SetDark(window, Current == ThemeKind.Dark); // no-op until the window has a handle
        window.SourceInitialized += (_, _) => TitleBar.SetDark(window, Current == ThemeKind.Dark);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Parses a theme ahead of time (call when idle) so switching to it later is quick.</summary>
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
