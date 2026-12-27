using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The column references in a piece of SQL.</summary>
internal class ColumnUses : TSqlFragmentVisitor
{
    public List<ColumnReferenceExpression> Found { get; } = new();

    public override void Visit(FunctionCall node)
    {
        // x.value('…', 'int') of an XML column, or o.Geo.STBuffer(10): the parser gives the column as the target of the method, not
        // as a column. A target with one name can also be a schema (dbo.F). Thus, only the XML methods count for it.
        if (node.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier: { } target } &&
            (target.Identifiers.Count > 1 || node.FunctionName.Value is "value" or "query" or "exist"))
            Found.Add(new ColumnReferenceExpression { MultiPartIdentifier = target });
    }

    public override void Visit(ColumnReferenceExpression node) => Found.Add(node);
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
