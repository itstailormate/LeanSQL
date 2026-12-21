using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>The steps of the flow view, in the order SQL Server evaluates a query.</summary>
public enum FlowStage { Cte, Sources, Subquery, Filter, Group, Columns, Combine, Sort, Result }

/// <summary>Writes the T-SQL for a <see cref="Query"/>. Pure functions, no UI.</summary>
public static partial class SqlGenerator
{
    private const string Indent = "       ";
    private const string PreviewRows = "100";

    // ───────────────────────────── whole statement ─────────────────────────────

    /// <summary>
    /// The full statement. <paramref name="previewTop"/> limits the rows returned, for previews.
    /// <paramref name="signed"/> starts it with /*Created with LeanSQL*/ and, with
    /// <paramref name="layout"/>, the canvas layout line that the import reads back.
    /// </summary>
    public static string Generate(Query q, int? previewTop = null, bool signed = false, bool layout = false)
    {
        if (q.IsEmpty) return "-- Drag tables here from the explorer to start building a query.";

        var sb = new StringBuilder();
        if (signed)
        {
            sb.Append(CanvasLayout.Signature).Append('\n');
            if (layout) sb.Append(CanvasLayout.Comment(q)).Append('\n');
        }
        sb.Append(WithClause(q));
        if (previewTop is { } n && q.Parts.Count > 1)
        {
            // A combined result can only be limited from outside.
            sb.Append($"SELECT TOP ({n}) *\nFROM (\n{Indented(SetBody(q))}\n) AS preview");
        }
        else
        {
            var only = q.Parts.Count == 1 ? q.Parts[0] : null;
            var top = previewTop is { } p && only is { UseTop: false } ? p.ToString(CultureInfo.InvariantCulture) : null;
            sb.Append(SetBody(q, top));
        }
        sb.Append(OrderByClause(q));
        if (q.Suffix.Trim() is { Length: > 0 } suffix) sb.Append('\n').Append(suffix);
        sb.Append(';');
        return sb.ToString();
    }

    private static string WithClause(Query q) =>
        q.Ctes.Count == 0
            ? ""
            : "WITH " + string.Join(",\n", q.Ctes.Select(c => $"{Name(c.Name!)} AS (\n{Indented(Block(q, c))}\n)")) + "\n";

    /// <summary>The parts with UNION / EXCEPT / INTERSECT between them.</summary>
    private static string SetBody(Query q, string? topOverride = null)
    {
        var sb = new StringBuilder(Block(q, q.Parts[0], topOverride));
        for (var i = 1; i < q.Parts.Count; i++)
            sb.Append('\n').Append(SetOperatorText(q.SetOps[i - 1])).Append('\n').Append(Block(q, q.Parts[i]));
        return sb.ToString();
    }

    public static string SetOperatorText(SetOperator op) => op switch
    {
        SetOperator.Union => "UNION",
        SetOperator.Except => "EXCEPT",
        SetOperator.Intersect => "INTERSECT",
        _ => "UNION ALL"
    };

    private static string OrderByClause(Query q) => q.OrderBy.Count == 0 ? "" : "\nORDER BY " + OrderByList(q);

    private static string OrderByList(Query q)
    {
        var first = q.Parts[0];
        var names = first.OutputNames();
        return string.Join(", ", q.OrderBy.Select(s =>
        {
            var target = s.Raw ?? (s.Output != null ? Name(names[first.Outputs.IndexOf(s.Output)]) : Column(s.Column!));
            return s.Descending ? target + " DESC" : target;
        }));
    }

    // ───────────────────────────── one SELECT ─────────────────────────────

    /// <summary>One block's SELECT. <paramref name="topOverride"/> replaces its TOP (previews).</summary>
    public static string Block(Query q, QueryBlock b, string? topOverride = null)
    {
        if (b.RawSql != null) return b.RawSql.Trim().TrimEnd(';');
        if (b.Tables.Count == 0) return "SELECT NULL AS Empty  -- empty: add tables to this block";

        var sb = new StringBuilder(SelectText(q, b, topOverride));
        sb.Append('\n').Append(FromText(q, b));
        if (b.Filters.Count > 0) sb.Append('\n').Append(WhereText(q, b));
        if (GroupText(q, b) is { Length: > 0 } group) sb.Append('\n').Append(group);
        return sb.ToString();
    }

