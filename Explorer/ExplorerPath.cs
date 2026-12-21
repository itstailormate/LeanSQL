namespace LeanSQL.Explorer;

/// <summary>Finding a table in the Servers tree by name, opening the tree on the way (for "Show in Servers view").</summary>
public static class ExplorerPath
{
    // The tree's own folder names (ExplorerBuilder makes them; others look them up).
    public const string Databases = "Databases";
    public const string SystemDatabases = "System databases";
    public const string Tables = "Tables";

    /// <summary>
    /// The nodes from <paramref name="server"/> down to the table (server › Databases › [System databases ›] database ›
    /// Tables › table), each opened and loaded; null when a level isn't there. Names are compared ignoring case.
    /// </summary>
    public static async Task<IReadOnlyList<ExplorerNode>?> FindTableAsync(ExplorerNode server, string database, string schema, string table)
    {
        static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static ExplorerNode? Folder(ExplorerNode parent, string name) =>
            parent.Children.FirstOrDefault(c => c.Kind == NodeKind.Folder && c.Name == name);
        ExplorerNode? Database(ExplorerNode parent) =>
            parent.Children.FirstOrDefault(c => c.Kind == NodeKind.Database && Is(c.Name, database));

        var path = new List<ExplorerNode>();
        async Task<ExplorerNode?> Open(ExplorerNode? node)
        {
            if (node == null) return null;
            node.IsExpanded = true;
            await node.EnsureLoadedAsync();
            path.Add(node);
            return node;
        }

        if (await Open(server) is null || await Open(Folder(server, Databases)) is not { } databases) return null;
        var db = Database(databases);
        if (db == null && Folder(databases, SystemDatabases) is { } systemFolder)
        {
            db = (await Open(systemFolder)) is { } system ? Database(system) : null;
            if (db == null) path.Remove(systemFolder);
        }
        if (await Open(db) is not { } openDb || await Open(Folder(openDb, Tables)) is not { } tables) return null;

        var node = tables.Children.FirstOrDefault(c => c.Kind == NodeKind.Table && Is(c.Schema, schema) && Is(c.ObjectName, table));
        if (node == null) return null;
        path.Add(node);
        return path;
    }
}
