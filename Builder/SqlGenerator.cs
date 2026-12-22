using System.Text;
using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>The steps of the flow view, in the sequence that SQL Server uses to evaluate a query.</summary>
public enum FlowStage { Cte, Sources, Subquery, Filter, Group, Columns, Combine, Sort, Result }

/// <summary>Writes the T-SQL for a <see cref="Query"/>. These are pure functions with no UI.</summary>
public static partial class SqlGenerator
{
    private const string Indent = "       ";

    // ───────────────────────────── whole statement ─────────────────────────────

    /// <summary>
    /// The full statement. If <paramref name="signed"/> is true, the statement starts with /*Created with LeanSQL*/.
    /// If <paramref name="layout"/> is also true, the canvas layout line follows. The import reads this line back.
    /// </summary>
    public static string Generate(Query q, bool signed = false, bool layout = false)
    {
        if (q.IsEmpty) return "-- Drag tables here from the explorer to start building a query.";

        var sb = new StringBuilder();
        if (signed)
        {
            sb.Append(CanvasLayout.Signature).Append('\n');
            if (layout) sb.Append(CanvasLayout.Comment(q)).Append('\n');
        }
        sb.Append(WithClause(q)).Append(SetBody(q)).Append(OrderByClause(q));
        if (q.Suffix.Trim() is { Length: > 0 } suffix) sb.Append('\n').Append(suffix);
        sb.Append(';');
        return sb.ToString();
    }

    private static string WithClause(Query q) =>
        q.Ctes.Count == 0
            ? ""
            : "WITH " + string.Join(",\n", q.Ctes.Select(c => $"{Name(c.Name!)} AS (\n{Indented(Block(q, c))}\n)")) + "\n";