    /// <summary>"SELECT [DISTINCT] [TOP (n)] columns".</summary>
    public static string SelectText(Query q, QueryBlock b, string? topOverride = null)
    {
        var sb = new StringBuilder("SELECT ");
        if (b.Distinct) sb.Append("DISTINCT ");
        sb.Append(TopText(q, b, topOverride));
        sb.Append(SelectList(q, b));
        return sb.ToString();
    }

    private static string TopText(Query q, QueryBlock b, string? topOverride)
    {
        if (topOverride != null) return $"TOP ({topOverride}) ";
        var value = b.TopValue.Trim();
        if (!b.UseTop || value.Length == 0) return "";
        var text = $"TOP ({value}) ";
        if (b.TopPercent) text += "PERCENT ";
        // WITH TIES needs an ORDER BY for this very SELECT: only the single part of the result has one.
        if (b.TopWithTies && q.Parts.Count == 1 && q.Parts[0] == b && q.OrderBy.Count > 0) text += "WITH TIES ";
        return text;
    }

    private static string SelectList(Query q, QueryBlock b)
    {
        if (b.Outputs.Count == 0) return "*";
        var names = b.OutputNames();
        return string.Join(",\n" + Indent, b.Outputs.Select((o, i) =>
        {
            var plainColumn = o.Ref != null && o.Agg == Aggregate.None && o.Steps.Count == 0 && names[i] == o.Ref.Column;
            return plainColumn ? OutputExpression(q, o) : $"{OutputExpression(q, o)} AS {Name(names[i])}";
        }));
    }

    /// <summary>An output column as it appears in the SELECT list, before its AS name.</summary>
    public static string OutputExpression(Query q, OutputColumn o) => Wrap(o.Agg, Inner(q, o));

    /// <summary>The column's value with its formatting steps, before any aggregate.</summary>
    private static string Inner(Query q, OutputColumn o) => Formatting.Apply(o.Steps,
        o.Ref != null ? Column(o.Ref)
        : o.Case != null ? CaseText(q, o.Case)
        : o.Expression.Trim() is { Length: > 0 } e ? e : "NULL");

    /// <summary>
    /// CASE WHEN … THEN … ELSE … END, one leg per line. Legs whose conditions are all gone (their
    /// source was removed) are left out; with no legs left, the ELSE value (or NULL) is all that remains.
    /// </summary>
    public static string CaseText(Query q, CaseExpression c)
    {
        var legs = c.Legs.Where(l => l.When.Count > 0).ToList();
        var otherwise = c.Else.Trim().Length > 0 ? ResultValue(c.Else) : null;
        if (legs.Count == 0) return otherwise ?? "NULL";

        var sb = new StringBuilder("CASE");
        var continuation = Indent + "        "; // AND / OR lines inside a WHEN
        foreach (var leg in legs)
            sb.Append($"\n{Indent}    WHEN {ConditionList(q, leg.When, continuation)} THEN {ResultValue(leg.Then)}");
        if (otherwise != null) sb.Append($"\n{Indent}    ELSE {otherwise}");
        sb.Append($"\n{Indent}END");
        return sb.ToString();
    }

    /// <summary>"CASE · 3 WHEN legs": a CASE column on one line.</summary>
    public static string CaseSummary(CaseExpression c) =>
        $"CASE · {c.Legs.Count} WHEN leg{(c.Legs.Count == 1 ? "" : "s")}";

    /// <summary>
    /// A THEN / ELSE value: numbers and NULL as typed, quoted text as typed, "=expr" as SQL,
    /// anything else becomes a Unicode string literal. Empty means NULL.
    /// </summary>
    public static string ResultValue(string raw)
    {
        var v = raw.Trim();
        if (v.Length == 0 || v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "NULL";
        if (v.StartsWith('=')) return v[1..].Trim();
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v;
        if (v.Length >= 3 && (v[0] == 'N' || v[0] == 'n') && v[1] == '\'' && v[^1] == '\'') return v;
        if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) return v;
        return "N'" + v.Replace("'", "''") + "'";
    }

