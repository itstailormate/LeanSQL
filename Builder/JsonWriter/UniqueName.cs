namespace LeanSQL.Builder.JsonWriter;

/// <summary>Column names that are different from each other. Upper and lower case count as the same. Pure.</summary>
internal static class UniqueName
{
    private const int MaxLength = 128; // the limit of SQL Server for a name

    /// <summary>
    /// Adds a name to <paramref name="taken"/> and returns it. If the name is not free, the method puts
    /// <paramref name="prefix"/> in front of it, and then a number after it.
    /// </summary>
    public static string Take(string name, string prefix, HashSet<string> taken)
    {
        name = Cut(name, MaxLength);
        if (taken.Add(name)) return name;
        var longer = Cut(prefix + name, MaxLength);
        if (taken.Add(longer)) return longer;
        for (var n = 2; ; n++)
        {
            var number = n.ToString();
            var numbered = Cut(longer, MaxLength - number.Length) + number;
            if (taken.Add(numbered)) return numbered;
        }
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}
