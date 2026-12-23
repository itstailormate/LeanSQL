namespace LeanSQL.Builder;

/// <summary>A variable that the user can select. The type is empty if the app does not know it (setup SQL).</summary>
public sealed record VariableChoice(string Name, string Type);

/// <summary>The list for the @ that the user types.</summary>
/// <param name="Start">The position of the @. The selected name replaces the text from here to the caret.</param>
public sealed record VariableMatch(int Start, IReadOnlyList<VariableChoice> Choices);

/// <summary>Finds the variables that agree with the text before the caret. Pure.</summary>
public static class VariableChoices
{
    /// <summary>The variables of a query. For the value of a variable, only those above it.</summary>
    public static IReadOnlyList<VariableChoice> Of(VariableList list, QueryVariable? before = null)
    {
        var rows = before == null ? list.Items : list.Items.TakeWhile(v => v != before);
        return VariableText.NamesIn(list.Setup).Select(name => new VariableChoice(name, ""))
            .Concat(rows.Select(v => new VariableChoice(v.Name, v.Type))).ToList();
    }

    /// <summary>
    /// The variables that start with the word at the caret, those of a similar type first. Null if there is no such word, or if
    /// the word is already the only name.
    /// </summary>
    /// <param name="isSql">True for a box with SQL. In a value box, a variable must be the full value, or a full part of a list.</param>
    /// <param name="type">The type of the column that the value goes with, or "".</param>
    public static VariableMatch? For(IReadOnlyList<VariableChoice> variables, string text, int caret, bool isSql, string type)
    {
        if (caret < text.Length && IsNamePart(text[caret])) return null; // the caret is in a word
        var start = caret;
        while (start > 0 && IsNamePart(text[start - 1]) && text[start - 1] != '@') start--;
        if (start == 0 || text[start - 1] != '@') return null;
        start--;

        var before = text[..start];
        if (before.Length > 0 && IsNamePart(before[^1])) return null; // a@b, @@ROWCOUNT
        if (before.Count(c => c == '\'') % 2 == 1) return null; // in quotes
        if (!isSql && !StartsValue(before)) return null;

        var typed = text[start..caret];
        var found = variables.Where(v => v.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.Name.Length == typed.Length)
            .ThenByDescending(v => type.Length > 0 && Family(v.Type) == Family(type)).ToList();
        return found.Count == 0 || (found.Count == 1 && found[0].Name.Length == typed.Length) ? null : new VariableMatch(start, found);
    }

    /// <summary>True if a value starts here: at the start of the box, after a comma, or in "=expr".</summary>
    private static bool StartsValue(string before)
    {
        var trimmed = before.Trim();
        return trimmed.Length == 0 || trimmed[^1] == ',' || trimmed[0] == '=' || (TypedValue.SplitList(before) is [.., var last] && last[0] == '=');
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    private static string Family(string type)
    {
        var name = type.Split('(')[0].Trim().ToLowerInvariant();
        return TypedValue.IsNumericType(type) ? "number"
            : name.Contains("char") || name.Contains("text") ? "text"
            : name.Contains("date") || name == "time" ? "date"
            : name;
    }
}
