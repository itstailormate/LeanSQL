using System.Text.Json;
using LeanSQL.Services;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// The JSON of the sampled rows. <see cref="Count"/> is the number of rows, also those without JSON.
/// <see cref="HasBadJson"/> is true if a text is not JSON for SQL Server.
/// </summary>
internal sealed record JsonRows(IReadOnlyList<JsonElement> Roots, bool HasBadJson, int Count)
{
    public static JsonRows Read(IReadOnlyList<string?> texts)
    {
        var roots = texts.OfType<string>().Select(Parse).ToList();
        return new JsonRows(roots.OfType<JsonElement>().ToList(), roots.Contains(null), texts.Count);
    }

    /// <summary>The value at the end of the keys. Null if there is no such value.</summary>
    public static JsonElement? At(JsonElement element, IReadOnlyList<string> members)
    {
        foreach (var member in members)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(member, out element)) return null;
        return element;
    }

    /// <summary>
    /// The root of a JSON text. Null if OPENJSON does not accept the text. The parse is strict, the same as in SQL Server.
    /// The method does not dispose the document, because the samples use it. The garbage collector releases it later.
    /// </summary>
    private static JsonElement? Parse(string text)
    {
        try
        {
            var root = CellJson.Parse(text).RootElement;
            return root.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? root : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
