using System.Text;
using System.Text.Json;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>Reads the JSON text of a cell for the viewer.</summary>
internal static class JsonText
{
    private static readonly JsonDocumentOptions Tolerant = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// The viewer also shows JSON with comments or a trailing comma. SQL Server does not accept such a text. Then
    /// <paramref name="forSqlServer"/> is false. If the text is not JSON, the method throws a <see cref="JsonException"/>.
    /// </summary>
    public static JsonDocument Parse(string text, out bool forSqlServer)
    {
        try
        {
            var document = CellJson.Parse(text);
            forSqlServer = true;
            return document;
        }
        catch (JsonException)
        {
            forSqlServer = false;
            return CellJson.Parse(text, Tolerant);
        }
    }

    /// <summary>
    /// The place where the parse of <paramref name="text"/> stopped: the line and the position in it (from 1), and the offset in the text.
    /// </summary>
    public static (int Line, int Column, int Offset) PlaceOf(string text, JsonException error)
    {
        var line = (int)(error.LineNumber ?? 0);
        var start = 0;
        for (var i = 0; i < line; i++) start = text.IndexOf('\n', start) + 1;

        // The parser counts bytes of UTF-8. An accented letter has two.
        var end = start;
        for (var bytes = error.BytePositionInLine ?? 0; bytes > 0 && end < text.Length;)
        {
            Rune.DecodeFromUtf16(text.AsSpan(end), out var rune, out var chars);
            bytes -= rune.Utf8SequenceLength;
            end += chars;
        }
        return (line + 1, end - start + 1, end);
    }
}
