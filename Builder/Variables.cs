using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>A variable of the query: one DECLARE. Its value replaces a SET.</summary>
public sealed class QueryVariable
{
    /// <summary>The name, with the @.</summary>
    public string Name { get; set; } = "";
    public string Type { get; set; } = "nvarchar(100)";

    /// <summary>Typed the same as a filter value ("=expr" is SQL). If this is empty, the variable gets no value.</summary>
    public string Value { get; set; } = "";

    /// <summary>
    /// True for a number, a date or a GUID. A literal of these types never contains a bracket or an @. Thus, a value such as
    /// DATEADD(DAY, 1, @x) can only be SQL, also without the "=".
    /// </summary>
    public bool HasPlainType => TypedValue.IsNumericType(Type) || Type.Contains("date", StringComparison.OrdinalIgnoreCase) ||
                                Type.Split('(')[0].Trim().ToLowerInvariant() is "time" or "uniqueidentifier";

    /// <summary>True if the value is SQL, not a literal.</summary>
    public bool HoldsSql => Value.TrimStart() is ['=', ..] ||
                            (HasPlainType && Value.TrimStart() is not ['\'', ..] && Value.AsSpan().ContainsAny('(', '@'));

    /// <summary>The value with the "=" that marks SQL.</summary>
    internal string MarkedValue => HoldsSql && Value.TrimStart()[0] != '=' ? "=" + Value.Trim() : Value;

    /// <summary>The imported SQL used the variable but did not declare it. Thus, the type is a guess.</summary>
    public bool IsUndeclared { get; set; }
}

/// <summary>
/// The variables of a query. The SQL declares them before the query, in this sequence, because a value can use only the
/// variables above it.
/// </summary>
public sealed class VariableList
{
    public List<QueryVariable> Items { get; } = new();

    /// <summary>
    /// DECLARE and SET statements that the import kept as written, because rows cannot show them. They come before the rows.
    /// </summary>
    public string Setup { get; set; } = "";

    /// <summary>All names. Upper case and lower case are the same.</summary>
    public IReadOnlySet<string> Names => NamesIn(Items);

    /// <summary>The names that the value of <paramref name="variable"/> can use: those of the setup SQL, and of the rows above it.</summary>
    public IReadOnlySet<string> NamesAbove(QueryVariable variable) => NamesIn(Items.TakeWhile(v => v != variable));

    private HashSet<string> NamesIn(IEnumerable<QueryVariable> rows) =>
        VariableText.NamesIn(Setup).Concat(rows.Select(v => v.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The statements that go before the query. Empty if there are no variables.</summary>
    public string Text()
    {
        var statements = Items.Select(Declaration);
        if (Setup.Trim().Length > 0) statements = statements.Prepend(Closed(Setup.Trim()));
        return string.Join("\n", statements);
    }

    private string Declaration(QueryVariable v)
    {
        var value = v.Value.Trim().Length == 0 ? "" : " = " + TypedValue.ForColumn(v.MarkedValue, v.Type, variables: NamesAbove(v));
        return $"DECLARE {v.Name} {v.Type.Trim()}{value};";
    }

    /// <summary>A WITH needs a semicolon before it. The semicolon goes on a new line if the last line can end with a comment.</summary>
    private static string Closed(string sql) =>
        sql.EndsWith(';') ? sql : sql[(sql.LastIndexOf('\n') + 1)..].Contains("--") ? sql + "\n;" : sql + ";";
}

/// <summary>The rules for the rows of the variables. Pure.</summary>
public static partial class VariableRules
{
    private const int MaxNameLength = 128;

    [GeneratedRegex(@"^@[\p{L}_#][\p{L}\p{N}_@#$]*\z")]
    private static partial Regex ValidName();

    /// <summary>These types keep one character in a DECLARE if they have no length, and SQL Server gives no error.</summary>
    private static readonly HashSet<string> NeedLength = new(StringComparer.OrdinalIgnoreCase)
        { "nvarchar", "varchar", "nchar", "char", "varbinary", "binary" };

    /// <summary>The typed name with the @. Null if SQL Server does not accept it.</summary>
    public static string? CleanName(string typed)
    {
        var name = typed.Trim();
        if (!name.StartsWith('@')) name = "@" + name;
        return name.Length <= MaxNameLength && ValidName().IsMatch(name) ? name : null;
    }

    /// <summary>"@Variable1", or the next number that is free.</summary>
    public static string NewName(VariableList list)
    {
        var names = list.Names;
        for (var n = 1; ; n++)
            if (!names.Contains($"@Variable{n}")) return $"@Variable{n}";
    }

    /// <summary>What is wrong with a row, in words for the user. Null if there is nothing wrong.</summary>
    public static string? Problem(VariableList list, QueryVariable v)
    {
        var type = v.Type.Trim();
        if (type.Length == 0) return "Pick or type a type.";
        if (list.Items.Any(o => o != v && Same(o.Name, v.Name)) || VariableText.NamesIn(list.Setup).Any(n => Same(n, v.Name)))
            return $"{v.Name} is declared twice.";
        if (ValueProblem(list, v) is { } problem) return problem;
        if (NeedLength.Contains(type)) return $"{type} without a length keeps only 1 character. Type a length, for example {type}(100).";
        return v.IsUndeclared ? "Not declared in your SQL: check the type." : null;
    }

    private static string? ValueProblem(VariableList list, QueryVariable v)
    {
        var above = list.NamesAbove(v);
        foreach (var name in VariableText.NamesInValue(v.MarkedValue, list.Names))
        {
            if (above.Contains(name)) continue;
            if (Same(name, v.Name)) return $"The value of {v.Name} uses {v.Name} itself.";
            return list.Names.Contains(name)
                ? $"Uses {name}, which is declared below it. Move this row down."
                : $"Uses {name}, which isn't declared.";
        }
        return !v.HoldsSql && FunctionCall().IsMatch(v.Value) ? "This is saved as text. If it is SQL, start it with =." : null;
    }

    [GeneratedRegex(@"^\s*[A-Za-z_][\w.]*\(.*\)\s*\z", RegexOptions.Singleline)]
    private static partial Regex FunctionCall();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
