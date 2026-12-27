using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace LeanSQL.Services;

/// <summary>
/// Tables, views, synonyms and their columns for each server and database. The app loads them one time, and all
/// tabs share them (autocomplete and SmartAssist). If a load fails, the app tries again at the next request.
/// The app removes them (and loads them again at the next request) when the user refreshes the explorer, or after a script
/// creates, alters, drops or renames tables or views.
/// </summary>
public static partial class SqlCatalog
{
    /// <summary>The app removed a part of the catalog. SmartAssist does a new check with the new names.</summary>
    public static event EventHandler? Changed;

    private static readonly ConcurrentDictionary<string, Task<List<Metadata.ObjectInfo>?>> Objects = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<List<Metadata.ColumnInfo>?>> Columns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tables, views and synonyms of the database. Empty if the app cannot read them.</summary>
    public static async Task<List<Metadata.ObjectInfo>> ObjectsAsync(ServerSession session, string database) =>
        await KnownObjectsAsync(session, database) ?? new List<Metadata.ObjectInfo>();

    /// <summary>The same, but null if the app could not read them. Then "not in the list" has no meaning.</summary>
    public static Task<List<Metadata.ObjectInfo>?> KnownObjectsAsync(ServerSession session, string database) =>
        GetAsync(Objects, Key(session, database), () => LoadObjectsAsync(session, database));

    /// <summary>The columns of a table or view. Empty if they are unknown (a CTE or #temp name, or no permission).</summary>
    public static async Task<List<Metadata.ColumnInfo>> ColumnsAsync(ServerSession session, string database, string schema, string table) =>
        await GetAsync(Columns, Key(session, database, schema, table), () => LoadColumnsAsync(session, database, schema, table))
        ?? new List<Metadata.ColumnInfo>();

    // For each server and login, because two logins can see different tables.
    private static string Prefix(ServerSession session) => session.Server + "\u001f" + session.UserLabel + "\u001f";

    private static string Key(ServerSession session, params string[] parts) => Prefix(session) + string.Join("\u001f", parts);

    /// <summary>Removes all loaded data for this server and login.</summary>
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

    /// <summary>After a run: removes the names of this server if the script can have changed tables or views.</summary>
    public static void ForgetIfChanged(ServerSession session, string script)
    {
        if (ChangesObjects(script)) Forget(session);
    }

    /// <summary>
    /// CREATE / ALTER / DROP of a table, view, synonym or function, sp_rename, or SELECT … INTO a real table.
    /// A false positive causes only a new load. Thus, this check matches more items, not fewer. But #temp tables do not count: each run of
    /// a script with CREATE TABLE #work would read all the names of the server again.
    /// </summary>
    public static bool ChangesObjects(string script) => DdlPattern().IsMatch(script);

    // In DROP TABLE #a, dbo.B, the second table counts. (?>…) keeps the search from a second try that sees "IF" or "#a" as a different name.
    private const string TempTable = @"(?:tempdb\s*\.\s*\w*\s*\.\s*)?(?>\#[\w@$#]+|\[\#[^\]]+\])";

    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+(?:OR\s+ALTER\s+)?(?:VIEW|SYNONYM|FUNCTION)\b|" +
                    $@"\b(?:CREATE|ALTER|DROP)(?>\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:{TempTable}\s*,\s*)*)(?!{TempTable}(?!\s*(?:--|/\*)))|" +
                    @"\bsp_rename\b|\bINTO\s+(?![#@])(?:\[[^\]]+\]|\w+)(?:\s*\.\s*(?:\[[^\]]+\]|\w+)){0,2}\s+FROM\b", RegexOptions.IgnoreCase)]
    private static partial Regex DdlPattern();

    /// <summary>
    /// The known value of a key, or a new load. A load that gives null failed, and it does not stay. The load must not remove itself: it can
    /// fail before it is in the dictionary, because SqlClient refuses a connection immediately if the one before it failed.
    /// </summary>
    internal static async Task<T?> GetAsync<T>(ConcurrentDictionary<string, Task<T?>> known, string key, Func<Task<T?>> load) where T : class
    {
        var task = known.GetOrAdd(key, _ => load());
        var value = await task;
        if (value == null) known.TryRemove(KeyValuePair.Create(key, task)); // only this load, not a newer one
        return value;
    }

    private static async Task<List<Metadata.ObjectInfo>?> LoadObjectsAsync(ServerSession session, string database)
    {
        try
        {
            // These lookups are independent. Run them at the same time (each on its own pooled connection).
            var tables = Metadata.GetObjectsAsync(session, database, Metadata.ObjectKind.Table);
            var views = Metadata.GetObjectsAsync(session, database, Metadata.ObjectKind.View);
            var synonyms = Metadata.GetSynonymsAsync(session, database);
            await Task.WhenAll(tables, views, synonyms);
            return tables.Result.Concat(views.Result).Concat(synonyms.Result).ToList();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<List<Metadata.ColumnInfo>?> LoadColumnsAsync(ServerSession session, string database, string schema, string table)
    {
        try
        {
            return await Metadata.GetColumnsAsync(session, database, schema, table);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
