using LeanSQL.Explorer;
using LeanSQL.Models;

namespace LeanSQL.Services.Organizer;

/// <summary>The rules of the Table Organizer. They have no side effects, so that you can test them without a window or a server.</summary>
public static class OrganizerRules
{
    /// <summary>The same server, with the same comparison as the connect dialog (case, tcp:, default port, "." = localhost).</summary>
    public static bool SameServer(string a, string b) =>
        ConnectionProfile.NormalizeServer(a) == ConnectionProfile.NormalizeServer(b);

    public static bool SameTable(OrganizerTable a, OrganizerTable b) =>
        SameServer(a.Server, b.Server) &&
        string.Equals(a.Database, b.Database, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Schema, b.Schema, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Table, b.Table, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts a dropped table into the folder (with one selected column, or the full table if <paramref name="column"/> is null).
    /// If the same table is already in the folder, the method merges the two. It adds each column one time. A drop of the full table
    /// removes the selected columns. An item that already shows all columns (no columns) does not change.
    /// </summary>
    public static OrganizerTable AddOrMerge(OrganizerFolder folder, OrganizerTable dropped, string? column)
    {
        var item = folder.Tables.FirstOrDefault(t => SameTable(t, dropped));
        if (item == null)
        {
            item = new OrganizerTable
            {
                Server = dropped.Server, Database = dropped.Database, Schema = dropped.Schema, Table = dropped.Table,
                Columns = dropped.Columns.ToList()
            };
            folder.Tables.Add(item);
        }
        else
        {
            if (item.Columns.Count == 0) return item; // the item already shows "all columns": there is nothing to add and nothing to remove
            if (column == null && dropped.Columns.Count == 0)
            {
                item.Columns.Clear();
                return item;
            }
            foreach (var c in dropped.Columns) AddColumn(item, c);
        }

        if (column != null) AddColumn(item, column);
        return item;
    }

    private static void AddColumn(OrganizerTable item, string column)
    {
        if (!item.Columns.Contains(column, StringComparer.OrdinalIgnoreCase)) item.Columns.Add(column);
    }

    /// <summary>True if <paramref name="folder"/> is <paramref name="possibleAncestor"/> or is in it at a lower level.</summary>
    public static bool IsInside(OrganizerFolder folder, OrganizerFolder possibleAncestor) =>
        ReferenceEquals(folder, possibleAncestor) || possibleAncestor.Folders.Any(f => IsInside(folder, f));

    /// <summary>
    /// The state of the item, from the data that LeanSQL already has. <paramref name="known"/> is the table list of the database from
    /// the autocomplete catalog. It is null if the app could not read the list. Then "not in the list" has no meaning.
    /// </summary>
    public static ItemState StateOf(bool connected, IReadOnlyList<Metadata.ObjectInfo>? known, string schema, string table)
    {
        if (!connected) return ItemState.NotConnected;
        if (known == null) return ItemState.Unknown;
        return known.Any(o => string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(o.Name, table, StringComparison.OrdinalIgnoreCase))
            ? ItemState.Ok
            : ItemState.NotFound;
    }

    /// <summary>All folders, depth first, with their path ("Lab results › Billing"), for "Add to Table Organizer ▸".</summary>
    public static List<(OrganizerFolder Folder, string Path)> FolderPaths(IEnumerable<OrganizerFolder> folders)
    {
        var result = new List<(OrganizerFolder, string)>();
        void Walk(IEnumerable<OrganizerFolder> list, string prefix)
        {
            foreach (var f in list)
            {
                var path = prefix.Length == 0 ? f.Name : prefix + " › " + f.Name;
                result.Add((f, path));
                Walk(f.Folders, path);
            }
        }
        Walk(folders, "");
        return result;
    }

    /// <summary>
    /// Tables for "Open in Visual Query", grouped by the open session for their server. A Visual Query operates on one
    /// server, and can mix the databases of that server. The tables are in the sequence of their first occurrence.
    /// Tables without a session are not included.
    /// </summary>
    public static (List<(TSession Session, List<OrganizerTable> Tables)> Open, List<OrganizerTable> LeftOut) SplitByServer<TSession>(
        IEnumerable<OrganizerTable> tables, Func<string, TSession?> sessionFor) where TSession : class
    {
        var open = new List<(TSession Session, List<OrganizerTable> Tables)>();
        var leftOut = new List<OrganizerTable>();
        foreach (var t in tables)
        {
            if (sessionFor(t.Server) is not { } session) { leftOut.Add(t); continue; }
            var group = open.FindIndex(g => ReferenceEquals(g.Session, session));
            if (group < 0) open.Add((session, new List<OrganizerTable> { t }));
            else open[group].Tables.Add(t);
        }
        return (open, leftOut);
    }

    /// <summary>
    /// A table, or a column of a table, from the Servers view as an organizer item. Null for all other items (also
    /// views).
    /// </summary>
    public static DroppedTable? FromExplorer(ExplorerNode node)
    {
        if (node.Database is not { } db) return null;
        var server = node.Session.Server;
        return node switch
        {
            { Kind: NodeKind.Table, Schema: { } schema, ObjectName: { } name } =>
                new DroppedTable(new OrganizerTable { Server = server, Database = db, Schema = schema, Table = name }, null),
            { Kind: NodeKind.Column, TableSchema: { } schema, TableName: { } name } =>
                new DroppedTable(new OrganizerTable { Server = server, Database = db, Schema = schema, Table = name }, node.Name),
            _ => null
        };
    }
}

/// <summary>Folder colours: ten presets. Each preset has a slightly darker shade for the light theme.</summary>
public static class OrganizerColors
{
    public static IReadOnlyList<(string Dark, string Light)> Presets { get; } = new[]
    {
        ("#378ADD", "#2A6FB8"), // blue
        ("#85B7EB", "#5E9AD6"), // light blue
        ("#1D9E75", "#15805E"), // teal
        ("#639922", "#4F7D19"), // green
        ("#EF9F27", "#C77F12"), // amber
        ("#BA7517", "#9A5F10"), // brown
        ("#D85A30", "#B84723"), // coral
        ("#E24B4A", "#C23938"), // red
        ("#D4537E", "#B53E67"), // pink
        ("#7F77DD", "#6158C4"), // purple
    };

    /// <summary>"#RRGGBB" in upper case, from the text that the user typed ("#" is optional, spaces are ignored).</summary>
    public static bool TryParseHex(string input, out string normalized)
    {
        normalized = "";
        var s = input.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return false;
        normalized = "#" + s.ToUpperInvariant();
        return true;
    }

    /// <summary>The colour to draw. In the light theme, a preset uses its light shade. A custom colour stays exactly as typed.</summary>
    public static string ForTheme(string hex, ThemeKind theme)
    {
        if (theme == ThemeKind.Light)
            foreach (var (dark, light) in Presets)
                if (string.Equals(dark, hex, StringComparison.OrdinalIgnoreCase)) return light;
        return hex;
    }
}
