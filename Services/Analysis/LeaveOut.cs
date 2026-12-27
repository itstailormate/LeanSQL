using LeanSQL.Models;

namespace LeanSQL.Services.Analysis;

/// <summary>
/// The schemas that the database analysis window does not include in numbers, lists and drawings. The settings keep
/// them for each server and database.
/// </summary>
public static class LeaveOut
{
    /// <summary>"server|database". The server comparison is the same as in the Connect dialog.</summary>
    public static string Key(string server, string database) => ConnectionProfile.NormalizeServer(server) + "|" + database;

    public static IReadOnlyList<string> For(AppSettings settings, string server, string database) =>
        settings.AnalysisLeaveOut?.GetValueOrDefault(Key(server, database)) ?? [];

    /// <summary>Changes only the settings object. The caller saves it.</summary>
    public static void Store(AppSettings settings, string server, string database, IReadOnlyList<string> schemas)
    {
        settings.AnalysisLeaveOut ??= new Dictionary<string, List<string>>();
        settings.AnalysisLeaveOut[Key(server, database)] = schemas.ToList();
    }

    /// <summary>
    /// The picture without the tables in <paramref name="schemas"/>, and without the foreign keys and indexes that
    /// touch them.
    /// </summary>
    public static DatabasePicture Apply(DatabasePicture picture, IReadOnlyCollection<string> schemas)
    {
        if (schemas.Count == 0) return picture;
        var hidden = new HashSet<string>(schemas, StringComparer.OrdinalIgnoreCase);
        var tables = picture.Tables.Where(t => !hidden.Contains(t.Schema)).ToList();
        var kept = tables.Select(t => t.ObjectId).ToHashSet();
        return new DatabasePicture(tables,
            picture.ForeignKeys.Where(f => kept.Contains(f.ChildId) && kept.Contains(f.ParentId)).ToList(),
            picture.Indexes.Where(i => kept.Contains(i.ObjectId)).ToList());
    }
}
