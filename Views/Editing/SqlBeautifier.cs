using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Views.Editing;

/// <summary>
/// "Beautify": puts T-SQL on a consistent grid and changes keywords and built-in functions to upper case.
/// It uses the tokens of the parser (not its syntax tree). Thus, comments stay at their positions,
/// and names (tables, columns, aliases) never change. This has no side effects and no UI.
/// <list type="bullet">
/// <item>SELECT / FROM / WHERE / GROUP BY / HAVING / ORDER BY / UNION and each JOIN start a line;</item>
/// <item>ON and the AND / OR of WHERE, HAVING and ON start an indented line;</item>
/// <item>SELECT, GROUP BY and ORDER BY lists put one item on each line;</item>
/// <item>subselects in brackets are indented; CASE puts WHEN / ELSE on separate lines.</item>
/// </list>
/// </summary>
public static partial class SqlBeautifier
{
    private const string Unit = "    ";

    private enum Kind { Word, Ident, Other, Open, Close, Comma, Dot, Semi, LineComment, BlockComment }

    private enum Clause { None, With, Select, From, On, Where, GroupBy, Having, OrderBy }

    private sealed class Item(string text, Kind kind, bool newlineBefore, bool adjacent)
    {
        public string Text { get; set; } = text;
        public Kind Kind { get; } = kind;
        public bool NewlineBefore { get; } = newlineBefore;
        public bool Adjacent { get; } = adjacent; // no space before it in the original
        public string Upper => Text.ToUpperInvariant();
    }

    private sealed class Frame
    {
        public bool Block;   // statement level or a subselect: the clauses are laid out here
        public bool Sub;     // a subselect in brackets
        public int Indent;
        public Clause Clause;
    }

    /// <summary>
    /// The formatted SQL. The lines after the first line start with <paramref name="baseIndent"/> (the indentation
    /// of the line where the selection starts). The white space at the two ends stays. If it does not, the text after a selection
    /// can move into a -- comment. Throws <see cref="FormatException"/> if the method cannot read the text.
    /// </summary>
    public static string Format(string sql, string baseIndent = "")
    {
        if (string.IsNullOrWhiteSpace(sql)) return sql;
        var items = Tokenize(sql);
        Capitalize(items);
        var start = sql[..^sql.TrimStart().Length];
        var end = sql[sql.TrimEnd().Length..];
        return start + Layout(items, baseIndent) + end;
    }

    private static List<Item> Tokenize(string sql)
    {
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(sql), out var errors);
        if (errors.Count > 0)
            throw new FormatException($"Line {errors[0].Line}: {errors[0].Message}");

