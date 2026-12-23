using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Finds the names in a SQL that have a different meaning in a different database, because they do not tell their database: tables,
/// functions and types. Pure.
/// </summary>
internal sealed class DatabaseNames : TSqlFragmentVisitor
{
    /// <summary>These functions of a column look the same as a function with a schema: r.Payload.value(…).</summary>
    private static readonly HashSet<string> XmlMethods = new(StringComparer.OrdinalIgnoreCase) { "value", "query", "exist" };

    private readonly IReadOnlySet<string> _ctes;
    private string? _found;

    private DatabaseNames(IReadOnlySet<string> ctes) => _ctes = ctes;

    /// <summary>The first name without its database. Null if there is none.</summary>
    /// <param name="ctes">The names that are CTEs, not tables.</param>
    public static string? FirstIn(string sql, IReadOnlySet<string> ctes)
    {
        var names = new DatabaseNames(ctes);
        SqlImport.Parse(sql).Accept(names);
        return names._found;
    }

    public override void Visit(NamedTableReference node)
    {
        var name = node.SchemaObject;
        var table = name.BaseIdentifier.Value;
        var isLocal = name.SchemaIdentifier == null && (table.StartsWith('#') || _ctes.Contains(table));
        if (!isLocal) Check(name);
    }

    public override void Visit(SchemaObjectFunctionTableReference node)
    {
        // A function without a schema is a function of SQL Server, for example STRING_SPLIT.
        if (node.SchemaObject.SchemaIdentifier != null && !CallReader.IsXmlNodes(node.SchemaObject)) Check(node.SchemaObject);
    }

    public override void Visit(FunctionCall node)
    {
        var name = node.FunctionName.Value;
        if (node.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { Count: 1 } before } && !XmlMethods.Contains(name))
            _found ??= $"{before[0].Value}.{name}";
    }

    /// <summary>A type with a schema is a type of the database. It cannot have the name of a database.</summary>
    public override void Visit(UserDataTypeReference node)
    {
        if (node.Name.SchemaIdentifier != null) _found ??= Text(node.Name);
    }

    private void Check(SchemaObjectName name)
    {
        if (name.DatabaseIdentifier == null) _found ??= Text(name);
    }

    private static string Text(SchemaObjectName name) => string.Join(".", name.Identifiers.Select(i => i.Value));
}
