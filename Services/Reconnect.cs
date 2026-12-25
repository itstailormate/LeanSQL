using LeanSQL.Builder;

namespace LeanSQL.Services;

/// <summary>A new query that opens after the user connected again to a server that is already connected.</summary>
/// <param name="Database">The database where the query opens.</param>
internal sealed record Reconnect(string Database)
{
    /// <summary>The new query, or null if no query opens. Pure.</summary>
    /// <param name="openTab">False if the caller opens its own tab (Table Organizer, history).</param>
    /// <param name="requested">The database that the user asked for. Empty if there is none.</param>
    /// <param name="connected">The database of the open connection.</param>
    /// <param name="hasTab">The server has a tab.</param>
    /// <param name="active">The database of the active tab. Null if that tab is of a different connection.</param>
    public static Reconnect? NewQuery(bool openTab, string requested, string connected, bool hasTab, string? active)
    {
        if (!openTab) return null;
        var database = string.IsNullOrWhiteSpace(requested) ? null : requested;
        if (!hasTab) return new Reconnect(database ?? connected);
        return database == null || database.IsSameName(active) ? null : new Reconnect(database);
    }
}
