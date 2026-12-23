namespace LeanSQL.Builder;

/// <summary>The rules for names in SQL: aliases, columns, CTEs, variables and databases. Pure.</summary>
internal static class NameText
{
    /// <summary>True if SQL Server reads the two names as one. Upper case and lower case are the same.</summary>
    public static bool IsSameName(this string? name, string? other) => string.Equals(name, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>The name, or the name with the first number that makes it free.</summary>
    public static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (var n = 2; ; n++)
            if (!isTaken($"{name}{n}")) return $"{name}{n}";
    }
}
