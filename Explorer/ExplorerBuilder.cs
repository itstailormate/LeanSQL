using LeanSQL.Services;
using static LeanSQL.Services.Metadata;

namespace LeanSQL.Explorer;

/// <summary>Builds the tree: server → Databases → database → Tables/Views/… → columns.</summary>
public static class ExplorerBuilder
{
    public static ExplorerNode Server(ServerSession s) =>
        new(NodeKind.Server, s.Server, s, n => Task.FromResult<IEnumerable<ExplorerNode>>(new[]
        {
            new ExplorerNode(NodeKind.Folder, ExplorerPath.Databases, s, LoadDatabases),
            new ExplorerNode(NodeKind.Folder, "Security", s, _ => Task.FromResult<IEnumerable<ExplorerNode>>(new[]
            {
                Principals(s, null, "Logins", NodeKind.Login, () => SecurityCatalog.GetLoginsAsync(s)),
                Principals(s, null, "Server roles", NodeKind.ServerRole, () => SecurityCatalog.GetServerRolesAsync(s))
            }))
        }))
        { Detail = s.ProductLabel };

    private static async Task<IEnumerable<ExplorerNode>> LoadDatabases(ExplorerNode node)
    {
        var s = node.Session;
        var dbs = await GetDatabasesAsync(s);
        s.SetDatabases(dbs); // keep the database list of the toolbar the same as the tree
        var result = new List<ExplorerNode>();

        var system = dbs.Where(d => d.IsSystem).ToList();
        if (system.Count > 0)
            result.Add(new ExplorerNode(NodeKind.Folder, ExplorerPath.SystemDatabases, s,
                _ => Task.FromResult(system.Select(d => Database(s, d)))));

        result.AddRange(dbs.Where(d => !d.IsSystem).Select(d => Database(s, d)));
        return result;
    }

    internal static ExplorerNode Database(ServerSession s, DatabaseInfo d)
    {
        if (d.State != "ONLINE")
            return new ExplorerNode(NodeKind.Database, d.Name, s) { Detail = d.State.ToLowerInvariant(), Database = d.Name, IsOffline = true };

        return new ExplorerNode(NodeKind.Database, d.Name, s, _ => Task.FromResult<IEnumerable<ExplorerNode>>(new[]
        {
            Folder(s, d.Name, ExplorerPath.Tables, ObjectKind.Table),
            Folder(s, d.Name, "Views", ObjectKind.View),
            Folder(s, d.Name, "Stored procedures", ObjectKind.Procedure),
            Folder(s, d.Name, "Functions", ObjectKind.Function),
            new ExplorerNode(NodeKind.Folder, "Security", s, _ => Task.FromResult<IEnumerable<ExplorerNode>>(new[]
            {
                Principals(s, d.Name, "Users", NodeKind.User, () => SecurityCatalog.GetUsersAsync(s, d.Name)),
                Principals(s, d.Name, "Roles", NodeKind.DatabaseRole, () => SecurityCatalog.GetDatabaseRolesAsync(s, d.Name))
            }))
            { Database = d.Name }
        }))
        { Database = d.Name };
    }

    private static ExplorerNode Folder(ServerSession s, string db, string title, ObjectKind kind) =>
        new(NodeKind.Folder, title, s, async _ =>
        {
            var objects = await GetObjectsAsync(s, db, kind);
            return objects.Select(o => ObjectNode(s, db, o, kind));
        })
        { Database = db };

    private static ExplorerNode ObjectNode(ServerSession s, string db, ObjectInfo o, ObjectKind kind)
    {
        var display = $"{o.Schema}.{o.Name}";
        var nodeKind = kind switch
        {
            ObjectKind.Table => NodeKind.Table,
            ObjectKind.View => NodeKind.View,
            ObjectKind.Procedure => NodeKind.Procedure,
            _ => NodeKind.Function
        };

        return nodeKind switch
        {
            NodeKind.Table => TableNode(s, db, o.Schema, o.Name),
            NodeKind.View => WithColumns(NodeKind.View, s, db, o.Schema, o.Name),
            _ => new ExplorerNode(nodeKind, display, s) { Database = db, Schema = o.Schema, ObjectName = o.Name }
        };
    }

    /// <summary>
    /// A table. The app loads its columns when the user expands it. The Table Organizer also uses it, but keeps only
    /// the names.
    /// </summary>
    public static ExplorerNode TableNode(ServerSession s, string db, string schema, string name) =>
        WithColumns(NodeKind.Table, s, db, schema, name);

    private static ExplorerNode WithColumns(NodeKind kind, ServerSession s, string db, string schema, string name) =>
        new(kind, $"{schema}.{name}", s, async _ =>
        {
            var cols = await GetColumnsAsync(s, db, schema, name);
            return cols.Select(c => new ExplorerNode(NodeKind.Column, c.Name, s)
            {
                Detail = c.Type + (c.IsPrimaryKey ? ", PK" : "") + (c.IsForeignKey ? ", FK" : "") + (c.Nullable ? ", null" : ", not null"),
                IsKey = c.IsPrimaryKey,
                Database = db,
                // Only the columns of a table tell where they come from. The Table Organizer keeps tables, not views.
                TableSchema = kind == NodeKind.Table ? schema : null,
                TableName = kind == NodeKind.Table ? name : null
            });
        })
        { Database = db, Schema = schema, ObjectName = name };

    /// <summary>A folder of logins, users or roles. If <paramref name="db"/> is null, this is the server level.</summary>
    private static ExplorerNode Principals(ServerSession s, string? db, string title, NodeKind kind, Func<Task<List<PrincipalInfo>>> load) =>
        new(NodeKind.Folder, title, s, async _ => (await load()).Select(p => new ExplorerNode(kind, p.Name, s)
        {
            Detail = p.IsDisabled ? $"{p.Type}, disabled" : p.IsFixedRole ? "fixed role" : p.Type,
            Database = db
        }))
        { Database = db };
}
