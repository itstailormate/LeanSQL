namespace LeanSQL.Explorer;

/// <summary>Finds a table in the Servers tree by its name, and opens the tree to it (for "Show in Servers view").</summary>
public static class ExplorerPath
{
    // The folder names of the tree. ExplorerBuilder makes them. Other classes use them to find folders.
    public const string Databases = "Databases";
    public const string SystemDatabases = "System databases";
    public const string Tables = "Tables";

    /// <summary>
    /// The nodes from <paramref name="server"/> to the table (server › Databases › [System databases ›] database ›
    /// Tables › table). Each node is opened and loaded. Returns null if a level is not there. The name comparison ignores case.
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
