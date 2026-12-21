using LeanSQL.Models;

namespace LeanSQL.Services.Analysis;

/// <summary>
/// Schemas the database analysis window leaves out of every number, list and drawing. Remembered per server and database in
/// settings; a database never set up gets <see cref="Default"/>.
/// </summary>
public static class LeaveOut
{
    public static IReadOnlyList<string> Default { get; } = [];

    /// <summary>"server|database", the server compared the way the Connect dialog compares servers.</summary>
    public static string Key(string server, string database) => ConnectionProfile.NormalizeServer(server) + "|" + database;

    public static IReadOnlyList<string> For(AppSettings settings, string server, string database) =>
        settings.AnalysisLeaveOut?.GetValueOrDefault(Key(server, database)) ?? Default;

    /// <summary>Changes the settings object only; the caller saves.</summary>
    public static void Store(AppSettings settings, string server, string database, IReadOnlyList<string> schemas)
    {
        settings.AnalysisLeaveOut ??= new Dictionary<string, List<string>>();
        settings.AnalysisLeaveOut[Key(server, database)] = schemas.ToList();
    }

    /// <summary>The picture without tables in <paramref name="schemas"/> and without any foreign key or index touching them.</summary>
    public static DatabasePicture Apply(DatabasePicture picture, IReadOnlyCollection<string> schemas)
    {
        if (schemas.Count == 0) return picture;
        var hidden = new HashSet<string>(schemas, StringComparer.OrdinalIgnoreCase);
        var tables = picture.Tables.Where(t => !hidden.Contains(t.Schema)).ToList();
        var kept = tables.Select(t => t.ObjectId).ToHashSet();
        return picture with
        {
            Tables = tables,
            ForeignKeys = picture.ForeignKeys.Where(f => kept.Contains(f.ChildId) && kept.Contains(f.ParentId)).ToList(),
            Indexes = picture.Indexes.Where(i => kept.Contains(i.ObjectId)).ToList(),
        };
    }
}
