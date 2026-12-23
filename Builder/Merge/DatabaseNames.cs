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
    /// The methods of a column (xml, hierarchyid, geography, geometry). They look the same as a function with a schema: Payload.value(…).
    /// In these names, upper case and lower case are different.
    /// </summary>
    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal)
    {
        "value", "query", "exist", "nodes",
        "ToString", "GetAncestor", "GetDescendant", "GetLevel", "GetReparentedValue", "IsDescendantOf",
        "AsBinaryZM", "AsGml", "AsTextZM", "BufferWithCurves", "BufferWithTolerance", "CurveToLineWithTolerance", "EnvelopeAngle",
        "EnvelopeCenter", "Filter", "InstanceOf", "IsNull", "IsValidDetailed", "MakeValid", "MinDbCompatibilityLevel", "NumRings", "Reduce",
        "ReorientObject", "RingN", "ShortestLineTo",
        "STArea", "STAsBinary", "STAsText", "STBoundary", "STBuffer", "STCentroid", "STContains", "STConvexHull", "STCrosses", "STCurveN",
        "STCurveToLine", "STDifference", "STDimension", "STDisjoint", "STDistance", "STEndPoint", "STEndpoint", "STEnvelope", "STEquals",
        "STExteriorRing", "STGeometryN", "STGeometryType", "STInteriorRingN", "STIntersection", "STIntersects", "STIsClosed", "STIsEmpty",
        "STIsRing", "STIsSimple", "STIsValid", "STLength", "STNumCurves", "STNumGeometries", "STNumInteriorRing", "STNumPoints",
        "STOverlaps", "STPointN", "STPointOnSurface", "STRelate", "STStartPoint", "STSymDifference", "STTouches", "STUnion", "STWithin"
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

    /// <summary>The table functions of SQL Server. All other ones without a schema are functions of the database.</summary>
    private static readonly HashSet<string> TableFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "STRING_SPLIT", "GENERATE_SERIES", "OPENJSON", "REGEXP_MATCHES", "REGEXP_SPLIT_TO_TABLE", "AI_GENERATE_CHUNKS"
    };

    /// <summary>These types have no schema, but the parser reads them as types of the user.</summary>
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        "sysname", "geography", "geometry", "hierarchyid", "json", "vector"
    };

    private readonly IReadOnlySet<string> _ctes;
    private readonly IReadOnlySet<string> _schemas;
    private readonly HashSet<SchemaObjectName> _columns = new(); // x.Payload.nodes(…) has the form of a name of the database
    private string? _found;

    private DatabaseNames(IReadOnlySet<string> ctes, IReadOnlySet<string> schemas) => (_ctes, _schemas) = (ctes, schemas);

    /// <summary>The first name that depends on the current database. Null if there is none.</summary>
    /// <param name="ctes">The names that are CTEs, not tables.</param>
    /// <param name="schemas">The names that are certainly schemas: <see cref="SchemasIn"/>.</param>
    public static string? FirstIn(string sql, IReadOnlySet<string> ctes, IReadOnlySet<string> schemas)
    {
        var names = new DatabaseNames(ctes, schemas);
        SqlImport.Parse(sql).Accept(names);
        return names._found;
    }

    /// <summary>The schemas that the tables and functions in FROM tell, and the schemas that each database has.</summary>
    public static IReadOnlySet<string> SchemasIn(string sql)
    {
        var schemas = new Schemas();
        SqlImport.Parse(sql).Accept(schemas);
        return schemas.Found;
    }

    /// <summary>
    /// The schema before a function of the user: dbo in dbo.IsLate(…). Null for all other functions. A name such as "value" is a method of a
    /// column, but not if the name before it is a schema.
    /// </summary>
    public static Identifier? SchemaOf(FunctionCall call, IReadOnlySet<string> schemas) =>
        call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [var before] } &&
        (!Methods.Contains(call.FunctionName.Value) || schemas.Contains(before.Value))
            ? before
            : null;

    public override void Visit(NamedTableReference node)
    {
        var name = node.SchemaObject;
        var table = name.BaseIdentifier.Value;
        if (name.SchemaIdentifier == null && name.DatabaseIdentifier == null && !table.StartsWith('#') && !_ctes.Contains(table)) _found ??= table;
    }

    public override void Visit(SchemaObjectFunctionTableReference node)
    {
        var name = node.SchemaObject;
        if (CallReader.IsXmlNodes(name)) _columns.Add(name);
        else if (name.SchemaIdentifier == null && !TableFunctions.Contains(name.BaseIdentifier.Value)) _found ??= name.BaseIdentifier.Value;
    }

    public override void Visit(FullTextTableReference node) => CheckTable(node.TableName);

    public override void Visit(SemanticTableReference node) => CheckTable(node.TableName);

    /// <summary>All names with a schema: tables, functions, sequences and types. A type cannot have the name of a database.</summary>
    public override void Visit(SchemaObjectName node)
    {
        if (node.SchemaIdentifier != null && node.DatabaseIdentifier == null && !_columns.Contains(node)) _found ??= Text(node);
    }

    public override void Visit(NextValueForExpression node) => CheckTable(node.SequenceName);

    public override void Visit(FunctionCall node)
    {
        var name = node.FunctionName.Value;
        if (SchemaOf(node, _schemas) is { } schema) _found ??= $"{schema.Value}.{name}";
        else if (node.CallTarget == null && OfCurrentDatabase.Contains(name)) _found ??= name;
    }

    public override void Visit(UserDataTypeReference node)
    {
        if (node.Name.SchemaIdentifier == null && !Types.Contains(node.Name.BaseIdentifier.Value)) _found ??= node.Name.BaseIdentifier.Value;
    }

    /// <summary>A name that must tell its database. The method for all names finds the ones with a schema.</summary>
    private void CheckTable(SchemaObjectName name)
    {
        if (name.SchemaIdentifier == null && name.DatabaseIdentifier == null) _found ??= name.BaseIdentifier.Value;
    }

    private static string Text(SchemaObjectName name) => string.Join(".", name.Identifiers.Select(i => i.Value));

    private sealed class Schemas : TSqlFragmentVisitor
    {
        public HashSet<string> Found { get; } = new(StringComparer.OrdinalIgnoreCase) { "dbo", "sys" };

        public override void Visit(NamedTableReference node) => Add(node.SchemaObject);

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (!CallReader.IsXmlNodes(node.SchemaObject)) Add(node.SchemaObject);
        }

        private void Add(SchemaObjectName name)
        {
            if (name.SchemaIdentifier is { Value.Length: > 0 } schema) Found.Add(schema.Value);
        }
    }
}
