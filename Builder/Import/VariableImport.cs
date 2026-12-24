using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>Reads DECLARE and SET statements into the variables of a query. Pure.</summary>
internal static class VariableImport
{
    /// <summary>
    /// Fills an empty list. Makes one row for each variable. If that is not possible without a change of the meaning, all the statements stay as written
    /// in <see cref="VariableList.Setup"/>.
    /// </summary>
    public static void Read(VariableList list, string sql, IReadOnlyList<TSqlStatement> statements)
    {
        if (Rows(sql, statements) is { } rows) list.Items.AddRange(rows);
        else list.Setup = string.Join("\n", statements.Select(s => VariableStatements.Text(sql, s)));
    }

    /// <summary>
    /// Adds the variables that the query uses but does not declare (a SELECT from a procedure). Their types come from
    /// <paramref name="typeOf"/>. They go to the top, because the values of other variables can use them.
    /// </summary>
    public static void AddUndeclared(VariableList list, IEnumerable<string> used, Func<string, string> typeOf)
    {
        // In setup SQL, a variable that is used but not declared needs its DECLARE in that SQL. A row comes too late.
        var declared = list.Setup.Length > 0 ? DeclaredIn(list.Setup) : list.Declared;
        foreach (var name in used.Where(n => !declared.Contains(n)).Reverse().ToList())
        {
            if (list.Setup.Length > 0 && VariableText.Uses(list.Setup, name)) list.Setup = $"DECLARE {name} {typeOf(name)};\n{list.Setup}";
            else list.Items.Insert(0, new QueryVariable { Name = name, Type = typeOf(name), IsUndeclared = true });
        }
    }

    private static HashSet<string> DeclaredIn(string setup) =>
        SqlImport.Parse(setup).Batches.SelectMany(b => b.Statements).OfType<DeclareVariableStatement>()
            .SelectMany(d => d.Declarations).Select(d => d.VariableName.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The rows. A SET moves the row of its variable to its own position. That is only correct if the variable has no value until
    /// then, and if no statement read it. Null if the statements do not agree with this rule.
    /// </summary>
    private static List<QueryVariable>? Rows(string sql, IReadOnlyList<TSqlStatement> statements)
    {
        var rows = new List<QueryVariable>();
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string TextOf(TSqlFragment f) => sql.Substring(f.StartOffset, f.FragmentLength);
        void SetValue(QueryVariable row, ScalarExpression value)
        {
            read.UnionWith(StatementUses.Of(value).Variables);
            row.Value = Typed(value, TextOf(value), row.Type);
        }

        foreach (var statement in statements)
        {
            switch (statement)
            {
                case DeclareVariableStatement declare:
                    foreach (var element in declare.Declarations)
                    {
                        var row = new QueryVariable { Name = element.VariableName.Value, Type = TextOf(element.DataType) };
                        if (element.Value != null) SetValue(row, element.Value);
                        rows.Add(row);
                    }
                    break;

                case SetVariableStatement { AssignmentKind: AssignmentKind.Equals, Expression: { } value, Identifier: null } set
                    when set.CursorDefinition == null:
                    if (rows.Find(r => r.Name.IsSameName(set.Variable.Name)) is not { Value: "" } target)
                        return null;
                    SetValue(target, value);
                    if (read.Contains(target.Name)) return null;
                    rows.Remove(target);
                    rows.Add(target);
                    break;

                default:
                    return null;
            }
        }
        return rows;
    }

    /// <summary>A value as the user types it, but only if it gives the same SQL again. If not, it stays SQL.</summary>
    private static string Typed(ScalarExpression value, string text, string type)
    {
        bool GivesSameSql(string typed) =>
            !new QueryVariable { Type = type, Value = typed }.HoldsSql && TypedValue.ForColumn(typed, type) == text;

        return value switch
        {
            PrimaryExpression { Collation: not null } => "=" + text,
            VariableReference => text,
            StringLiteral literal when literal.Value.Length > 0 && !literal.Value.Contains('@') && GivesSameSql(literal.Value) => literal.Value,
            StringLiteral => text,
            _ when GivesSameSql(text) => text, // a number or NULL
            _ => "=" + text
        };
    }
}