    public static string Wrap(Aggregate agg, string inner) => agg switch
    {
        Aggregate.Count => $"COUNT({inner})",
        Aggregate.CountDistinct => $"COUNT(DISTINCT {inner})",
        Aggregate.Sum => $"SUM({inner})",
        Aggregate.Avg => $"AVG({inner})",
        Aggregate.Min => $"MIN({inner})",
        Aggregate.Max => $"MAX({inner})",
        _ => inner
    };

    /// <summary>"FROM … JOIN …" in an order where every ON clause only uses sources already listed.</summary>
    public static string FromText(Query q, QueryBlock b)
    {
        if (b.Tables.Count == 0) return "-- no sources yet";
        var (root, steps) = Plan(b);
        var sb = new StringBuilder($"FROM {SourceText(q, root)} AS {Name(root.Alias)}{HintText(root)}");
        foreach (var step in steps)
        {
            sb.Append('\n');
            if (step.Kind == null)
                sb.Append($"CROSS JOIN {SourceText(q, step.Table)} AS {Name(step.Table.Alias)}{HintText(step.Table)}");
            else
                sb.Append(JoinClause(q, step.Kind.Value, step.Table, step.Conditions));
        }
        return sb.ToString();
    }

    public static string WhereText(Query q, QueryBlock b) =>
        b.Filters.Count == 0 ? "" : "WHERE " + ConditionList(q, b.Filters, Indent[..1] + " ");

    /// <summary>"GROUP BY …" and "HAVING …", or empty for an ungrouped block.</summary>
    public static string GroupText(Query q, QueryBlock b)
    {
        if (!b.IsGrouped) return "";
        var parts = new List<string>();
        var keys = b.Outputs.Where(o => o.Agg == Aggregate.None && !IsConstant(o)).Select(o => Inner(q, o)).ToList();
        if (keys.Count > 0) parts.Add("GROUP BY " + string.Join(", ", keys));
        if (b.GroupFilters.Count > 0) parts.Add("HAVING " + ConditionList(q, b.GroupFilters, " "));
        return string.Join("\n", parts);
    }

