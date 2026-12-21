using LeanSQL.Explorer;
using LeanSQL.Models;

namespace LeanSQL.Services.Organizer;

/// <summary>The Table Organizer's rules, kept pure so they can be tested without a window or a server.</summary>
public static class OrganizerRules
{
    /// <summary>Same server, written the way the connect dialog compares them (case, tcp:, default port, "." = localhost).</summary>
    public static bool SameServer(string a, string b) =>
        ConnectionProfile.NormalizeServer(a) == ConnectionProfile.NormalizeServer(b);

    public static bool SameTable(OrganizerTable a, OrganizerTable b) =>
        SameServer(a.Server, b.Server) &&
        string.Equals(a.Database, b.Database, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Schema, b.Schema, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Table, b.Table, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts a dropped table (with one picked column, or the whole table when <paramref name="column"/> is null)
    /// into the folder. The same table already there is merged: columns are added once each, a whole-table drop
    /// clears the picked columns, and an item that already means all columns (no columns) stays that way.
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
            if (item.Columns.Count == 0) return item; // already "all columns": nothing to add, nothing to narrow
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

    /// <summary>True when <paramref name="folder"/> is <paramref name="possibleAncestor"/> or somewhere under it.</summary>
    public static bool IsInside(OrganizerFolder folder, OrganizerFolder possibleAncestor) =>
        ReferenceEquals(folder, possibleAncestor) || possibleAncestor.Folders.Any(f => IsInside(folder, f));

    /// <summary>
    /// The item's state from what LeanSQL already knows: <paramref name="known"/> is the database's table list from
    /// the autocomplete catalog, or null when it couldn't be read (then "not in the list" means nothing).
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

    /// <summary>Every folder, depth first, with its path ("Lab results › Billing"), for "Add to Table Organizer ▸".</summary>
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
    /// Tables for "Open in Visual Query": grouped by the open session for their server (a Visual Query works on one
    /// server, and can mix its databases), in the order they first appear; tables without a session are left out.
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

    /// <summary>A table, or a table's column, from the Servers view as an organizer item; null for anything else (views too).</summary>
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

/// <summary>Folder colours: ten presets, each with a slightly darker shade for the light theme.</summary>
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

    /// <summary>"#RRGGBB" in upper case from what the user typed ("#" optional, spaces ignored).</summary>
    public static bool TryParseHex(string input, out string normalized)
    {
        normalized = "";
        var s = input.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return false;
        normalized = "#" + s.ToUpperInvariant();
        return true;
    }

    /// <summary>The colour to draw: a preset's light shade in the light theme; a custom colour exactly as typed.</summary>
    public static string ForTheme(string hex, ThemeKind theme)
    {
        if (theme == ThemeKind.Light)
            foreach (var (dark, light) in Presets)
                if (string.Equals(dark, hex, StringComparison.OrdinalIgnoreCase)) return light;
        return hex;
    }
}