    /// <summary>The parts, with UNION, EXCEPT or INTERSECT between them.</summary>
    private static string SetBody(Query q)
    {
        var sb = new StringBuilder(Block(q, q.Parts[0]));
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

    /// <summary>The SELECT of one block.</summary>
    public static string Block(Query q, QueryBlock b)
    {
        if (b.RawSql != null) return b.RawSql.Trim().TrimEnd(';');
        if (b.Tables.Count == 0) return "SELECT NULL AS Empty  -- empty: add tables to this block";

        var sb = new StringBuilder(SelectText(q, b));
        sb.Append('\n').Append(FromText(q, b));
        if (b.Filters.Count > 0) sb.Append('\n').Append(WhereText(q, b));
        if (GroupText(q, b) is { Length: > 0 } group) sb.Append('\n').Append(group);
        return sb.ToString();
    }

    /// <summary>"SELECT [DISTINCT] [TOP (n)] columns".</summary>
    public static string SelectText(Query q, QueryBlock b)
    {
        var sb = new StringBuilder("SELECT ");
        if (b.Distinct) sb.Append("DISTINCT ");
        sb.Append(TopText(q, b));
        sb.Append(SelectList(q, b));
        return sb.ToString();
    }

    private static string TopText(Query q, QueryBlock b)
    {
        var value = b.TopValue.Trim();
        if (!b.UseTop || value.Length == 0) return "";
        var text = $"TOP ({value}) ";
        if (b.TopPercent) text += "PERCENT ";
        // WITH TIES needs an ORDER BY for this SELECT. Only the single part of the result has one.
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

    /// <summary>An output column as it occurs in the SELECT list, before its AS name.</summary>
    public static string OutputExpression(Query q, OutputColumn o) => Wrap(o.Agg, Inner(q, o));

    /// <summary>The value of the column with its formatting steps, before an aggregate.</summary>
    private static string Inner(Query q, OutputColumn o) => Formatting.Apply(o.Steps,
        o.Ref != null ? Column(o.Ref)
        : o.Case != null ? CaseText(q, o.Case)
        : o.Expression.Trim() is { Length: > 0 } e ? e : "NULL");

    /// <summary>
    /// CASE WHEN … THEN … ELSE … END, with one part on each line. If all conditions of a part are removed (because
    /// their source was removed), the part is not written. If no part stays, only the ELSE value (or NULL) stays.
    /// </summary>
    public static string CaseText(Query q, CaseExpression c)
    {
        var legs = c.Legs.Where(l => l.When.Count > 0).ToList();
        var otherwise = c.Else.Trim().Length > 0 ? TypedValue.ForResult(c.Else) : null;
        if (legs.Count == 0) return otherwise ?? "NULL";

        var sb = new StringBuilder("CASE");
        var continuation = Indent + "        "; // AND / OR lines in a WHEN
        foreach (var leg in legs)
            sb.Append($"\n{Indent}    WHEN {ConditionList(q, leg.When, continuation)} THEN {TypedValue.ForResult(leg.Then)}");
        if (otherwise != null) sb.Append($"\n{Indent}    ELSE {otherwise}");
        sb.Append($"\n{Indent}END");
        return sb.ToString();
    }

    /// <summary>"CASE · 3 WHEN legs": a CASE column on one line.</summary>
    public static string CaseSummary(CaseExpression c) =>
        $"CASE · {c.Legs.Count} WHEN leg{(c.Legs.Count == 1 ? "" : "s")}";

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

    /// <summary>"FROM … JOIN …" in a sequence where each ON clause uses only sources that are already in the list.</summary>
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

    /// <summary>"GROUP BY …" and "HAVING …". Empty for a block without grouping.</summary>
    public static string GroupText(Query q, QueryBlock b)
    {
        if (!b.IsGrouped) return "";
        var parts = new List<string>();
        var keys = b.Outputs.Where(o => o.Agg == Aggregate.None && !IsConstant(o)).Select(o => Inner(q, o)).ToList();
        if (keys.Count > 0) parts.Add("GROUP BY " + string.Join(", ", keys));
        if (b.GroupFilters.Count > 0) parts.Add("HAVING " + ConditionList(q, b.GroupFilters, " "));
        return string.Join("\n", parts);
    }

    /// <summary>You cannot group on a calculated column that is a literal ('History', 0, NULL). It is also not necessary.</summary>
    internal static bool IsConstant(OutputColumn o)
    {
        if (!o.IsCalculated) return false;
        var e = o.Expression.Trim();
        return e.Length == 0 || e[0] == '\'' || e.StartsWith("N'", StringComparison.OrdinalIgnoreCase) ||
               char.IsDigit(e[0]) || e[0] == '-' || e.Equals("NULL", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"LEFT JOIN source AS a ON … AND …", as the preview of the join dialog shows it.</summary>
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

    /// <summary>The SQL that a step of the flow view represents.</summary>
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

    /// <summary>
    /// A query for the rows after <paramref name="stage"/>. This shows where rows go out of the result. The SQL has no row
    /// limit: <see cref="Services.Plans.RunMode.Preview"/> sets the limit.
    /// </summary>
    public static string PreviewUpTo(Query q, FlowStage stage, QueryBlock? b)
    {
        if (b == null) return Generate(q);
        var with = WithClause(q);
        return stage switch
        {
            FlowStage.Cte => $"{with}SELECT *\nFROM {Name(b.Name!)};",
            FlowStage.Sources => $"{with}SELECT *\n{FromText(q, b)};",
            FlowStage.Filter => $"{with}SELECT *\n{FromText(q, b)}\n{WhereText(q, b)};",
            FlowStage.Group or FlowStage.Columns or FlowStage.Subquery => $"{with}{Block(q, b)};",
            _ => Generate(q)
        };
    }

    /// <summary>
    /// The join sequence of the FROM clause: the first source, then each joined source (if Kind is null, it is a CROSS
    /// JOIN).
    /// </summary>
    public static (BuilderTable Root, IReadOnlyList<(BuilderTable Table, JoinKind? Kind)> Steps) JoinOrder(QueryBlock b)
    {
        var (root, steps) = Plan(b);
        return (root, steps.Select(s => (s.Table, s.Kind)).ToList());
    }

    // ───────────────────────────── FROM / JOIN order ─────────────────────────────

    private sealed record JoinStep(BuilderTable Table, JoinKind? Kind, List<Condition> Conditions);

    /// <summary>
    /// Puts the joins in a sequence where each ON clause refers only to sources that are already in the FROM clause.
    /// If a join goes in the opposite direction, this method turns it (LEFT ↔ RIGHT). If the two sources of a join are
    /// already in the clause (a loop), the join adds its conditions to the ON clause of the later source.
    /// Sources without a join become CROSS JOINs, with a comment.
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
                        if (step == null || step.Kind == null) continue; // the later source is the root or a CROSS JOIN: there is no ON clause for the conditions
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

    public static string ConditionText(Query q, Condition c) => c switch
    {
        SqlCondition s => s.Sql.Trim() is { Length: > 0 } sql ? sql : "1 = 1", // an empty SQL condition keeps the SQL valid
        SubqueryCondition s => $"{SubqueryHead(s)} (\n{Indented(Block(q, s.Subquery))}\n)",
        ColumnCondition k => ComparisonText(k),
        _ => throw new InvalidOperationException($"Unknown condition {c.GetType().Name}.")
    };

    /// <summary>The text before the brackets of a subselect: "o.Id NOT IN" or "EXISTS".</summary>
    public static string SubqueryHead(SubqueryCondition c) =>
        c.Column is { } column ? $"{Column(column)} {OperatorText(c.Op)}" : OperatorText(c.Op);

    private static string ComparisonText(ColumnCondition c)
    {
        var left = Wrap(c.Agg, Column(c.Left));
        var type = c.Left.Table.Column(c.Left.Column)?.Type ?? "";
        var counted = c.Agg is Aggregate.Count or Aggregate.CountDistinct;
        string Value(string typed) => TypedValue.ForColumn(typed, type, counted);
        return c.Op switch
        {
            CompareOp.IsNull or CompareOp.IsNotNull => $"{left} {OperatorText(c.Op)}",
            CompareOp.Between => $"{left} BETWEEN {Value(c.Value)} AND {Value(c.Value2)}",
            CompareOp.In or CompareOp.NotIn =>
                $"{left} {OperatorText(c.Op)} ({string.Join(", ", TypedValue.SplitList(c.Value).Select(Value))})",
            _ => $"{left} {OperatorText(c.Op)} {(c.RightColumn != null ? Column(c.RightColumn) + CollateText(c) : Value(c.Value))}"
        };
    }

    private static string CollateText(ColumnCondition c) => c.Collation.Trim() is { Length: > 0 } name ? $" COLLATE {name}" : "";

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

    // ───────────────────────────── names and layout ─────────────────────────────

    private static string Indented(string sql) => string.Join("\n", sql.Split('\n').Select(line => "    " + line));

    public static string Column(ColumnRef c) => $"{Name(c.Table.Alias)}.{Name(c.Column)}";

    private static string TableName(Query q, BuilderTable t)
    {
        var name = t.Schema.Length > 0 ? $"{Name(t.Schema)}.{Name(t.Name)}" : Name(t.Name); // #temp tables do not have a schema
        return string.Equals(t.Database, q.Database, StringComparison.OrdinalIgnoreCase) ? name : $"{Name(t.Database)}.{name}";
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex PlainIdentifier();

    /// <summary>An identifier. It gets [brackets] only if it needs them.</summary>
    public static string Name(string identifier) =>
        PlainIdentifier().IsMatch(identifier) && !Reserved.Contains(identifier)
            ? identifier
            : "[" + identifier.Replace("]", "]]") + "]";

    // T-SQL reserved keywords. Identifiers with these names must have brackets.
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
