using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// The rules about the statements that declare and set variables. The JSON writers and Open in Visual Query use the same rules.
/// Pure.
/// </summary>
internal static class VariableStatements
{
    public const string DependsOnEarlier =
        "The query depends on what an earlier statement of the script did (for example, @@ROWCOUNT, SCOPE_IDENTITY() or a variable set by " +
        "an UPDATE), so it can't run on its own.";

    /// <summary>DECLARE @x, SET @x = …, and SELECT @x = …</summary>
    public static bool SetsVariables(TSqlStatement statement) => statement switch
    {
        DeclareVariableStatement or SetVariableStatement => true,
        SelectStatement { QueryExpression: QuerySpecification spec } => spec.SelectElements.Any(e => e is SelectSetVariable),
        _ => false
    };

    /// <summary>UPDATE … SET @x = Column = …: a new query cannot set the variable, because it must not change data.</summary>
    public static bool ChangesDataAndVariable(TSqlStatement statement)
    {
        var assignments = new UpdateAssignments();
        statement.Accept(assignments);
        return assignments.Found;
    }

    /// <summary>The variables that get a value in a statement, or in the statements in it (IF, WHILE, BEGIN …).</summary>
    public static IReadOnlySet<string> SetIn(TSqlStatement statement)
    {
        var assigned = new AssignedNames();
        statement.Accept(assigned);
        return assigned.Names;
    }

    /// <summary>The statement as written, with one semicolon at the end.</summary>
    public static string Text(string sql, TSqlStatement statement) =>
        sql.Substring(statement.StartOffset, statement.FragmentLength).TrimEnd().TrimEnd(';') + ";";

    private sealed class UpdateAssignments : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(AssignmentSetClause node) => Found |= node.Variable != null;
    }

    private sealed class AssignedNames : TSqlFragmentVisitor
    {
        public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

        private void Add(VariableReference? variable)
        {
            if (variable != null) Names.Add(variable.Name);
        }

        public override void Visit(DeclareVariableElement node)
        {
            if (node.Value != null) Names.Add(node.VariableName.Value);
        }

        public override void Visit(SetVariableStatement node) => Add(node.Variable);
        public override void Visit(SelectSetVariable node) => Add(node.Variable);
        public override void Visit(AssignmentSetClause node) => Add(node.Variable);
        public override void Visit(ExecuteStatement node) => Add(node.ExecuteSpecification.Variable);

        public override void Visit(ExecuteParameter node)
        {
            if (node.IsOutput) Add(node.ParameterValue as VariableReference);
        }

        public override void Visit(FetchCursorStatement node)
        {
            foreach (var variable in node.IntoVariables) Add(variable);
        }
    }
}

/// <summary>
/// Finds the items of a query that do not exist outside its script (variables, table variables, #temp tables, the effects of an
/// earlier statement), and the names of tables without a schema.
/// </summary>
internal sealed class StatementUses : TSqlFragmentVisitor
{
    /// <summary>The variables, in the sequence of the text.</summary>
    public List<string> Variables { get; } = new();
    public bool TableVariable { get; private set; }
    public bool TempTable { get; private set; }

    /// <summary>The query reads @@ROWCOUNT, @@IDENTITY or SCOPE_IDENTITY().</summary>
    public bool EarlierStatement { get; private set; }
    public HashSet<string> TablesWithoutSchema { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static StatementUses Of(TSqlFragment fragment)
    {
        var uses = new StatementUses();
        fragment.Accept(uses);
        return uses;
    }

    public override void Visit(GlobalVariableExpression node) =>
        EarlierStatement |= node.Name.ToUpperInvariant() is "@@ROWCOUNT" or "@@IDENTITY";

    public override void Visit(FunctionCall node) =>
        EarlierStatement |= node.FunctionName.Value.ToUpperInvariant() is "SCOPE_IDENTITY" or "ROWCOUNT_BIG";

    public override void Visit(VariableReference node)
    {
        if (!Variables.Contains(node.Name, StringComparer.OrdinalIgnoreCase)) Variables.Add(node.Name);
    }

    public override void Visit(VariableTableReference node) => TableVariable = true;

    public override void Visit(NamedTableReference node)
    {
        var name = node.SchemaObject.BaseIdentifier.Value;
        if (node.SchemaObject.SchemaIdentifier == null) TablesWithoutSchema.Add(name);
        TempTable |= name.StartsWith('#') && !name.StartsWith("##"); // other connections can read a ##global table
    }
}
