using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <summary>
/// Tables, views, synonyms and their columns per server and database, loaded once and shared by every
/// tab (autocomplete and SmartAssist). A load that fails is retried the next time it's asked for.
/// Forgotten (and loaded again when next asked for) when the explorer is refreshed or a script that
/// creates, alters, drops or renames tables or views has run.
/// </summary>
public static partial class SqlCatalog
{
    /// <summary>Some of the catalog was forgotten: SmartAssist checks again against fresh names.</summary>
    public static event EventHandler? Changed;

    private static readonly ConcurrentDictionary<string, Task<List<Metadata.ObjectInfo>?>> Objects = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<List<Metadata.ColumnInfo>>> Columns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The database's tables, views and synonyms; empty when they can't be read.</summary>
    public static async Task<List<Metadata.ObjectInfo>> ObjectsAsync(ServerSession session, string database) =>
        await KnownObjectsAsync(session, database) ?? new List<Metadata.ObjectInfo>();

    /// <summary>The same, but null when they couldn't be read: "not in the list" then means nothing.</summary>
    public static Task<List<Metadata.ObjectInfo>?> KnownObjectsAsync(ServerSession session, string database) =>
        Objects.GetOrAdd(Key(session, database), _ => LoadObjectsAsync(session, database));

    /// <summary>A table's or view's columns; empty when unknown (a CTE or #temp name, or no permission).</summary>
    public static Task<List<Metadata.ColumnInfo>> ColumnsAsync(ServerSession session, string database, string schema, string table) =>
        Columns.GetOrAdd(Key(session, database, schema, table), _ => LoadColumnsAsync(session, database, schema, table));

    // Per server and login: two logins can see different tables.
    private static string Prefix(ServerSession session) => session.Server + "\u001f" + session.UserLabel + "\u001f";

    private static string Key(ServerSession session, params string[] parts) => Prefix(session) + string.Join("\u001f", parts);

    /// <summary>Forgets everything loaded for this server and login.</summary>
    public static void Forget(ServerSession session)
    {
        var prefix = Prefix(session);
        var any = false;
        foreach (var key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            any |= Objects.TryRemove(key, out _);
        foreach (var key in Columns.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            any |= Columns.TryRemove(key, out _);
        if (any) Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>After a run: forgets this server's names when the script may have changed tables or views.</summary>
    public static void ForgetIfChanged(ServerSession session, string script)
    {
        if (ChangesObjects(script)) Forget(session);
    }

    /// <summary>
    /// CREATE / ALTER / DROP of a table, view or synonym, sp_rename, or SELECT … INTO a real table.
    /// A false positive only costs a reload, so this errs on the side of matching.
    /// </summary>
    public static bool ChangesObjects(string script) => DdlPattern().IsMatch(script);

    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+(?:OR\s+ALTER\s+)?(?:TABLE|VIEW|SYNONYM)\b|\bsp_rename\b|\bINTO\s+(?![#@])(?:\[[^\]]+\]|\w+)(?:\s*\.\s*(?:\[[^\]]+\]|\w+)){0,2}\s+FROM\b", RegexOptions.IgnoreCase)]
    private static partial Regex DdlPattern();

    private static async Task<List<Metadata.ObjectInfo>?> LoadObjectsAsync(ServerSession session, string database)
    {
        try
        {
            // Independent lookups: run them side by side (each on its own pooled connection).
            var tables = Metadata.GetObjectsAsync(session, database, Metadata.ObjectKind.Table);
            var views = Metadata.GetObjectsAsync(session, database, Metadata.ObjectKind.View);
            var synonyms = Metadata.GetSynonymsAsync(session, database);
            await Task.WhenAll(tables, views, synonyms);
            return tables.Result.Concat(views.Result).Concat(synonyms.Result).ToList();
        }
        catch (Exception)
        {
            Objects.TryRemove(Key(session, database), out _); // try again next time
            return null;
        }
    }

    private static async Task<List<Metadata.ColumnInfo>> LoadColumnsAsync(ServerSession session, string database, string schema, string table)
    {
        try
        {
            return await Metadata.GetColumnsAsync(session, database, schema, table);
        }
        catch (Exception)
        {
            Columns.TryRemove(Key(session, database, schema, table), out _); // try again next time
            return new List<Metadata.ColumnInfo>();
        }
    }
}
