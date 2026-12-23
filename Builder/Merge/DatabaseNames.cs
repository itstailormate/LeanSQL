using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Finds the names in a SQL that have a different meaning in a different database: names that do not tell their database, types, and
/// functions that look in the current database. Pure.
/// </summary>
internal sealed class DatabaseNames : TSqlFragmentVisitor
{
    /// <summary>
    /// The methods of a column (xml, hierarchyid, geography). They look the same as a function with a schema: Payload.value(…). The
    /// other methods of geography start with ST.
    /// </summary>
    private static readonly HashSet<string> Methods = new(StringComparer.OrdinalIgnoreCase)
    {
        "value", "query", "exist", "ToString", "GetAncestor", "GetDescendant", "GetLevel", "IsDescendantOf", "GetReparentedValue",
        "AsTextZM", "AsGml", "BufferWithTolerance", "BufferWithCurves", "CurveToLineWithTolerance", "EnvelopeAngle", "EnvelopeCenter",
        "Filter", "InstanceOf", "IsNull", "IsValidDetailed", "MakeValid", "MinDbCompatibilityLevel", "NumRings", "ReorientObject",
        "RingN", "ShortestLineTo", "AsBinaryZM"
    };

    /// <summary>These functions use the current database. In a different one, they return a different value without an error.</summary>
    private static readonly HashSet<string> OfCurrentDatabase = new(StringComparer.OrdinalIgnoreCase)
    {
        "OBJECT_ID", "OBJECT_NAME", "OBJECT_SCHEMA_NAME", "OBJECT_DEFINITION", "OBJECTPROPERTY", "OBJECTPROPERTYEX", "COLUMNPROPERTY",
        "COL_LENGTH", "COL_NAME", "INDEX_COL", "INDEXPROPERTY", "INDEXKEY_PROPERTY", "STATS_DATE", "TYPE_ID", "TYPE_NAME", "TYPEPROPERTY",
        "SCHEMA_ID", "SCHEMA_NAME", "DB_ID", "DB_NAME", "DATABASE_PRINCIPAL_ID", "USER_ID", "USER_NAME", "IS_MEMBER", "IS_ROLEMEMBER",
        "HAS_PERMS_BY_NAME", "IDENT_CURRENT", "IDENT_SEED", "IDENT_INCR", "FILE_ID", "FILE_IDEX", "FILE_NAME", "FILEPROPERTY",
        "FILEGROUP_ID", "FILEGROUP_NAME", "FILEGROUPPROPERTY", "FULLTEXTCATALOGPROPERTY"
    };

    private readonly IReadOnlySet<string> _ctes;
    private string? _found;

    private DatabaseNames(IReadOnlySet<string> ctes) => _ctes = ctes;

    /// <summary>The first name that depends on the current database. Null if there is none.</summary>
    /// <param name="ctes">The names that are CTEs, not tables.</param>
    public static string? FirstIn(string sql, IReadOnlySet<string> ctes)
    {
        var names = new DatabaseNames(ctes);
        SqlImport.Parse(sql).Accept(names);
        return names._found;
    }

    /// <summary>The schema before a function of the user: dbo in dbo.IsLate(…). Null for all other functions.</summary>
    public static Identifier? SchemaOf(FunctionCall call)
    {
        var name = call.FunctionName.Value;
        return call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { Count: 1 } before } &&
               !Methods.Contains(name) && !name.StartsWith("ST", StringComparison.Ordinal)
            ? before[0]
            : null;
    }

    public override void Visit(NamedTableReference node)
    {
        var name = node.SchemaObject;
        var table = name.BaseIdentifier.Value;
        var isLocal = name.SchemaIdentifier == null && name.DatabaseIdentifier == null && (table.StartsWith('#') || _ctes.Contains(table));
        if (!isLocal) Check(name);
    }

    public override void Visit(SchemaObjectFunctionTableReference node)
    {
        // A function without a schema is a function of SQL Server, for example STRING_SPLIT.
        if (node.SchemaObject.SchemaIdentifier != null && !CallReader.IsXmlNodes(node.SchemaObject)) Check(node.SchemaObject);
    }

    public override void Visit(NextValueForExpression node) => Check(node.SequenceName);

    public override void Visit(FunctionCall node)
    {
        var name = node.FunctionName.Value;
        if (SchemaOf(node) is { } schema) _found ??= $"{schema.Value}.{name}";
        else if (node.CallTarget == null && OfCurrentDatabase.Contains(name)) _found ??= name;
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
