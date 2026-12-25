using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Services;

/// <summary>
/// The only place that uses the T-SQL parser of Microsoft (ScriptDom). The parser, and all code that reads its tree, go one level deeper
/// for each UNION, OR, bracket or call in a call. .NET cannot catch a stack that is full: it ends the app. Thus, the work with a tree is
/// done on a large stack. A tree can leave that stack only if <see cref="IsTooDeep"/> is false.
/// </summary>
public static class ScriptParser
{
    /// <summary>The levels of one kind, for example the parts of a UNION. Nobody can work with more of them on a canvas.</summary>
    private const int MaxLevels = 1_000;

    /// <summary>For tables, the limit of SQL Server. A subselect is one too, because it needs the stack of many other levels.</summary>
    private const int MaxTables = 256;

    /// <summary>The levels of all kinds together. The normal stack of the app has space for approximately two times this number.</summary>
    private const int MaxTotal = 2_500;

    private static TSqlParser NewParser() => new TSql170Parser(initialQuotedIdentifiers: true);

    /// <summary>
    /// Parses a script and reads its tree, both on a large stack. The tree is null if the parser cannot make one. If there are errors, it can
    /// have only a part of the script.
    /// </summary>
    public static T Read<T>(string sql, Func<TSqlScript?, IList<ParseError>, T> read) => LargeStack.Run(sql, () =>
    {
        var tree = NewParser().Parse(new StringReader(sql), out var errors);
        return read(tree as TSqlScript, errors);
    });

    /// <summary>The words of a text, also the spaces and comments. There is no tree, thus a text of any depth is safe.</summary>
    public static IList<TSqlParserToken> Tokens(string sql, out IList<ParseError> errors) =>
        NewParser().GetTokenStream(new StringReader(sql), out errors) ?? Array.Empty<TSqlParserToken>();

    /// <summary>
    /// True if a condition is "a OR b" at its top level. With AND beside it, it needs brackets. False if the condition does not parse,
    /// for example because the user still types it.
    /// </summary>
    public static bool IsOr(string condition) =>
        condition.Contains("OR", StringComparison.OrdinalIgnoreCase) && // most conditions do not need the parser
        Read($"SELECT 1 WHERE {condition}", (tree, errors) => errors.Count == 0 &&
            tree?.Batches.SelectMany(b => b.Statements).FirstOrDefault() is SelectStatement
            {
                QueryExpression: QuerySpecification
                {
                    WhereClause.SearchCondition: BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or }
                }
            });

    /// <summary>
    /// True if too many queries, conditions, values, tables or statements are in each other. A chain also counts: the tree of
    /// "a OR b OR c" is ((a OR b) OR c). Call this only on the large stack.
    /// </summary>
    public static bool IsTooDeep(TSqlFragment tree)
    {
        var levels = new Levels();
        tree.Accept(levels);
        return levels.TooMany;
    }

    private enum Kind { Query, Condition, Value, Table, Statement }

    /// <summary>Counts the levels of each kind. The visitor comes to the outer item first, and it does not tell when it leaves an item.</summary>
    private sealed class Levels : TSqlFragmentVisitor
    {
        private readonly Stack<(TSqlFragment Node, Kind Kind)> _around = new();
        private readonly int[] _levels = new int[Enum.GetValues<Kind>().Length];

        public bool TooMany { get; private set; }

        public override void Visit(QueryExpression node) => Enter(node, Kind.Query);
        public override void Visit(BooleanExpression node) => Enter(node, Kind.Condition);
        public override void Visit(ScalarExpression node) => Enter(node, Kind.Value);
        public override void Visit(TableReference node) => Enter(node, Kind.Table);
        public override void Visit(ScalarSubquery node) => Enter(node, Kind.Table); // also the subselect of an EXISTS or an IN
        public override void Visit(TSqlStatement node) => Enter(node, Kind.Statement);

        private void Enter(TSqlFragment node, Kind kind)
        {
            while (_around.TryPeek(out var outer) && !Contains(outer.Node, node)) _levels[(int)_around.Pop().Kind]--;
            _around.Push((node, kind));
            TooMany |= ++_levels[(int)kind] > (kind == Kind.Table ? MaxTables : MaxLevels) || _around.Count > MaxTotal;
        }

        private static bool Contains(TSqlFragment outer, TSqlFragment inner) =>
            inner.StartOffset >= outer.StartOffset && inner.StartOffset + inner.FragmentLength <= outer.StartOffset + outer.FragmentLength;
    }
}
