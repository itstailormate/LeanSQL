using System.Text.RegularExpressions;
using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Keeps the meaning of typed SQL when its block gets one more source. The canvas always writes the alias before a column, but typed SQL can
/// be without it: LEN(Name). If the new source also has a Name, SQL Server gives an error, or reads the incorrect one. Pure.
/// </summary>
internal static partial class TypedColumns
{
    /// <summary>The functions whose first value is a part of a date (DAY, YEAR). The parser reads it as a column.</summary>
    private static readonly HashSet<string> DateFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATENAME", "DATEPART", "DATETRUNC", "DATE_BUCKET"
    };

    /// <summary>
    /// Writes the alias before each typed column that the new source also has. If the app is not sure which source it belongs to, it only
    /// tells the user. Call this before the block gets the new source.
    /// </summary>
    /// <param name="added">The columns of the new source.</param>
    /// <param name="name">The name of the new source, for the user.</param>
    public static void WriteAliases(Query q, QueryBlock block, IEnumerable<string> added, string name, List<MergeNote> notes)
    {
        var columns = added.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (written, uncertain) = (new List<string>(), new List<string>());
        foreach (var text in QueryTexts.Of(q).ToList())
        {
            if (!text.IsWritten || text.Shape is not (SqlShape.Expression or SqlShape.Condition or SqlShape.Sort)) continue;
            if (text.Block is not { } own || !IsIn(own, block)) continue;
            SqlEdits.Change(text, (sql, before) =>
            {
                var edits = new List<SqlEdit>();
                foreach (var column in WithoutAlias(sql, before, columns))
                {
                    var (owner, isInside) = OwnerOf(column.Value, own, block);
                    if (isInside) continue;
                    if (owner == null)
                    {
                        uncertain.Add(column.Value);
                        continue;
                    }
                    var alias = SqlGenerator.Name(owner.Alias);
                    edits.Add(new SqlEdit(column.StartOffset - before.Length, 0, alias + "."));
                    written.Add($"{alias}.{column.Value}");
                }
                return edits;
            });
        }
        if (written.Count > 0)
            notes.Add(new MergeNote($"{name} has columns with the same name as your typed SQL. The SQL gets the alias: {Listed(written)}."));
        if (uncertain.Count > 0)
            notes.Add(new MergeNote($"Your typed SQL uses {Listed(uncertain)} without an alias, and {name} has that name too. SQL Server can " +
                                    "give an error, or read the wrong one. Write the alias before it.", IsWarning: true));
    }

    /// <summary>The names before a dot in typed SQL. A new source must not have one of them as its alias.</summary>
    public static IEnumerable<string> NamesBeforeDots(string sql) =>
        BeforeDot().Matches(sql).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);

    [GeneratedRegex(@"(?:\[([^\]]+)\]|([\p{L}_][\p{L}\p{N}_@#$]*))\s*\.")]
    private static partial Regex BeforeDot();

    private static string Listed(IEnumerable<string> names) => string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase));

    private static bool IsIn(QueryBlock? block, QueryBlock container)
    {
        while (block != null && block != container) block = block.Parent;
        return block != null;
    }

    /// <summary>
    /// The source that a column without an alias belongs to, from the block of the text to the block that gets the new source.
    /// <c>IsInside</c> is true if a block between them has it. Then the new source changes nothing.
    /// </summary>
    private static (BuilderTable? Owner, bool IsInside) OwnerOf(string column, QueryBlock own, QueryBlock block)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var b = own; ; b = b.Parent!)
        {
            var owners = b.Tables.Where(t => t.FindColumn(column) != null).ToList();
            if (b == block) return (owners is [var one] && !aliases.Contains(one.Alias) ? one : null, false);
            if (owners.Count > 0) return (null, true);
            if (!b.Tables.All(t => t.HasAllColumns)) return (null, false);
            aliases.UnionWith(b.Tables.Select(t => t.Alias)); // the same alias inside hides the source outside
        }
    }

    private static IReadOnlyList<Identifier> WithoutAlias(string sql, string before, IReadOnlySet<string> columns)
    {
        if (!columns.Any(c => sql.Contains(c, StringComparison.OrdinalIgnoreCase))) return Array.Empty<Identifier>(); // a fast look first
        var names = new Names();
        try { SqlImport.Parse(before + sql).Accept(names); }
        catch (ImportException) { return Array.Empty<Identifier>(); } // correct only with the text around it, for example "1 = 1) OR (2 = 2"
        return names.Found.Where(n => columns.Contains(n.Value)).ToList();
    }

    private sealed class Names : TSqlFragmentVisitor
    {
        private readonly HashSet<TSqlFragment> _dateParts = new();

        public List<Identifier> Found { get; } = new();

        /// <summary>A SELECT with its own FROM finds its columns there first.</summary>
        public override void ExplicitVisit(QuerySpecification node)
        {
            if (node.FromClause == null) base.ExplicitVisit(node);
        }

        public override void Visit(FunctionCall node)
        {
            if (node.Parameters.Count > 0 && DateFunctions.Contains(node.FunctionName.Value)) _dateParts.Add(node.Parameters[0]);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.MultiPartIdentifier?.Identifiers is [var column] && !_dateParts.Contains(node)) Found.Add(column);
        }
    }
}
