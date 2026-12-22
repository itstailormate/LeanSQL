using System.Text.Json;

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
            var document = JsonDocument.Parse(text);
            forSqlServer = true;
            return document;
        }
        catch (JsonException)
        {
            forSqlServer = false;
            return JsonDocument.Parse(text, Tolerant);
        }
    }
}
