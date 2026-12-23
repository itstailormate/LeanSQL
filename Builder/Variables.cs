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
    public bool HasPlainType => TypedValue.IsNumericType(Type) || TypedValue.BaseType(Type) is "date" or "datetime" or "datetime2"
        or "smalldatetime" or "datetimeoffset" or "time" or "uniqueidentifier";

    /// <summary>True if the value is SQL, not a literal.</summary>
    public bool HoldsSql => Value.TrimStart() is ['=', ..] ||
                            (HasPlainType && Value.TrimStart() is not ['\'', ..] && Value.AsSpan().ContainsAny('(', '@'));

    /// <summary>The value with the "=" that marks SQL.</summary>
    internal string MarkedValue => HoldsSql && Value.TrimStart()[0] != '=' ? "=" + Value.Trim() : Value;

    /// <summary>The imported SQL used the variable but did not declare it. Thus, the type is a guess.</summary>
    public bool IsUndeclared { get; set; }

    /// <summary>
    /// The script gave the variable its value in a part that the import could not take along. Thus, the value here is an earlier
    /// value, or empty. This occurs only if the imported query does not use the variable.
    /// </summary>
    public bool IsValueLeftOut { get; set; }

    public QueryVariable Clone() => (QueryVariable)MemberwiseClone();
}

/// <summary>
/// The variables of a query. The SQL declares them before the query, in this sequence, because a value can use only the
/// variables above it.
/// </summary>
public sealed class VariableList
{
    private string _setup = "";
    private IReadOnlyList<string> _setupNames = Array.Empty<string>(); // the generator asks for the names many times
    private readonly HashSet<string> _earlierNames = new(StringComparer.OrdinalIgnoreCase);

    public List<QueryVariable> Items { get; } = new();

    /// <summary>
    /// DECLARE and SET statements that the import kept as written, because rows cannot show them. They come before the rows.
    /// </summary>
    public string Setup
    {
        get => _setup;
        set
        {
            _earlierNames.UnionWith(_setupNames);
            _setup = value;
            _setupNames = VariableText.NamesIn(value);
            LeftOutInSetup = Array.Empty<string>(); // the user looked at it
        }
    }

    /// <summary>The variables of the setup SQL.</summary>
    public IReadOnlyList<string> SetupNames => _setupNames;

    /// <summary>The variables that the query declares. Upper case and lower case are the same.</summary>
    public IReadOnlySet<string> Declared => DeclaredBy(Items);

    /// <summary>The declared variables that the value of <paramref name="variable"/> can use: the setup SQL, and the rows above it.</summary>
    public IReadOnlySet<string> DeclaredAbove(QueryVariable variable) => DeclaredBy(Items.TakeWhile(v => v != variable));

    /// <summary>
    /// The names that are variables in a value box. A name that the user removed from the setup SQL stays one of them. If it became
    /// a text, the query would return different rows with no error. Now SQL Server tells that it is not declared.
    /// </summary>
    public IReadOnlySet<string> Names => WithEarlier(DeclaredBy(Items));

