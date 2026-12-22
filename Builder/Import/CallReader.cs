using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>
/// Reads the right side of an APPLY as a <see cref="SourceCall"/>. The import and the APPLY dialog use it. Pure.
/// </summary>
internal static partial class CallReader
{
    /// <summary>
    /// The call and its columns. Columns is null if only the catalog knows them (a table function). The result is null if the
    /// builder cannot show the call. Then <paramref name="reason"/> tells why.
    /// </summary>
    /// <param name="resolve">The source column of a column reference. Null if there is no such source.</param>
    public static (SourceCall Call, IReadOnlyList<BuilderColumn>? Columns)? Read(TableReference reference, string sql,
        Func<ColumnReferenceExpression, ColumnRef?> resolve, out string reason)
    {
        reason = "it uses APPLY with something other than OPENJSON, STRING_SPLIT, VALUES, a table function or a SELECT";
        if (Describe(reference, sql) is not { } described) return null;
        if (reference is not TableReferenceWithAlias { Alias: { } alias })
        {
            reason = "it uses APPLY with a call that has no alias";
            return null;
        }

        var uses = new ColumnUses();
        reference.Accept(uses);
        if (uses.HasInnerSelect)
        {
            reason = $"the call of {alias.Value} has a SELECT in it";
            return null;
        }

        var (start, end) = Range(reference, alias);
        var clean = Cleaner(reference, alias, sql[start..end]);
        var parts = new List<CallPart>();
        var at = start;
        foreach (var use in uses.Found.OrderBy(u => NameOf(u).StartOffset))
        {
            var name = NameOf(use); // only the name changes: a COLLATE after it stays
            if (resolve(use) is not { } column)
            {
                reason = $"the call of {alias.Value} uses {TextOf(name, sql)}, which is not a column of a source before it";
                return null;
            }
            if (name.StartOffset > at) parts.Add(new CallPart(clean(sql[at..name.StartOffset])));
            parts.Add(new CallPart(TextOf(name, sql), column));
            at = name.StartOffset + name.FragmentLength;
        }
        if (at < end) parts.Add(new CallPart(clean(sql[at..end])));

        var names = (reference as TableReferenceWithAliasAndColumns)?.Columns.Select(c => c.Value).ToList() ?? new List<string>();
        var columns = names.Count > 0
            ? names.Select(n => new BuilderColumn { Name = n, Type = "" }).ToList()
            : described.Columns;
        return (new SourceCall(described.Name, parts, names), columns);
    }

    /// <summary>The database, schema and name of a table function. Null for the other calls.</summary>
    public static (string? Database, string Schema, string Name)? FunctionOf(TableReference reference)
    {
        if (reference is not SchemaObjectFunctionTableReference { SchemaObject: { } o }) return null;
        return (o.DatabaseIdentifier?.Value, o.SchemaIdentifier?.Value ?? "dbo", o.BaseIdentifier.Value);
    }

    /// <summary>
    /// "x.nodes('…')" of an XML column. The parser gives it as a table function with the name x.nodes. The names of the XML
    /// methods are case-sensitive.
    /// </summary>
    public static bool IsXmlNodes(SchemaObjectName name) => name.BaseIdentifier.Value == "nodes";

