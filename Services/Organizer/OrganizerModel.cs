using System.Text.Json.Serialization;

namespace LeanSQL.Services.Organizer;

/// <summary>Everything in organizer.json: the user's folders. Names only, no data, no passwords.</summary>
public sealed class OrganizerFile
{
    public List<OrganizerFolder> Folders { get; set; } = new();
}

/// <summary>A folder in the Table Organizer. Folders can be nested; each has its own colour (or none).</summary>
public sealed class OrganizerFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>"#RRGGBB", or null for the theme's normal icon colour. Subfolders don't inherit it.</summary>
    public string? Color { get; set; }

    public List<OrganizerFolder> Folders { get; set; } = new();
    public List<OrganizerTable> Tables { get; set; } = new();
}

/// <summary>A table the user dragged in, and the columns they picked (none = all columns).</summary>
public sealed class OrganizerTable
{
    public string Server { get; set; } = "";
    public string Database { get; set; } = "";
    public string Schema { get; set; } = "";
    public string Table { get; set; } = "";
    public List<string> Columns { get; set; } = new();

    [JsonIgnore]
    public string Display => $"{Schema}.{Table}";
}

/// <summary>How an organizer item looks: normal, dimmed (server not connected), or ⚠ not found.</summary>
public enum ItemState
{
    Ok,
    NotConnected,
    NotFound,

    /// <summary>Connected, but the database's table list couldn't be read: shown as normal.</summary>
    Unknown
}

/// <summary>A table brought in from the Servers view: the whole table, or one of its columns.</summary>
public sealed record DroppedTable(OrganizerTable Table, string? Column);

/// <summary>A table item together with the folder it's in (an item can only be moved or removed from its folder).</summary>
public sealed record TableInFolder(OrganizerTable Table, OrganizerFolder Folder);
