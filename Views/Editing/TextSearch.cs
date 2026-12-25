namespace LeanSQL.Views.Editing;

/// <summary>Finds a text in a script, or in a part of it. Pure.</summary>
public static class TextSearch
{
    /// <summary>
    /// The start of each match that is fully between <paramref name="start"/> and <paramref name="end"/>. Matches do not overlap.
    /// </summary>
    public static List<int> Find(string text, string term, bool matchCase, int start, int end)
    {
        var found = new List<int>();
        if (term.Length == 0) return found;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var at = Next(start); at >= 0; at = Next(at + term.Length)) found.Add(at);
        return found;

        int Next(int from) => from < end ? text.IndexOf(term, from, end - from, comparison) : -1;
    }
}
