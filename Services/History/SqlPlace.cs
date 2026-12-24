namespace LeanSQL.Services.History;

/// <summary>Finds the SQL of a run in the text of its tab. Pure.</summary>
public static class SqlPlace
{
    /// <summary>
    /// The position of the first <paramref name="sql"/> in <paramref name="text"/>. Null if the text does not have it now. The two ends must
    /// not cut a word: "SELECT 1" is not in "SELECT 10".
    /// </summary>
    public static int? Find(string text, string sql)
    {
        if (sql.Length == 0) return null;
        for (var at = text.IndexOf(sql, StringComparison.Ordinal); at >= 0; at = text.IndexOf(sql, at + 1, StringComparison.Ordinal))
            if (!CutsWord(text, at) && !CutsWord(text, at + sql.Length)) return at;
        return null;
    }

    private static bool CutsWord(string text, int at) => at > 0 && at < text.Length && IsWord(text[at - 1]) && IsWord(text[at]);
    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';
}
