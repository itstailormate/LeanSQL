using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The SELECT that gives a query its column names. Pure.</summary>
internal static class SelectColumns
{
    /// <summary>The first SELECT of a UNION, EXCEPT or INTERSECT, or the SELECT itself. The result has its column names.</summary>
    public static QuerySpecification? FirstSelect(QueryExpression? query) => query switch
    {
        BinaryQueryExpression both => FirstSelect(both.FirstQueryExpression),
        QueryParenthesisExpression inner => FirstSelect(inner.QueryExpression),
        _ => query as QuerySpecification
    };

    /// <summary>The name of a column: its AS name, or the name of the column that it shows. Null for * and for a value without a name.</summary>
    public static string? NameOf(SelectElement element) => element switch
    {
        SelectScalarExpression { ColumnName: { } alias } => alias.Value,
        SelectScalarExpression { Expression: ColumnReferenceExpression { ColumnType: ColumnType.Regular } c } =>
            c.MultiPartIdentifier.Identifiers[^1].Value,
        _ => null
    };
}
