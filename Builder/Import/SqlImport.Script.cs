using System.Text.RegularExpressions;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>A query from a script, with the variables that it needs.</summary>
public sealed record ScriptQuery(string Sql)
{
    /// <summary>The variables that the query does not use, and whose value needs a part of the script that is not in the SQL.</summary>
    public IReadOnlySet<string> LeftOutValues { get; init; } = new HashSet<string>();

    /// <summary>Statements that can change the result, and that a Visual Query cannot hold (SET DATEFORMAT dmy).</summary>
    public IReadOnlyList<string> LeftOutStatements { get; init; } = Array.Empty<string>();

    /// <summary>The database of the last USE before the query. Null if there is no USE: then it is the database of the tab.</summary>
    public string? Database { get; init; }
}

/// <summary>Takes the query to open out of a script: the SELECT, with the variables that it needs.</summary>
public static partial class SqlImport
{
    /// <summary>A statement of a script. <c>Leading</c> is the text between it and the statement before it, usually comments.</summary>
    private sealed record Piece(TSqlStatement Statement, string Text, string Leading, int End, int Batch)
    {
        public bool SetsVariables => VariableStatements.SetsVariables(Statement);
        public bool IsQuery => Statement is SelectStatement && !SetsVariables;

        /// <summary>The text without a semicolon at the end.</summary>
        public string Bare => Text.TrimEnd().TrimEnd(';');
    }

    /// <summary>
    /// The selection, or the statement at the cursor (or the last statement before it) if <paramref name="length"/> is 0. The
    /// DECLARE and SET statements above it in the same batch come with it, and also the comments above them. The builder writes its
    /// layout line in these comments. The last USE before the query gives its database, also from an earlier batch.
    /// </summary>
    /// <exception cref="ImportException">The query cannot run without a different statement of the script.</exception>
    public static ScriptQuery QueryAt(string script, int start, int length) =>
        LargeStack.Run(script, () => length > 0 ? Selected(script, start, length) : AtCursor(script, start));

    private static ScriptQuery AtCursor(string script, int caret)
    {
        var pieces = PiecesOf(script);
        if (pieces.Count == 0) throw new ImportException("There's no query here to open.");
        var index = Math.Max(0, pieces.FindLastIndex(p => p.Statement.StartOffset <= caret));
        // The cursor is on a DECLARE or SET: the user means the query below it.
        while (pieces[index].SetsVariables && index + 1 < pieces.Count && pieces[index + 1].Batch == pieces[index].Batch) index++;

        var at = pieces[index];
        return at.IsQuery
            ? InSession(WithVariables(pieces.Take(index).Where(p => p.Batch == at.Batch).ToList(), at), pieces.Take(index))
            : new ScriptQuery(at.Leading + at.Text);
    }

    private static ScriptQuery Selected(string script, int start, int length)
    {
        var selection = script.Substring(start, length);
        var pieces = PiecesOf(selection);
        if (pieces.Count == 0 || !pieces[^1].IsQuery) return new ScriptQuery(selection); // the import tells what is wrong

        // The user can select a full script. Only the statements that give no rows and change no data can be before the query.
        var query = pieces[^1];
        var before = pieces.SkipLast(1).ToList();
        if (before.Any(p => !p.SetsVariables && p.Statement is not (SetOnOffStatement or PrintStatement or DeclareTableVariableStatement
                or SetCommandStatement or SetRowCountStatement or SetTransactionIsolationLevelStatement or UseStatement)))
            return new ScriptQuery(selection);

        // Variables end at a GO, also at a GO in the selection.
        var (above, batch) = Above(script, start, start + length);
        var sameBatch = pieces[0].Batch == query.Batch ? above.Where(p => p.Batch == batch) : Array.Empty<Piece>();
        return InSession(WithVariables(sameBatch.Concat(before.Where(p => p.Batch == query.Batch)).ToList(), query), above.Concat(before).ToList());
    }

    /// <summary>Adds the effects of the statements before the query that do not end at a GO: the database of the last USE, and the settings.</summary>
    private static ScriptQuery InSession(ScriptQuery query, IEnumerable<Piece> before) => query with
    {
        Database = before.Select(p => p.Statement).OfType<UseStatement>().LastOrDefault()?.DatabaseName.Value,
        LeftOutStatements = before.Where(ChangesResults).Select(p => p.Bare).Distinct().ToList()
    };

    /// <summary>
    /// The statements that run before the selection, in all batches, and the batch where the selection starts. Empty if the script does
    /// not parse: then the selection opens alone, and its variables are not declared.
    /// </summary>
    private static (IReadOnlyList<Piece> Pieces, int Batch) Above(string script, int start, int end)
    {
        List<Piece> pieces;
        try { pieces = PiecesOf(script); }
        catch (ImportException) { return (Array.Empty<Piece>(), 0); }
        if (pieces.Find(p => p.End > start) is not { } at) return (Array.Empty<Piece>(), 0);

        // The selection can be in a BEGIN … END, a TRY or a procedure. Then the statements before it in there also run first.
        var inner = new StatementsBefore(start, end);
        at.Statement.Accept(inner);
        Piece PieceOf(TSqlStatement s) => new(s, script.Substring(s.StartOffset, s.FragmentLength), "", s.StartOffset + s.FragmentLength, at.Batch);
        return (pieces.Where(p => p.End <= start).Concat(inner.Found.Select(PieceOf)).ToList(), at.Batch);
    }