    /// <summary>A calculated column that is a literal ('History', 0, NULL) can't be grouped on, and needn't be.</summary>
    internal static bool IsConstant(OutputColumn o)
    {
        if (!o.IsCalculated) return false;
        var e = o.Expression.Trim();
        return e.Length == 0 || e[0] == '\'' || e.StartsWith("N'", StringComparison.OrdinalIgnoreCase) ||
               char.IsDigit(e[0]) || e[0] == '-' || e.Equals("NULL", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"LEFT JOIN source AS a ON … AND …", as shown in the join dialog's preview.</summary>
    public static string JoinClause(Query q, JoinKind kind, BuilderTable joined, IReadOnlyList<Condition> conditions)
    {
        var keyword = kind switch
        {
            JoinKind.Left => "LEFT JOIN",
            JoinKind.Right => "RIGHT JOIN",
            JoinKind.Full => "FULL JOIN",
            _ => "INNER JOIN"
        };
        var on = conditions.Count == 0 ? "1 = 1" : ConditionList(q, conditions, Indent);
        return $"{keyword} {SourceText(q, joined)} AS {Name(joined.Alias)}{HintText(joined)}\n        ON {on}";
    }

    private static string HintText(BuilderTable t) => t.Hints.Trim() is { Length: > 0 } hints ? $" WITH ({hints})" : "";

    private static string SourceText(Query q, BuilderTable t) => t.Kind switch
    {
        SourceKind.Cte => Name(t.Name),
        SourceKind.Subquery => $"(\n{Indented(Block(q, t.Block!))}\n)",
        _ => TableName(q, t)
    };

    // ───────────────────────────── flow view ─────────────────────────────

    /// <summary>The SQL a step of the flow view stands for.</summary>
    public static string StepText(Query q, FlowStage stage, QueryBlock? b) => stage switch
    {
        FlowStage.Cte when b != null => $"{Name(b.Name!)} AS (\n{Indented(Block(q, b))}\n)",
        FlowStage.Subquery when b != null => Block(q, b),
        FlowStage.Sources when b != null => FromText(q, b),
        FlowStage.Filter when b != null => WhereText(q, b),
        FlowStage.Group when b != null => GroupText(q, b),
        FlowStage.Columns when b != null => SelectText(q, b),
        FlowStage.Combine => SetBody(q),
        FlowStage.Sort => (OrderByClause(q) + (q.Suffix.Trim().Length > 0 ? "\n" + q.Suffix.Trim() : "")).TrimStart('\n'),
        _ => Generate(q)
    };

    /// <summary>The first 100 rows as they are after <paramref name="stage"/>: where rows disappear.</summary>
    public static string PreviewUpTo(Query q, FlowStage stage, QueryBlock? b)
    {
        var with = WithClause(q);
        if (b == null) return Generate(q, 100);
        return stage switch
        {
            FlowStage.Cte => $"{with}SELECT TOP ({PreviewRows}) *\nFROM {Name(b.Name!)};",
            FlowStage.Sources => $"{with}SELECT TOP ({PreviewRows}) *\n{FromText(q, b)};",
            FlowStage.Filter => $"{with}SELECT TOP ({PreviewRows}) *\n{FromText(q, b)}\n{WhereText(q, b)};",
            FlowStage.Group or FlowStage.Columns or FlowStage.Subquery => $"{with}{Block(q, b, PreviewRows)};",
            _ => Generate(q, 100)
        };
    }

    /// <summary>The join order the FROM clause uses: the first source, then each joined one (Kind null: CROSS JOIN).</summary>
    public static (BuilderTable Root, IReadOnlyList<(BuilderTable Table, JoinKind? Kind)> Steps) JoinOrder(QueryBlock b)
    {
        var (root, steps) = Plan(b);
        return (root, steps.Select(s => (s.Table, s.Kind)).ToList());
    }

    // ───────────────────────────── FROM / JOIN order ─────────────────────────────

    private sealed record JoinStep(BuilderTable Table, JoinKind? Kind, List<Condition> Conditions);

    /// <summary>
    /// Orders the joins so every ON clause only refers to sources already in the FROM clause.
    /// A join drawn "backwards" is flipped (LEFT ↔ RIGHT). A join between two sources that are
    /// both already placed (a loop) adds its conditions to the later source's ON clause.
    /// Sources not joined to anything are CROSS JOINed, with a comment.
    /// </summary>
    private static (BuilderTable Root, List<JoinStep> Steps) Plan(QueryBlock b)
    {
        var root = b.Tables[0];
        var placed = new List<BuilderTable> { root };
        var steps = new List<JoinStep>();
        var pending = b.Joins.ToList();

        while (true)
        {
            bool progress;
            do
            {
                progress = false;
                foreach (var join in pending.ToList())
                {
                    var firstPlaced = placed.Contains(join.First);
                    var secondPlaced = placed.Contains(join.Second);
                    if (!firstPlaced && !secondPlaced) continue;

                    pending.Remove(join);
                    progress = true;

                    if (firstPlaced && secondPlaced)
                    {
                        var later = placed.IndexOf(join.First) > placed.IndexOf(join.Second) ? join.First : join.Second;
                        var step = steps.FirstOrDefault(s => s.Table == later);
                        if (step == null || step.Kind == null) continue; // later is the root or cross-joined: nowhere to attach
                        step.Conditions.AddRange(join.Conditions.Select((c, i) =>
                        {
                            var copy = c.Clone();
                            if (i == 0) copy.Connector = "AND";
                            return copy;
                        }));
                        continue;
                    }

                    var newTable = firstPlaced ? join.Second : join.First;
                    var kind = firstPlaced ? join.Kind : Flip(join.Kind);
                    placed.Add(newTable);
                    steps.Add(new JoinStep(newTable, kind, join.Conditions.Select(c => c.Clone()).ToList()));
                }
            }
            while (progress);

            var unjoined = b.Tables.FirstOrDefault(t => !placed.Contains(t));
            if (unjoined == null) break;
            placed.Add(unjoined);
            steps.Add(new JoinStep(unjoined, null, new List<Condition>()));
        }

        return (root, steps);
    }

    private static JoinKind Flip(JoinKind kind) => kind switch
    {
        JoinKind.Left => JoinKind.Right,
        JoinKind.Right => JoinKind.Left,
        _ => kind
    };

    // ───────────────────────────── conditions ─────────────────────────────

    private static string ConditionList(Query q, IReadOnlyList<Condition> conditions, string indent) =>
        string.Join("", conditions.Select((c, i) =>
            i == 0 ? ConditionText(q, c) : $"\n{indent}{c.Connector.PadLeft(3)} {ConditionText(q, c)}"));

    public static string ConditionText(Query q, Condition c)
    {
        if (c.Raw != null) return c.Raw.Trim() is { Length: > 0 } raw ? raw : "1 = 1"; // an empty SQL condition keeps the SQL valid
        var left = Wrap(c.Agg, Column(c.Left));
        var counted = c.Agg is Aggregate.Count or Aggregate.CountDistinct;
        string Sub() => c.Subquery == null ? "SELECT NULL -- subselect missing" : Block(q, c.Subquery);
        return c.Op switch
        {
            CompareOp.IsNull => $"{left} IS NULL",
            CompareOp.IsNotNull => $"{left} IS NOT NULL",
            CompareOp.Between => $"{left} BETWEEN {Value(c.Value, c.Left, counted)} AND {Value(c.Value2, c.Left, counted)}",
            CompareOp.In or CompareOp.NotIn =>
                $"{left} {(c.Op == CompareOp.NotIn ? "NOT IN" : "IN")} ({string.Join(", ", SplitList(c.Value).Select(v => Value(v, c.Left, counted)))})",
            CompareOp.InSubquery => $"{left} IN (\n{Indented(Sub())}\n)",
            CompareOp.NotInSubquery => $"{left} NOT IN (\n{Indented(Sub())}\n)",
            CompareOp.Exists => $"EXISTS (\n{Indented(Sub())}\n)",
            CompareOp.NotExists => $"NOT EXISTS (\n{Indented(Sub())}\n)",
            _ => $"{left} {OperatorText(c.Op)} {(c.RightColumn != null ? Column(c.RightColumn) + CollateText(c) : Value(c.Value, c.Left, counted))}"
        };
    }

    private static string CollateText(Condition c) => c.Collation.Trim() is { Length: > 0 } name ? $" COLLATE {name}" : "";

    public static string OperatorText(CompareOp op) => op switch
    {
        CompareOp.Equal => "=",
        CompareOp.NotEqual => "<>",
        CompareOp.Less => "<",
        CompareOp.LessOrEqual => "<=",
        CompareOp.Greater => ">",
        CompareOp.GreaterOrEqual => ">=",
        CompareOp.Like => "LIKE",
        CompareOp.NotLike => "NOT LIKE",
        CompareOp.In or CompareOp.InSubquery => "IN",
        CompareOp.NotIn or CompareOp.NotInSubquery => "NOT IN",
        CompareOp.Between => "BETWEEN",
        CompareOp.IsNull => "IS NULL",
        CompareOp.IsNotNull => "IS NOT NULL",
        CompareOp.Exists => "EXISTS",
        CompareOp.NotExists => "NOT EXISTS",
        _ => "="
    };

    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
        { "int", "bigint", "smallint", "tinyint", "decimal", "numeric", "float", "real", "money", "smallmoney", "bit" };

    /// <summary>"decimal(18,2)" → true: a column type whose values are written as bare numbers.</summary>
    internal static bool IsNumericType(string type) => NumericTypes.Contains(type.Split('(')[0].Trim());

    /// <summary>
    /// A typed value as SQL: numbers stay as they are for numeric columns (and counts), everything
    /// else is quoted ('…', N'…' for Unicode columns). "=expr" passes raw SQL through (e.g. =GETDATE()),
    /// and a value already in quotes is used as typed.
    /// </summary>
    public static string Value(string raw, ColumnRef column, bool numeric = false)
    {
        var v = raw.Trim();
        if (v.StartsWith('=')) return v[1..].Trim();
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v;
        if (v.Length >= 3 && v[0] is 'N' or 'n' && v[1] == '\'' && v[^1] == '\'') return v;
        if (v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "NULL";

        var type = column.Table.Column(column.Column)?.Type ?? "";
        var baseType = type.Split('(')[0];
        if ((numeric || NumericTypes.Contains(baseType)) &&
            decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            return v;

        var literal = "'" + v.Replace("'", "''") + "'";
        return baseType is "nvarchar" or "nchar" or "ntext" ? "N" + literal : literal;
    }

    /// <summary>"a, 'b, c', d" → a | 'b, c' | d (commas inside quotes stay).</summary>
    private static IEnumerable<string> SplitList(string list)
    {
        var current = new StringBuilder();
        var quoted = false;
        foreach (var ch in list)
        {
            if (ch == '\'') quoted = !quoted;
            if (ch == ',' && !quoted)
            {
                if (current.ToString().Trim().Length > 0) yield return current.ToString();
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        if (current.ToString().Trim().Length > 0) yield return current.ToString();
    }

    // ───────────────────────────── names and layout ─────────────────────────────

    private static string Indented(string sql) => string.Join("\n", sql.Split('\n').Select(line => "    " + line));

    public static string Column(ColumnRef c) => $"{Name(c.Table.Alias)}.{Name(c.Column)}";

    private static string TableName(Query q, BuilderTable t)
    {
        var name = t.Schema.Length > 0 ? $"{Name(t.Schema)}.{Name(t.Name)}" : Name(t.Name); // #temp tables have no schema
        return string.Equals(t.Database, q.Database, StringComparison.OrdinalIgnoreCase) ? name : $"{Name(t.Database)}.{name}";
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex PlainIdentifier();

    /// <summary>An identifier, in [brackets] only when it needs them.</summary>
    public static string Name(string identifier) =>
        PlainIdentifier().IsMatch(identifier) && !Reserved.Contains(identifier)
            ? identifier
            : "[" + identifier.Replace("]", "]]") + "]";

    // T-SQL reserved keywords (identifiers that must be bracketed).
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "ALTER", "AND", "ANY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN", "BETWEEN", "BREAK", "BROWSE",
        "BULK", "BY", "CASCADE", "CASE", "CHECK", "CHECKPOINT", "CLOSE", "CLUSTERED", "COALESCE", "COLLATE", "COLUMN",
        "COMMIT", "COMPUTE", "CONSTRAINT", "CONTAINS", "CONTAINSTABLE", "CONTINUE", "CONVERT", "CREATE", "CROSS", "CURRENT",
        "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DBCC", "DEALLOCATE",
        "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC", "DISK", "DISTINCT", "DISTRIBUTED", "DOUBLE", "DROP", "DUMP", "ELSE",
        "END", "ERRLVL", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "EXIT", "EXTERNAL", "FETCH", "FILE", "FILLFACTOR",
        "FOR", "FOREIGN", "FREETEXT", "FREETEXTTABLE", "FROM", "FULL", "FUNCTION", "GOTO", "GRANT", "GROUP", "HAVING",
        "HOLDLOCK", "IDENTITY", "IDENTITY_INSERT", "IDENTITYCOL", "IF", "IN", "INDEX", "INNER", "INSERT", "INTERSECT", "INTO",
        "IS", "JOIN", "KEY", "KILL", "LEFT", "LIKE", "LINENO", "LOAD", "MERGE", "NATIONAL", "NOCHECK", "NONCLUSTERED", "NOT",
        "NULL", "NULLIF", "OF", "OFF", "OFFSETS", "ON", "OPEN", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "OPENXML",
        "OPTION", "OR", "ORDER", "OUTER", "OVER", "PERCENT", "PIVOT", "PLAN", "PRECISION", "PRIMARY", "PRINT", "PROC",
        "PROCEDURE", "PUBLIC", "RAISERROR", "READ", "READTEXT", "RECONFIGURE", "REFERENCES", "REPLICATION", "RESTORE",
        "RESTRICT", "RETURN", "REVERT", "REVOKE", "RIGHT", "ROLLBACK", "ROWCOUNT", "ROWGUIDCOL", "RULE", "SAVE", "SCHEMA",
        "SECURITYAUDIT", "SELECT", "SEMANTICKEYPHRASETABLE", "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE",
        "SESSION_USER", "SET", "SETUSER", "SHUTDOWN", "SOME", "STATISTICS", "SYSTEM_USER", "TABLE", "TABLESAMPLE",
        "TEXTSIZE", "THEN", "TO", "TOP", "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY_CONVERT", "TSEQUAL", "UNION",
        "UNIQUE", "UNPIVOT", "UPDATE", "UPDATETEXT", "USE", "USER", "VALUES", "VARYING", "VIEW", "WAITFOR", "WHEN", "WHERE",
        "WHILE", "WITH", "WITHIN", "WRITETEXT"
    };
}
