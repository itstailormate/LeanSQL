using System.Text;
using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <param name="Text">The batch text that the app sends to the server.</param>
/// <param name="StartLine">The 0-based line in the script where the batch starts (for error line numbers).</param>
/// <param name="Repeat">The repeat count of GO n.</param>
public sealed record SqlBatch(string Text, int StartLine, int Repeat);

/// <summary>
/// Splits a script on GO separator lines, the same as SSMS. A GO in a string literal
/// or in a /* block comment */ on more than one line is not a separator.
/// </summary>
public static partial class BatchSplitter
{
    [GeneratedRegex(@"^\s*GO(?:\s+(\d+))?\s*(?:--.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GoLine();

    public static IReadOnlyList<SqlBatch> Split(string script)
    {
        var lines = script.Replace("\r\n", "\n").Split('\n');
        var batches = new List<SqlBatch>();
        var current = new StringBuilder();
        var start = 0;
        var inString = false;
        var inBlockComment = false;

        void Flush(int repeat)
        {
            var text = current.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                batches.Add(new SqlBatch(text, start, Math.Max(1, repeat)));
            current.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (!inString && !inBlockComment)
            {
                var m = GoLine().Match(line);
                if (m.Success)
                {
                    Flush(m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out var n) ? n : 1);
                    start = i + 1;
                    continue;
                }
            }

            ScanLine(line, ref inString, ref inBlockComment);
            current.Append(line).Append('\n');
        }

        Flush(1);
        return batches;
    }

    private static void ScanLine(string line, ref bool inString, ref bool inBlockComment)
    {
        for (var j = 0; j < line.Length; j++)
        {
            var c = line[j];
            var next = j + 1 < line.Length ? line[j + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; j++; }
            }
            else if (inString)
            {
                if (c == '\'')
                {
                    if (next == '\'') j++;      // escaped quote
                    else inString = false;
                }
            }
            else
            {
                if (c == '-' && next == '-') return; // the remaining part of the line is a comment
                if (c == '/' && next == '*') { inBlockComment = true; j++; }
                else if (c == '\'') inString = true;
            }
        }
    }
}
