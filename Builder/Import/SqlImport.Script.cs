using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>Takes the query to open out of a script: the SELECT, with the variables that it needs.</summary>
public static partial class SqlImport
{
    /// <summary>A statement of a script. <c>Leading</c> is the text between it and the statement before it, usually comments.</summary>
    private sealed record Piece(TSqlStatement Statement, string Text, string Leading, int End, int Batch)
    {
        public bool SetsVariables => VariableStatements.SetsVariables(Statement);
        public bool IsQuery => Statement is SelectStatement && !SetsVariables;
    }

    /// <summary>
    /// The selection, or the statement at the cursor (or the last statement before it) if <paramref name="length"/> is 0. The
    /// DECLARE and SET statements above it in the same batch come with it, and also the comments above them. The builder writes its
    /// layout line in these comments.
    /// </summary>
    /// <exception cref="ImportException">The query cannot run without a different statement of the script.</exception>
    public static string QueryAt(string script, int start, int length) => length > 0 ? Selected(script, start, length) : AtCursor(script, start);

    private static string AtCursor(string script, int caret)
    {
        var pieces = PiecesOf(script);
        if (pieces.Count == 0) throw new ImportException("There's no query here to open.");
        var index = Math.Max(0, pieces.FindLastIndex(p => p.Statement.StartOffset <= caret));
        // The cursor is on a DECLARE or SET: the user means the query below it.
        while (pieces[index].SetsVariables && index + 1 < pieces.Count && pieces[index + 1].Batch == pieces[index].Batch) index++;

        var at = pieces[index];
        return at.IsQuery ? WithVariables(pieces.Take(index).Where(p => p.Batch == at.Batch).ToList(), at) : at.Leading + at.Text;
    }

    private static string Selected(string script, int start, int length)
    {
        var selection = script.Substring(start, length);
        var pieces = PiecesOf(selection);
        if (pieces.Count == 0 || !pieces[^1].IsQuery) return selection; // the import tells what is wrong

        // The user can select a full script. Only the statements that give no rows and change no data can be before the query.
        var before = pieces.SkipLast(1).ToList();
        if (before.Any(p => !p.SetsVariables && p.Statement is not (SetOnOffStatement or PrintStatement or DeclareTableVariableStatement)))
            return selection;
        return WithVariables(Above(script, start).Concat(before).ToList(), pieces[^1]);
    }

    /// <summary>
    /// The statements of the same batch that end before <paramref name="position"/>. Empty if the script does not parse: then the
    /// selection opens alone, and its variables are not declared.
    /// </summary>
    private static IReadOnlyList<Piece> Above(string script, int position)
    {
        List<Piece> pieces;
        try { pieces = PiecesOf(script); }
        catch (ImportException) { return Array.Empty<Piece>(); }

        return pieces.Find(p => p.End > position) is { } at
            ? pieces.Where(p => p.Batch == at.Batch && p.End <= position).ToList()
            : Array.Empty<Piece>();
    }

    private static List<Piece> PiecesOf(string script)
    {
        var pieces = new List<Piece>();
        var end = 0;
        var batches = Parse(script).Batches;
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
    private static string WithVariables(IReadOnlyList<Piece> above, Piece query)
    {
        var uses = StatementUses.Of(query.Statement);
        var needed = uses.Variables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var earlier = uses.EarlierStatement;
        var tableVariable = uses.TableVariable;
        var kept = new List<Piece>();

        // From the last statement to the first: a value can need the variables that an earlier statement sets.
        foreach (var piece in above.Reverse())
        {
            var isNeeded = VariableStatements.SetIn(piece.Statement).Overlaps(needed);
            if (!piece.SetsVariables)
            {
                // IF, WHILE, EXEC or UPDATE gives the variable its value. The query cannot include such a statement.
                if (isNeeded) throw new ImportException(VariableStatements.DependsOnEarlier);
                continue;
            }

            var own = StatementUses.Of(piece.Statement);
            if (isNeeded)
            {
                needed.UnionWith(own.Variables);
                earlier |= own.EarlierStatement;
                tableVariable |= own.TableVariable;
            }
            // A variable that the query does not use keeps its row. But do not run a SELECT for it, or read an earlier statement.
            else if (piece.Statement is not DeclareVariableStatement && (piece.Statement is SelectStatement || own.EarlierStatement)) continue;
            kept.Insert(0, piece);
        }

        if (earlier) throw new ImportException(VariableStatements.DependsOnEarlier);
        if (tableVariable) throw new ImportException("The query reads a table variable, which exists only while its own script runs.");
        if (kept.Count == 0) return query.Leading + query.Text;
        return kept[0].Leading + string.Join("\n", kept.Select(p => p.Text.TrimEnd().TrimEnd(';') + ";")) + "\n" + query.Leading + query.Text;
    }

    /// <summary>A GO batch separator between the previous statement and this statement.</summary>
    [GeneratedRegex(@"^[ \t]*GO(?:[ \t]+\d+)?[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();
}
