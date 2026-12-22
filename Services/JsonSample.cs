namespace LeanSQL.Services;

/// <summary>The values of a JSON column that the OPENJSON writer reads its keys from. Use it only on the UI thread.</summary>
public static class JsonSample
{
    public const int MaxRows = 200;

    /// <summary>The limit for all values together. Thus, a column with very long values does not fill the memory.</summary>
    public const long MaxChars = 20_000_000;

    /// <summary>
    /// The full values of the clicked row and then of the first rows. It is a copy: a new run can remove the result.
    /// </summary>
    public static IReadOnlyList<string?> Take(ResultSet rs, int column, int clickedRow, long maxChars = MaxChars)
    {
        var texts = new List<string?>();
        long chars = 0;
        foreach (var row in Enumerable.Range(0, rs.Rows.Count).Where(i => i != clickedRow).Prepend(clickedRow).Take(MaxRows))
        {
            var text = rs.FullValue(row, column);
            chars += text?.Length ?? 0;
            if (texts.Count > 0 && chars > maxChars) break; // the clicked row is always in the sample
            texts.Add(text);
        }
        return texts;
    }
}
