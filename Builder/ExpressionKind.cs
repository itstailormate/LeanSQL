using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder;

/// <summary>What a grouped query does with the SQL of a calculated column.</summary>
internal enum ExpressionKind
{
    /// <summary>Only literals and variables: 'Order', 2 * 3, NULL, @x. SQL Server does not permit it in a GROUP BY.</summary>
    Constant,

    /// <summary>It uses a column. The query must group by it.</summary>
    Value,

    /// <summary>It has an aggregate: 100.0 * SUM(o.Total) / COUNT(*). Thus, the query is grouped.</summary>
    Aggregate,

    /// <summary>A window function, a subselect, or a function without a column (GETDATE()). It cannot be in a GROUP BY either.</summary>
    Other
}

internal static class ExpressionKinds
{
    private static readonly HashSet<string> Aggregates = new(StringComparer.OrdinalIgnoreCase)
    {
        "AVG", "COUNT", "COUNT_BIG", "SUM", "MIN", "MAX", "STDEV", "STDEVP", "VAR", "VARP", "STRING_AGG", "CHECKSUM_AGG",
        "APPROX_COUNT_DISTINCT", "APPROX_PERCENTILE_CONT", "APPROX_PERCENTILE_DISC", "GROUPING", "GROUPING_ID", "PRODUCT",
        "JSON_ARRAYAGG", "JSON_OBJECTAGG"
    };

    /// <summary>The first argument of these is a word (year), but the parser gives it as a column.</summary>
    private static readonly HashSet<string> WithDatePart = new(StringComparer.OrdinalIgnoreCase)
        { "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATENAME", "DATEPART", "DATETRUNC", "DATE_BUCKET" };

    /// <summary>SQL that does not parse, for example because the user still types it, is a <see cref="ExpressionKind.Value"/>.</summary>
    public static ExpressionKind Of(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return ExpressionKind.Constant;
        return ScriptParser.Read($"SELECT {expression}", (tree, errors) =>
        {
            if (errors.Count > 0 || tree?.Batches is not [{ Statements: [SelectStatement { QueryExpression: QuerySpecification select }] }])
                return ExpressionKind.Value;
            var parts = new Parts();
            foreach (var element in select.SelectElements) element.Accept(parts);
            return parts.Kind;
        });
    }

    private sealed class Parts : TSqlFragmentVisitor
    {
        private bool _aggregate, _other, _function, _column;

        public ExpressionKind Kind => _aggregate ? ExpressionKind.Aggregate
            : _other ? ExpressionKind.Other
            : _column ? ExpressionKind.Value
            : _function ? ExpressionKind.Other
            : ExpressionKind.Constant;

        public override void ExplicitVisit(FunctionCall node)
        {
            var name = node.FunctionName.Value;
            _function = true;
            if (node.OverClause != null) _other = true;
            else if (node.CallTarget == null && Aggregates.Contains(name)) _aggregate = true;
            if (node.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers.Count: > 1 }) _column = true; // o.Geo.STBuffer(10)

            var datePart = node.CallTarget == null && WithDatePart.Contains(name);
            foreach (var argument in node.Parameters.Skip(datePart ? 1 : 0)) argument.Accept(this);
        }

        public override void ExplicitVisit(ScalarSubquery node) => _other = true; // the columns and aggregates in it are its own
        public override void Visit(ParameterlessCall node) => _function = true;   // CURRENT_TIMESTAMP
        public override void Visit(NextValueForExpression node) => _other = true;
        public override void Visit(ColumnReferenceExpression node) => _column = true;
    }
}