    /// <summary>The names that the setup SQL does not have now, and that no row declares.</summary>
    public IReadOnlyList<string> RemovedNames => _earlierNames.Except(Declared, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The same as <see cref="QueryVariable.IsValueLeftOut"/>, for the variables of the setup SQL.</summary>
    public IReadOnlyList<string> LeftOutInSetup { get; private set; } = Array.Empty<string>();

    /// <summary>Changes the setup SQL for the user (new names). The user did not look at it, thus the warnings stay.</summary>
    internal void ChangeSetup(string sql, IEnumerable<string> leftOut)
    {
        var names = leftOut.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Setup = sql;
        LeftOutInSetup = _setupNames.Where(names.Contains).ToList();
    }

    /// <summary>Marks the variables whose value the import could not take along.</summary>
    public void MarkLeftOut(IReadOnlySet<string> names)
    {
        foreach (var v in Items) v.IsValueLeftOut = names.Contains(v.Name);
        LeftOutInSetup = _setupNames.Where(names.Contains).ToList();
    }

    /// <summary>Takes the variables of a different query. Only for the empty list of a new query.</summary>
    internal void CopyFrom(VariableList other)
    {
        Items.AddRange(other.Items.Select(v => v.Clone()));
        (_setup, _setupNames, LeftOutInSetup) = (other._setup, other._setupNames, other.LeftOutInSetup);
        _earlierNames.UnionWith(other._earlierNames);
    }

    private HashSet<string> DeclaredBy(IEnumerable<QueryVariable> rows) =>
        _setupNames.Concat(rows.Select(v => v.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> WithEarlier(HashSet<string> names)
    {
        names.UnionWith(_earlierNames);
        return names;
    }

    /// <summary>The statements that go before the query. Empty if there are no variables.</summary>
    public string Text()
    {
        var statements = Items.Select(Declaration);
        if (Setup.Trim().Length > 0) statements = statements.Prepend(Closed(Setup.Trim()));
        return string.Join("\n", statements);
    }

    private string Declaration(QueryVariable v)
    {
        var names = WithEarlier(DeclaredBy(Items.TakeWhile(i => i != v)));
        var value = v.Value.Trim().Length == 0 ? "" : " = " + TypedValue.ForColumn(v.MarkedValue, v.Type, variables: names);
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
        var names = list.Declared;
        for (var n = 1; ; n++)
            if (!names.Contains($"@Variable{n}")) return $"@Variable{n}";
    }

    /// <summary>What is wrong with a row, in words for the user. Null if there is nothing wrong.</summary>
    public static string? Problem(VariableList list, QueryVariable v)
    {
        var type = v.Type.Trim();
        if (type.Length == 0) return "Pick or type a type.";
        if (list.Items.Any(o => o != v && Same(o.Name, v.Name)) || list.SetupNames.Any(n => Same(n, v.Name)))
            return $"{v.Name} is declared twice.";
        if (ValueProblem(list, v) is { } problem) return problem;
        if (v.IsValueLeftOut) return LeftOutValue(v.Name);
        if (!type.Contains('(') && NeedLength.Contains(TypedValue.BaseType(type)))
            return $"{type} without a length keeps only 1 character. Type a length, for example {type}(100).";
        return v.IsUndeclared ? "Not declared in your SQL: check the type." : null;
    }

    /// <summary>What is wrong with the setup SQL, one line for each variable. Null if there is nothing wrong.</summary>
    public static string? SetupProblem(Query q)
    {
        var undeclared = from name in q.Variables.RemovedNames
                         let places = VariableUses.Of(q, name)
                         where places.Count > 0
                         select $"{name} is still used ({string.Join(", ", places)}), but it isn't declared any more.";
        var problems = undeclared.Concat(q.Variables.LeftOutInSetup.Select(LeftOutValue)).ToList();
        return problems.Count == 0 ? null : string.Join("\n", problems);
    }

    private static string LeftOutValue(string name) => $"Your script gives {name} its value in a part that was left out. Check the value.";

    private static string? ValueProblem(VariableList list, QueryVariable v)
    {
        var above = list.DeclaredAbove(v);
        var declared = list.Declared;
        var leftOut = list.Items.Where(i => i.IsValueLeftOut).Select(i => i.Name).Concat(list.LeftOutInSetup).ToList();
        foreach (var name in VariableText.NamesInValue(v.MarkedValue, list.Names))
        {
            if (above.Contains(name))
            {
                if (leftOut.Any(n => Same(n, name))) return $"Uses {name}, whose value was left out. Check it.";
                continue;
            }
            if (Same(name, v.Name)) return $"The value of {v.Name} uses {v.Name} itself.";
            return declared.Contains(name)
                ? $"Uses {name}, which is declared below it. Move this row down."
                : $"Uses {name}, which isn't declared.";
        }
        return !v.HoldsSql && FunctionCall().IsMatch(v.Value) ? "This is saved as text. If it is SQL, start it with =." : null;
    }

    [GeneratedRegex(@"^\s*[A-Za-z_][\w.]*\(.*\)\s*\z", RegexOptions.Singleline)]
    private static partial Regex FunctionCall();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
