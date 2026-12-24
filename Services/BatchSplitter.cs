using System.Text;
using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <param name="Text">The batch text that the app sends to the server.</param>
/// <param name="StartLine">The 0-based line in the script where the batch starts (for error line numbers).</param>
/// <param name="Repeat">The repeat count of GO n. 0 for GO 0, and for a number that is too large: the batch does not run.</param>
public sealed record SqlBatch(string Text, int StartLine, int Repeat);

/// <summary>
/// Splits a script on GO separator lines, the same as SSMS. A GO in a text, in a name in [ ] or " ", or in a
/// /* block comment */ is not a separator. A comment can contain a different comment, as in T-SQL.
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
        var closer = '\0';     // the character that ends the open text or name
        var commentDepth = 0;

        void Flush(int repeat)
        {
            var text = current.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                batches.Add(new SqlBatch(text, start, repeat));
            current.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (closer == '\0' && commentDepth == 0)
            {
                var m = GoLine().Match(line);
                if (m.Success)
                {
                    Flush(!m.Groups[1].Success ? 1 : int.TryParse(m.Groups[1].Value, out var n) ? n : 0);
                    start = i + 1;
                    continue;
                }
            }

            ScanLine(line, ref closer, ref commentDepth);
            current.Append(line).Append('\n');
        }

        Flush(1);
        return batches;
    }

    private static void ScanLine(string line, ref char closer, ref int commentDepth)
    {
        for (var j = 0; j < line.Length; j++)
        {
            var c = line[j];
            var next = j + 1 < line.Length ? line[j + 1] : '\0';

            if (closer != '\0')
            {
                if (c != closer) continue;
                if (next == closer) j++;  // two end characters are one character of the text
                else closer = '\0';
            }
            else if (c == '/' && next == '*') { commentDepth++; j++; }
            else if (commentDepth > 0)
            {
                if (c == '*' && next == '/') { commentDepth--; j++; }
            }
            else if (c == '-' && next == '-') return; // the remaining part of the line is a comment
            else if (c is '\'' or '"') closer = c;
            else if (c == '[') closer = ']';
        }
    }
}
