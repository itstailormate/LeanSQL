using LeanSQL.Builder;

namespace LeanSQL.Services;

/// <summary>The database where a new query or an opened file starts.</summary>
internal static class StartDatabase
{
    /// <summary>
    /// The database of the active tab, then the database selected in the explorer. Each one counts only if it is of the same
    /// <paramref name="session"/>: a different server can have a database with the same name. Null: the default database of the login. Pure.
    /// </summary>
    /// <param name="tab">The active tab. Its database is null if it does not count, for example an empty Visual Query.</param>
    /// <param name="selected">The selected item of the explorer.</param>
    public static string? For(ServerSession session, (ServerSession Session, string? Database)? tab, (ServerSession Session, string? Database)? selected) =>
        Of(session, tab) ?? Of(session, selected);

    private static string? Of(ServerSession session, (ServerSession Session, string? Database)? place) =>
        place is { } p && p.Session == session ? p.Database : null;

    /// <summary>The user connected again to a server that is already connected. Null: no new query opens. Pure.</summary>
    /// <param name="openTab">False if the caller opens its own tab (Table Organizer, history).</param>
    /// <param name="requested">The database that the user asked for. Empty if there is none.</param>
    /// <param name="connected">The database of the open connection.</param>
    /// <param name="hasTab">The server has a tab.</param>
    /// <param name="active">The database of the active tab. Null if that tab is of a different connection.</param>
    public static string? AfterReconnect(bool openTab, string requested, string connected, bool hasTab, string? active)
    {
        if (!openTab) return null;
        var database = string.IsNullOrWhiteSpace(requested) ? null : requested;
        if (!hasTab) return database ?? connected;
        return database.IsSameName(active) ? null : database;
    }
}