    /// <summary>
    /// The statements before a selection in the statement lists around it, from the outer list to the inner list. A loop around the
    /// selection is also one of them, because a later statement in it can set a variable for the next round. The same applies to a
    /// TRY before a CATCH with the selection, because it can stop at each statement.
    /// </summary>
    private sealed class StatementsBefore(int start, int end) : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Found { get; } = new();

        private static int EndOf(TSqlFragment f) => f.StartOffset + f.FragmentLength;
        private bool HasSelection(TSqlFragment f) => f.StartOffset < end && EndOf(f) > start;

        public override void Visit(StatementList node)
        {
            if (node.Statements.Any(HasSelection)) Found.AddRange(node.Statements.Where(s => EndOf(s) <= start));
        }

        public override void Visit(WhileStatement node)
        {
            if (HasSelection(node)) Found.Add(node);
        }

        public override void Visit(TryCatchStatement node)
        {
            if (node.CatchStatements?.Statements.Any(HasSelection) == true) Found.Add(node);
        }
    }

    private static List<Piece> PiecesOf(string script)
    {
        var pieces = new List<Piece>();
        var end = 0;
        var batches = ParseAnyLength(script).Batches;
        for (var i = 0; i < batches.Count; i++)
            foreach (var statement in batches[i].Statements)
            {
                var leading = GoLine().Replace(script[end..statement.StartOffset], "").TrimStart(';', ' ', '\t', '\r', '\n');
                end = statement.StartOffset + statement.FragmentLength;
                pieces.Add(new Piece(statement, script[statement.StartOffset..end], leading, end, i));
            }
        return pieces;
    }

    /// <summary>Puts the statements that declare and set variables before the query.</summary>
    private static ScriptQuery WithVariables(IReadOnlyList<Piece> above, Piece query)
    {
        var uses = StatementUses.Of(query.Statement);
        var needed = uses.Variables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var earlier = uses.EarlierStatement;
        var tableVariable = uses.TableVariable;
        var kept = new List<Piece>();
        var leftOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFinalValue = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a later statement sets these variables

        // From the last statement to the first: a value can need the variables that an earlier statement sets.
        foreach (var piece in above.Reverse())
        {
            var set = VariableStatements.SetIn(piece.Statement);
            var final = set.Where(hasFinalValue.Add).ToList();
            var own = StatementUses.Of(piece.Statement);
            if (set.Overlaps(needed))
            {
                // IF, WHILE, EXEC or UPDATE gives the variable its value. The query cannot include such a statement.
                if (!piece.SetsVariables) throw new ImportException(VariableStatements.DependsOnEarlier);
                needed.UnionWith(own.Variables);
                earlier |= own.EarlierStatement;
                tableVariable |= own.TableVariable;
            }
            else if (!KeepsUnused(piece.Statement, own))
            {
                leftOut.UnionWith(final);
                continue;
            }
            kept.Insert(0, piece);
        }

        if (earlier) throw new ImportException(VariableStatements.DependsOnEarlier);
        if (tableVariable) throw new ImportException("The query reads a table variable, which exists only while its own script runs.");
        var setters = kept.Count == 0 ? ""
            : kept[0].Leading + string.Join("\n", kept.Select(p => p.Bare + ";")) + "\n";
        return new ScriptQuery(setters + query.Leading + query.Text)
        {
            LeftOutValues = leftOut
        };
    }

    /// <summary>
    /// A variable that the query does not use keeps its row. But the app does not run a SELECT for it, or read an earlier statement.
    /// </summary>
    private static bool KeepsUnused(TSqlStatement statement, StatementUses uses) =>
        statement is DeclareVariableStatement || (statement is SetVariableStatement && !uses.EarlierStatement);

    /// <summary>
    /// SET DATEFORMAT, DATEFIRST and LANGUAGE change how SQL Server reads a date. SET ROWCOUNT limits the rows. The isolation level tells
    /// which rows the query can read, and if it waits. The two options for NULL change "= NULL" and "+ NULL".
    /// </summary>
    private static bool ChangesResults(Piece piece) =>
        piece.Statement is SetRowCountStatement { NumberRows: not IntegerLiteral { Value: "0" } }
            or SetTransactionIsolationLevelStatement { Level: not IsolationLevel.ReadCommitted } ||
        (piece.Statement is PredicateSetStatement { IsOn: false } set && (set.Options & (SetOptions.AnsiNulls | SetOptions.ConcatNullYieldsNull)) != 0) ||
        (piece.Statement is SetCommandStatement && DateSetting().IsMatch(piece.Text));

    [GeneratedRegex(@"^\s*SET\s+(DATEFORMAT|DATEFIRST|LANGUAGE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DateSetting();

    /// <summary>A GO batch separator between the previous statement and this statement.</summary>
    [GeneratedRegex(@"^[ \t]*GO(?:[ \t]+\d+)?[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();
}