    /// <summary>
    /// A column reference as a column of one of the <paramref name="sources"/>: by alias, or by the only source that has the
    /// column. If <paramref name="guess"/> is true, a name that no source has is a column of the only source.
    /// </summary>
    public static ColumnRef? Resolve(ColumnReferenceExpression use, IReadOnlyList<BuilderTable> sources, bool guess)
    {
        if (use.ColumnType != ColumnType.Regular || use.MultiPartIdentifier?.Identifiers is not { Count: > 0 } ids) return null;
        var name = ids[^1].Value;
        BuilderTable? source;
        if (ids.Count >= 2) source = sources.FirstOrDefault(t => Same(t.Alias, ids[^2].Value));
        else
        {
            var having = sources.Where(t => t.Columns.Any(c => Same(c.Name, name))).ToList();
            source = having.Count == 1 ? having[0] : having.Count == 0 && guess && sources.Count == 1 ? sources[0] : null;
        }
        return source == null ? null : new ColumnRef(source, source.Columns.FirstOrDefault(c => Same(c.Name, name))?.Name ?? name);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── kinds of calls ─────────────────────────────

    /// <summary>The name for the box, and the columns that the call itself gives.</summary>
    private static (string Name, IReadOnlyList<BuilderColumn>? Columns)? Describe(TableReference reference, string sql)
    {
        switch (reference)
        {
            case OpenJsonTableReference { SchemaDeclarationItems: { Count: > 0 } items }:
                return ("OPENJSON", items.Select(i => new BuilderColumn
                {
                    Name = i.ColumnDefinition.ColumnIdentifier.Value,
                    Type = Spaces().Replace(TextOf(i.ColumnDefinition.DataType, sql), "").ToLowerInvariant()
                }).ToList());

            case OpenJsonTableReference:
                return ("OPENJSON", Columns(("key", "nvarchar(4000)"), ("value", "nvarchar(max)"), ("type", "int")));

            case GlobalFunctionTableReference split when Same(split.Name.Value, "STRING_SPLIT"):
                return ("STRING_SPLIT", split.Parameters.Count > 2 && split.Parameters[2] is not (IntegerLiteral { Value: "0" } or NullLiteral)
                    ? Columns(("value", "nvarchar"), ("ordinal", "bigint"))
                    : Columns(("value", "nvarchar")));

            case SchemaObjectFunctionTableReference { SchemaObject: { ServerIdentifier: null } o } when !IsXmlNodes(o):
                return (string.Join(".", o.Identifiers.Select(i => i.Value)), null);

            case InlineDerivedTable { Columns.Count: > 0 }:
                return ("VALUES", null); // the names after the alias are its columns

            default:
                return null;
        }
    }

    private static IReadOnlyList<BuilderColumn> Columns(params (string Name, string Type)[] columns) =>
        columns.Select(c => new BuilderColumn { Name = c.Name, Type = c.Type }).ToList();

    // ───────────────────────────── text ─────────────────────────────

    private static TSqlFragment NameOf(ColumnReferenceExpression use) => use.MultiPartIdentifier ?? (TSqlFragment)use;

    private static string TextOf(TSqlFragment f, string sql) => sql.Substring(f.StartOffset, f.FragmentLength);

    /// <summary>The position of the call, without "AS alias" and without the comments before it.</summary>
    private static (int Start, int End) Range(TableReference reference, Identifier alias)
    {
        var tokens = reference.ScriptTokenStream;
        var i = alias.FirstTokenIndex - 1;
        while (tokens[i].TokenType is TSqlTokenType.As or TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment
               or TSqlTokenType.MultilineComment) i--;
        return (reference.StartOffset, tokens[i].Offset + tokens[i].Text.Length);
    }

    /// <summary>
    /// Removes the indentation that all the lines after the first line have. The generator indents a CTE or a subselect. Without
    /// this step, the indentation gets larger each time the user opens the query. If a text literal has more than one line,
    /// the text does not change.
    /// </summary>
    private static Func<string, string> Cleaner(TableReference reference, Identifier alias, string call)
    {
        for (var i = reference.FirstTokenIndex; i < alias.FirstTokenIndex; i++)
        {
            var token = reference.ScriptTokenStream[i];
            if (token.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral && token.Text.Contains('\n'))
                return part => part;
        }

        var lines = call.ReplaceLineEndings("\n").Split('\n').Skip(1).Where(line => line.Trim().Length > 0).ToList();
        var indent = lines.Count == 0 ? 0 : lines.Min(line => line.Length - line.TrimStart(' ').Length);
        var pattern = new Regex("\n {0," + indent + "}");
        return part => pattern.Replace(part.ReplaceLineEndings("\n"), "\n");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>
/// The column references in a call or in one SELECT, without the SELECTs in it. Date parts, for example the
/// "day" of DATEADD(day, …), are not columns, but the parser gives them as columns.
/// </summary>
/// <param name="select">The SELECT to read. If this is null, each SELECT is an inner SELECT.</param>
internal sealed class ColumnUses(QuerySpecification? select = null) : TSqlFragmentVisitor
{
    private static readonly HashSet<string> DateFunctions = new(StringComparer.OrdinalIgnoreCase)
        { "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATENAME", "DATEPART", "DATETRUNC", "DATE_BUCKET" };

    private readonly HashSet<TSqlFragment> _dateParts = new();

    public List<ColumnReferenceExpression> Found { get; } = new();

    public bool HasInnerSelect { get; private set; }

    public override void ExplicitVisit(QuerySpecification node)
    {
        if (node == select) base.ExplicitVisit(node);
        else HasInnerSelect = true;
    }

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
