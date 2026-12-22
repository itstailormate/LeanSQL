using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeanSQL.Builder.OpenJson;

/// <summary>The SQL type of a key, from its values. The user can change it. Pure.</summary>
public static partial class TypeGuess
{
    public const string Json = "nvarchar(max) AS JSON";

    /// <summary>A field that JSON_QUERY reads: a nested list or an empty object.</summary>
    public const string Fragment = "nvarchar(max), as JSON";

    /// <summary>The type that JSON_VALUE returns.</summary>
    public const string JsonValueText = "nvarchar(4000)";

    private static readonly int[] TextSizes = { 50, 100, 200, 500, 1000, 2000, 4000 };

    private static readonly string[] Common =
    {
        "bit", "int", "bigint", "decimal(18,2)", "float", "date", "datetime2", "datetimeoffset",
        "nvarchar(50)", "nvarchar(200)", "nvarchar(4000)", "nvarchar(max)", Json
    };

    /// <summary>The types that the user can select: the guess first, then the usual types.</summary>
    public static IReadOnlyList<string> Choices(string guess) => Common.Prepend(guess).Distinct().ToList();

    /// <summary>The types for a field that JSON_VALUE or JSON_QUERY reads. JSON_VALUE cannot return a longer text.</summary>
    public static IReadOnlyList<string> FieldChoices(string guess) =>
        guess == Fragment ? new[] { Fragment } : Choices(guess).Where(t => t != Json && t != "nvarchar(max)").ToList();

    /// <summary>
    /// The type of a field that JSON_VALUE or JSON_QUERY reads. A text keeps its full length, because a CAST to a shorter
    /// type cuts the text and gives no error.
    /// </summary>
    public static string ForField(KeySample key)
    {
        if (key.IsJson) return Fragment;
        var type = For(key);
        return type.StartsWith("nvarchar", StringComparison.Ordinal) ? JsonValueText : type;
    }

    public static string For(KeySample key)
    {
        if (key.IsJson) return Json;
        var values = key.Values;
        if (values.Count == 0) return "nvarchar(200)";
        if (values.All(v => v.ValueKind is JsonValueKind.True or JsonValueKind.False)) return "bit";
        if (values.All(v => v.ValueKind == JsonValueKind.Number)) return Number(values.Select(v => v.GetRawText()).ToList());
        if (values.All(v => v.ValueKind == JsonValueKind.String) && Date(values.Select(v => v.GetString()!).ToList()) is { } date) return date;
        return Text(values.Max(v => v.ValueKind == JsonValueKind.String ? v.GetString()!.Length : v.GetRawText().Length));
    }

    private static string Number(IReadOnlyList<string> numbers)
    {
        if (numbers.Any(n => n.Contains('e', StringComparison.OrdinalIgnoreCase))) return "float";
        var digits = numbers.Max(n => n.TrimStart('-').Split('.')[0].Length);
        // At least two decimals: later rows can have more than the sample, and an amount such as 89900.0 usually has two.
        var scale = numbers.Max(n => n.IndexOf('.') is var dot && dot >= 0 ? Math.Max(2, n.Length - dot - 1) : 0);
        if (digits + scale > 38) return "float";
        if (scale > 0) return $"decimal({Math.Max(18, digits + scale)},{scale})";
        if (numbers.All(n => int.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))) return "int";
        return numbers.All(n => long.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) ? "bigint" : "decimal(38,0)";
    }

    /// <summary>The date type that can hold all the texts. Null if a text is not an ISO date that exists.</summary>
    private static string? Date(IReadOnlyList<string> texts)
    {
        var matches = texts.Select(t => IsoDate().Match(t)).ToList();
        if (matches.Any(m => !m.Success)) return null;
        if (texts.Any(t => !DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))) return null;
        if (matches.Any(m => m.Groups["zone"].Success)) return "datetimeoffset";
        return matches.Any(m => m.Groups["time"].Success) ? "datetime2" : "date";
    }

    /// <summary>Two times the longest value, because later rows can have longer values.</summary>
    private static string Text(int longest)
    {
        var size = TextSizes.FirstOrDefault(s => s >= longest * 2);
        return size == 0 ? "nvarchar(max)" : $"nvarchar({size})";
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}(?<time>[T ][0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(?<zone>Z|[+-][0-9]{2}:[0-9]{2})?)?\z")]
    private static partial Regex IsoDate();
}