        var items = new List<Item>();
        var newline = false;
        var adjacent = false;
        foreach (var token in tokens)
        {
            if (token.TokenType == TSqlTokenType.EndOfFile) break;
            if (token.TokenType == TSqlTokenType.WhiteSpace)
            {
                newline |= token.Text.Contains('\n');
                adjacent = false;
                continue;
            }

            var text = token.Text;
            var kind = token.TokenType switch
            {
                TSqlTokenType.SingleLineComment => Kind.LineComment,
                TSqlTokenType.MultilineComment => Kind.BlockComment,
                _ => text switch
                {
                    "(" => Kind.Open,
                    ")" => Kind.Close,
                    "," => Kind.Comma,
                    "." => Kind.Dot,
                    ";" => Kind.Semi,
                    _ when WordPattern().IsMatch(text) => token.TokenType == TSqlTokenType.Identifier ? Kind.Ident : Kind.Word,
                    _ => Kind.Other
                }
            };
            items.Add(new Item(text, kind, newline, adjacent));
            newline = false;
            adjacent = true;
        }
        return items;
    }

    /// <summary>Keywords always. Built-in functions when they are called. Conventional keywords when they are not used as a name.</summary>
    private static void Capitalize(List<Item> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var prev = Previous(items, i);
            var next = Next(items, i);
            if (item.Kind == Kind.Word) item.Text = item.Upper;
            else if (item.Kind == Kind.Ident && prev?.Kind != Kind.Dot)
            {
                var called = next?.Kind == Kind.Open && SqlWords.Functions.Contains(item.Text);
                var keyword = SqlWords.Unreserved.Contains(item.Text) && next?.Kind != Kind.Dot && prev?.Upper != "AS";
                if (called || keyword) item.Text = item.Upper;
            }
        }
    }

    private static Item? Previous(List<Item> items, int i)
    {
        for (var j = i - 1; j >= 0; j--)
            if (items[j].Kind is not (Kind.LineComment or Kind.BlockComment)) return items[j];
        return null;
    }

    private static Item? Next(List<Item> items, int i)
    {
        for (var j = i + 1; j < items.Count; j++)
            if (items[j].Kind is not (Kind.LineComment or Kind.BlockComment)) return items[j];
        return null;
    }

    // ───────────────────────────── layout ─────────────────────────────

    private static string Layout(List<Item> items, string baseIndent)
    {
        var w = new Writer(baseIndent);
        var frames = new Stack<Frame>();
        frames.Push(new Frame { Block = true });
        var cases = new Stack<int>();
        var between = false;
        var breakAfterComment = false;
        Item? prev = null, beforePrev = null;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind == Kind.LineComment)
            {
                if (item.NewlineBefore) w.NewLine(w.Level);
                w.Emit(item.Text, space: true);
                breakAfterComment = true; // a -- comment continues to the end of its line
                continue;
            }
            if (item.Kind == Kind.BlockComment)
            {
                if (item.NewlineBefore) w.NewLine(w.Level);
                w.Emit(item.Text, space: true);
                continue;
            }
            if (breakAfterComment)
            {
                w.NewLine(w.Level);
                breakAfterComment = false;
            }

            var frame = frames.Peek();
            var next = Next(items, i);
            var up = item.Upper;

            switch (item.Kind)
            {
                case Kind.Open:
                    var sub = next is { Kind: Kind.Word } && next.Upper is "SELECT" or "WITH";
                    w.Emit("(", Space(prev, item));
                    if (sub)
                    {
                        frames.Push(new Frame { Block = true, Sub = true, Indent = w.Level + 1 });
                        w.NewLine(w.Level + 1);
                    }
                    else frames.Push(new Frame { Indent = frame.Indent, Clause = frame.Clause });
                    break;

                case Kind.Close:
                    var closed = frames.Count > 1 ? frames.Pop() : frame;
                    if (closed.Sub) w.NewLine(closed.Indent - 1);
                    w.Emit(")", space: false);
                    break;

                case Kind.Comma:
                    w.Emit(",", space: false);
                    if (frame.Block && cases.Count == 0)
                    {
                        if (frame.Clause is Clause.Select or Clause.GroupBy or Clause.OrderBy) w.NewLine(frame.Indent + 1);
                        else if (frame.Clause == Clause.With) w.NewLine(frame.Indent);
                    }
                    break;

                case Kind.Semi:
                    w.Emit(";", space: false);
                    w.NewLine(0);
                    frames.Clear();
                    frames.Push(new Frame { Block = true });
                    cases.Clear();
                    between = false;
                    break;

                case Kind.Word:
                    BeforeWord(item, prev, next, frame, cases, ref between, w);
                    w.Emit(item.Text, Space(prev, item));
                    if (up == "GO" && (i + 1 == items.Count || !IsCount(items[i + 1]))) w.NewLine(0);
                    break;

                default:
                    if (item.Kind == Kind.Ident && up == "OFFSET" && frame.Block && frame.Clause == Clause.OrderBy)
                        w.NewLine(frame.Indent); // OFFSET … FETCH starts its own line after ORDER BY
                    w.Emit(item.Text, Space(prev, item, beforePrev));
                    if (prev?.Upper == "GO" && IsCount(item)) w.NewLine(0);
                    break;
            }
            beforePrev = prev;
            prev = item;
        }
        return w.ToString();
    }

    /// <summary>Line breaks (and clause tracking) before a keyword.</summary>
    private static void BeforeWord(Item item, Item? prev, Item? next, Frame frame, Stack<int> cases, ref bool between, Writer w)
    {
        var up = item.Upper;
        var after = prev?.Upper;

        // The parts of a CASE are laid out at all positions of the CASE, also in the brackets of a function.
        switch (up)
        {
            case "CASE":
                cases.Push(w.Level);
                return;
            case "WHEN" or "ELSE" when cases.Count > 0:
                w.NewLine(cases.Peek() + 1);
                return;
            case "END" when cases.Count > 0:
                w.NewLine(cases.Pop());
                return;
            case "BETWEEN":
                between = true;
                return;
            case "AND" when between:
                between = false;
                return;
        }
        if (!frame.Block) return;

        var inFrom = frame.Clause is Clause.From or Clause.On;
        switch (up)
        {
            case "SELECT":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.Select;
                break;
            case "FROM" when after != "DISTINCT":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.From;
                break;
            case "WHERE":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.Where;
                break;
            case "GROUP" when after != "WITHIN":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.GroupBy;
                break;
            case "HAVING":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.Having;
                break;
            case "ORDER":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.OrderBy;
                break;
            case "UNION" or "EXCEPT" or "INTERSECT":
                w.NewLine(frame.Indent);
                frame.Clause = Clause.None;
                break;
            case "WITH" when prev == null || prev.Kind == Kind.Semi:
                frame.Clause = Clause.With;
                break;
            case "INNER" or "CROSS" or "FULL" when inFrom:
            case "LEFT" or "RIGHT" when inFrom && next?.Kind != Kind.Open:
            case "OUTER" when inFrom && after is not ("LEFT" or "RIGHT" or "FULL"):
            case "JOIN" when inFrom && after is not ("INNER" or "LEFT" or "RIGHT" or "FULL" or "CROSS" or "OUTER" or "LOOP" or "HASH" or "MERGE" or "REMOTE"):
                w.NewLine(frame.Indent);
                frame.Clause = Clause.From;
                break;
            case "ON" when inFrom:
                w.NewLine(frame.Indent + 1);
                frame.Clause = Clause.On;
                break;
            case "AND" or "OR" when frame.Clause is Clause.Where or Clause.Having or Clause.On:
                w.NewLine(frame.Indent + 1);
                break;
            case "INSERT" or "DECLARE" or "VALUES" or "EXEC" or "EXECUTE" or "IF" or "WHILE" or "BEGIN" or "PRINT"
                or "TRUNCATE" or "CREATE" or "ALTER" or "DROP" or "USE" or "SET":
            case "UPDATE" or "DELETE" when after is not ("FOR" or "ON"):
                w.NewLine(frame.Indent);
                frame.Clause = Clause.None;
                break;
            case "GO":
                w.NewLine(0);
                break;
        }
    }

    /// <summary>True if a space goes between two tokens.</summary>
    private static bool Space(Item? prev, Item cur, Item? beforePrev = null)
    {
        if (prev == null) return false;
        if (cur.Adjacent && prev.Text is "-" or "+" &&
            (beforePrev == null || IsOperator(beforePrev) || beforePrev.Kind is Kind.Open or Kind.Comma or Kind.Word))
            return false; // a sign: >= -5, THEN -1
        if (cur.Kind is Kind.Comma or Kind.Close or Kind.Dot or Kind.Semi) return false;
        if (prev.Kind is Kind.Open or Kind.Dot) return false;
        if (cur.Kind == Kind.Open && (prev.Kind == Kind.Ident ||
                                       (prev.Kind == Kind.Word && (SqlWords.Functions.Contains(prev.Text) || prev.Upper is "LEFT" or "RIGHT")) ||
                                       (prev.Kind == Kind.Other && prev.Text.EndsWith(']'))))
            return false; // a function call: NAME(
        if (cur.Adjacent && IsOperator(prev) && IsOperator(cur)) return false; // <=, <>, != stay together
        return true;
    }

    /// <summary>The 5 of GO 5. It must stay on the line of the GO.</summary>
    private static bool IsCount(Item item) => !item.NewlineBefore && item.Text.All(char.IsAsciiDigit);

    private static bool IsOperator(Item item) => item.Kind == Kind.Other && OperatorPattern().IsMatch(item.Text);

    [GeneratedRegex(@"^[=<>!+\-*/%&|^~]+$")]
    private static partial Regex OperatorPattern();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_$#@]*$")]
    private static partial Regex WordPattern();

    /// <summary>Builds the text one line at a time. The method never adds two new lines one after the other.</summary>
    private sealed class Writer(string baseIndent)
    {
        private readonly StringBuilder _sb = new();
        private int _lineStart;
        private bool _atLineStart = true;

        public int Level { get; private set; }

        public void NewLine(int level)
        {
            level = Math.Max(0, level);
            Level = level;
            if (_sb.Length == 0) return; // the first line continues at the start position of the selection
            if (_atLineStart) _sb.Length = _lineStart;
            else
            {
                while (_sb.Length > 0 && _sb[^1] == ' ') _sb.Length--;
                _sb.Append('\n');
                _lineStart = _sb.Length;
            }
            _sb.Append(baseIndent);
            for (var i = 0; i < level; i++) _sb.Append(Unit);
            _atLineStart = true;
        }

        public void Emit(string text, bool space)
        {
            if (!_atLineStart && space) _sb.Append(' ');
            _sb.Append(text);
            _atLineStart = false;
        }

        public override string ToString() => _sb.ToString().TrimEnd();
    }
}
