using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>The name of a table function. Database is null if the SQL does not give it.</summary>
public sealed record FunctionName(string? Database, string Schema, string Name);

/// <summary>
/// The right side of an APPLY, as the parser gives it. <paramref name="Columns"/> is null if only the catalog knows them. Then
/// <paramref name="Function"/> is the function to look for.
/// </summary>
public sealed record ParsedCall(SourceCall Call, IReadOnlyList<BuilderColumn>? Columns, FunctionName? Function);

/// <summary>
/// Reads the right side of an APPLY as a <see cref="SourceCall"/>. The import and the APPLY dialog use it. Pure.
/// </summary>
internal static partial class CallReader
{
    /// <summary>
    /// The call, or null if the builder cannot show it. Then <paramref name="reason"/> tells why.
    /// </summary>
    /// <param name="scope">The sources that the call can read.</param>
    public static ParsedCall? Read(TableReference reference, string sql, Scope scope, out string reason)
    {
        reason = "it uses APPLY with something other than OPENJSON, STRING_SPLIT, VALUES, a table function or a SELECT";
        if (Describe(reference, sql) is not { } described) return null;
        if (reference is not TableReferenceWithAlias { Alias: { } alias })
        {
            reason = "it uses APPLY with a call that has no alias";
            return null;
        }

        var uses = new OwnColumnUses(select: null);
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
            if (scope.Column(use, ignoreCollation: true) is not { } column)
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
        return new ParsedCall(new SourceCall(described.Name, parts, names), columns, FunctionOf(reference));
    }

    private static FunctionName? FunctionOf(TableReference reference) =>
        reference is SchemaObjectFunctionTableReference { SchemaObject: { } o }
            ? new FunctionName(o.DatabaseIdentifier?.Value, o.SchemaIdentifier?.Value ?? "dbo", o.BaseIdentifier.Value)
            : null;

    /// <summary>
    /// "x.nodes('…')" of an XML column. The parser gives it as a table function with the name x.nodes. The names of the XML
    /// methods are case-sensitive.
    /// </summary>
    public static bool IsXmlNodes(SchemaObjectName name) => name.BaseIdentifier.Value == "nodes";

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

            case GlobalFunctionTableReference split when split.Name.Value.Equals("STRING_SPLIT", StringComparison.OrdinalIgnoreCase):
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
