using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>
/// Where the boxes sit on each block's canvas, kept in the SQL itself as one comment line, so a
/// query opened in the builder again (from a saved file, by a colleague) looks the way it was left:
/// <code>-- LeanSQL layout: {"part:1":{"o":[40,40,0],"c":[370,40,1]},"cte:Totals":{...}}</code>
/// Blocks are keyed by role and name, boxes by alias; [x, y, compact]. Boxes without a saved place
/// (new tables, or no layout line at all) are arranged by their joins.
/// </summary>
public static partial class CanvasLayout
{
    /// <summary>The first line of SQL written by the builder.</summary>
    public const string Signature = "/*Created with LeanSQL*/";

    private const string Marker = "-- LeanSQL layout: ";
    private const double BoxWidth = 270;
    private const double ColumnGap = 90;
    private const double RowGap = 40;
    private const double Margin = 40;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>The layout line for <paramref name="q"/>.</summary>
    public static string Comment(Query q)
    {
        var layout = q.AllBlocks()
            .Where(b => b.Tables.Count > 0)
            .GroupBy(b => BlockKey(q, b))
            .ToDictionary(g => g.Key, g => g.First().Tables
                .GroupBy(t => t.Alias, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(t => t.Key, t => new[] { (int)Math.Round(t.First().X), (int)Math.Round(t.First().Y), t.First().Compact ? 1 : 0 }));
        return Marker + JsonSerializer.Serialize(layout, Json);
    }

    /// <summary>The layout line in <paramref name="sql"/>, or null if there is none (or it is damaged).</summary>
    public static Dictionary<string, Dictionary<string, int[]>>? Read(string sql)
    {
        if (LayoutLine().Match(sql) is not { Success: true } match) return null;
        try
        {
            var layout = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(match.Groups[1].Value, Json);
            return layout?.ToDictionary(b => b.Key,
                b => new Dictionary<string, int[]>(b.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Puts boxes where the layout says, and arranges the rest by their joins.</summary>
    public static void Apply(Query q, IEnumerable<QueryBlock> blocks, Dictionary<string, Dictionary<string, int[]>>? layout)
    {
        foreach (var block in blocks)
        {
            var saved = layout?.GetValueOrDefault(BlockKey(q, block));
            var placed = new List<BuilderTable>();
            var rest = new List<BuilderTable>();
            foreach (var table in block.Tables)
            {
                if (saved != null && saved.TryGetValue(table.Alias, out var p) && p.Length >= 2)
                {
                    table.X = Math.Max(0, p[0]);
                    table.Y = Math.Max(0, p[1]);
                    table.Compact = p.Length > 2 && p[2] == 1;
                    placed.Add(table);
                }
                else rest.Add(table);
            }
            if (rest.Count > 0)
                Arrange(block, rest, placed.Count == 0 ? Margin : placed.Max(t => t.X) + BoxWidth + ColumnGap);
        }
    }

    /// <summary>
    /// Columns by join distance: the first table on the left, the tables joined to it in the next
    /// column, and so on, so join lines mostly run left to right. Unjoined tables start new columns.
    /// </summary>
    private static void Arrange(QueryBlock block, List<BuilderTable> tables, double left)
    {
        var depth = new Dictionary<BuilderTable, int>();
        foreach (var start in tables)
        {
            if (depth.ContainsKey(start)) continue;
            depth[start] = depth.Count == 0 ? 0 : depth.Values.Max() + 1;
            var queue = new Queue<BuilderTable>(new[] { start });
            while (queue.Count > 0)
            {
                var table = queue.Dequeue();
                foreach (var join in block.Joins.Where(j => j.Touches(table)))
                {
                    var other = join.First == table ? join.Second : join.First;
                    if (!tables.Contains(other) || depth.ContainsKey(other)) continue;
                    depth[other] = depth[table] + 1;
                    queue.Enqueue(other);
                }
            }
        }

        foreach (var column in tables.GroupBy(t => depth[t]))
        {
            var y = Margin;
            foreach (var table in column)
            {
                table.X = left + column.Key * (BoxWidth + ColumnGap);
                table.Y = y;
                y += EstimatedHeight(table) + RowGap;
            }
        }
    }

    /// <summary>A box's height before it is drawn: header plus up to 10 visible rows.</summary>
    private static double EstimatedHeight(BuilderTable table) => 34 + Math.Clamp(table.Columns.Count, 1, 10) * 26 + 4;

    private static string BlockKey(Query q, QueryBlock block) => block.Role switch
    {
        BlockRole.Cte => "cte:" + block.Name,
        BlockRole.Subquery => "sub:" + block.Name,
        _ => "part:" + (q.Parts.IndexOf(block) + 1)
    };

    [GeneratedRegex(@"^[ \t]*--[ \t]*LeanSQL layout:[ \t]*(\{.*\})[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex LayoutLine();
}
