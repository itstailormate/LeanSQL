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
}
