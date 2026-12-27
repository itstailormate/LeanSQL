using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <summary>Parses the JSON of a cell. All code that reads JSON from the data uses this.</summary>
internal static partial class CellJson
{
    /// <summary>
    /// JavaScript writes half an emoji (from a text that was cut) as an escape: \ud83d. SQL Server accepts it, but .NET cannot read such a
    /// text later. Thus, this puts the escape of the unknown character there. It has the same length: the place of an error stays correct.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static JsonDocument Parse(string text, JsonDocumentOptions options = default)
    {
        if (text.Contains(@"\ud", StringComparison.OrdinalIgnoreCase))
            text = Escape().Replace(text, m => m.Groups["half"].Success ? @"\ufffd" : m.Value);
        return JsonDocument.Parse(text, options);
    }

    /// <summary>One escape. A full emoji is two escapes, and an escaped backslash can stand before the letter u.</summary>
    [GeneratedRegex(@"\\(?:u[Dd][89ABab][0-9A-Fa-f]{2}\\u[Dd][C-Fc-f][0-9A-Fa-f]{2}|(?<half>u[Dd][89A-Fa-f][0-9A-Fa-f]{2})|.)")]
    private static partial Regex Escape();
}
