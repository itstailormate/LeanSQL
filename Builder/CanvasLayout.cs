using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>
/// The positions of the boxes on the canvas of each block. The SQL keeps them in one comment line.
/// Thus, if you open the query in the builder again (from a saved file, or from a colleague), it looks the same:
/// <code>-- LeanSQL layout: {"part:1":{"o":[40,40,0],"c":[370,40,1]},"cte:Totals":{...}}</code>
/// The key of a block is its role and name, with a number if a block before it has the same one. The key of a box is its alias.
/// The value is [x, y, compact].
/// If a box has no saved position (a new table, or no layout line), the joins set its position.
/// </summary>
public static partial class CanvasLayout
{
    /// <summary>The first line of the SQL that the builder writes.</summary>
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
        var layout = BlockKeys(q)
            .Where(b => b.Key.Tables.Count > 0)
            .ToDictionary(b => b.Value, b => b.Key.Tables
                .GroupBy(t => t.Alias, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(t => t.Key, t => new[] { (int)Math.Round(t.First().X), (int)Math.Round(t.First().Y), t.First().Compact ? 1 : 0 }));
        return Marker + JsonSerializer.Serialize(layout, Json);
    }

    /// <summary>The layout line in <paramref name="sql"/>. Returns null if there is no layout line or if the line is damaged.</summary>
    public static Dictionary<string, Dictionary<string, int[]>>? Read(string sql)
    {
        if (LayoutLine().Match(sql) is not { Success: true } match) return null;
        try
        {
            var layout = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(match.Groups[1].Value, Json);
            return layout?.ToDictionary(b => b.Key,
                b => new Dictionary<string, int[]>(b.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) // ArgumentException: a key is there two times
        {
            return null;
        }
    }

    /// <summary>Puts the boxes at the positions in the layout. The joins set the positions of the other boxes.</summary>
    public static void Apply(Query q, IEnumerable<QueryBlock> blocks, Dictionary<string, Dictionary<string, int[]>>? layout)
    {
        var keys = BlockKeys(q);
        foreach (var block in blocks)
        {
            var saved = layout?.GetValueOrDefault(keys[block]);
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

    /// <summary>A position to the right of these boxes, at the height of the top one. For no boxes, it is the start of the canvas.</summary>
    internal static (double X, double Y) RightOf(IReadOnlyCollection<BuilderTable> tables) =>
        tables.Count == 0 ? (Margin, Margin) : (tables.Max(t => t.X) + BoxWidth + ColumnGap, tables.Min(t => t.Y));

    /// <summary>
    /// Puts the tables in columns by join distance. The first table is on the left. The tables that join to it are in the next
    /// column, and so on. A call is linked to the sources that it reads, the same as with a join. Thus, most lines go from left to
    /// right. Each table without a join starts a new column.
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
                foreach (var other in Linked(block, table))
                {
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

    /// <summary>The sources that a join or a call links to <paramref name="table"/>.</summary>
    private static IEnumerable<BuilderTable> Linked(QueryBlock block, BuilderTable table) =>
        block.Joins.Where(j => j.Touches(table)).Select(j => j.Other(table))
            .Concat(block.Tables.Where(t => t.Call?.Reads.Contains(table) == true))
            .Concat(table.Call?.Reads ?? Array.Empty<BuilderTable>());

    /// <summary>The height of a box before the app draws it: the header and a maximum of 10 visible rows.</summary>
    private static double EstimatedHeight(BuilderTable table) => 34 + Math.Clamp(table.Columns.Count, 1, 10) * 26 + 4;

    /// <summary>The key of each block. Two parts of a UNION can have subselects with the same name.</summary>
    private static Dictionary<QueryBlock, string> BlockKeys(Query q)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new Dictionary<QueryBlock, string>();
        foreach (var block in q.AllBlocks())
        {
            var key = NameText.Free(BlockKey(q, block), used.Contains);
            used.Add(key);
            keys[block] = key;
        }
        return keys;
    }

    private static string BlockKey(Query q, QueryBlock block) => block.Role switch
    {
        BlockRole.Cte => "cte:" + block.Name,
        BlockRole.Subquery => "sub:" + block.Name,
        _ => "part:" + (q.Parts.IndexOf(block) + 1)
    };

    /// <summary>The SQL without its layout line.</summary>
    public static string Without(string sql) => LayoutLine().Match(sql) is { Success: true } line
        ? sql.Remove(line.Index, Math.Min(line.Length + 1, sql.Length - line.Index)) // + 1: its line break
        : sql;

    [GeneratedRegex(@"^[ \t]*--[ \t]*LeanSQL layout:[ \t]*(\{.*\})[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex LayoutLine();
}
