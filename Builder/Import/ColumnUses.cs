using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// The column references in a piece of SQL. Date parts, for example the "day" of DATEADD(day, …), are not columns, but the parser
/// gives them as columns.
/// </summary>
internal class ColumnUses : TSqlFragmentVisitor
{
    private static readonly HashSet<string> DateFunctions = new(StringComparer.OrdinalIgnoreCase)
        { "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATENAME", "DATEPART", "DATETRUNC", "DATE_BUCKET" };

    private readonly HashSet<TSqlFragment> _dateParts = new();

    public List<ColumnReferenceExpression> Found { get; } = new();

    public override void Visit(FunctionCall node)
    {
        if (node.Parameters.Count > 0 && DateFunctions.Contains(node.FunctionName.Value)) _dateParts.Add(node.Parameters[0]);

        // x.value('…', 'int') of an XML column, or o.Geo.STBuffer(10): the parser gives the column as the target of the method, not
        // as a column. A target with one name can also be a schema (dbo.F). Thus, only the XML methods count for it.
        if (node.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier: { } target } &&
            (target.Identifiers.Count > 1 || node.FunctionName.Value is "value" or "query" or "exist"))
            Found.Add(new ColumnReferenceExpression { MultiPartIdentifier = target });
    }

    public override void Visit(ColumnReferenceExpression node)
    {
        if (!_dateParts.Contains(node)) Found.Add(node);
    }
}

/// <summary>The column references of a call or of one SELECT, without the SELECTs in it.</summary>
/// <param name="select">The SELECT to read. Null for a call: each SELECT in it is an inner SELECT.</param>
internal sealed class OwnColumnUses(QuerySpecification? select) : ColumnUses
{
    public bool HasInnerSelect { get; private set; }

    public override void ExplicitVisit(QuerySpecification node)
    {
        if (node == select) base.ExplicitVisit(node);
        else HasInnerSelect = true;
    }
}
