using System.Text.Json.Serialization;

namespace LeanSQL.Services.Organizer;

/// <summary>All data in organizer.json: the folders of the user. Only names, with no data and no passwords.</summary>
public sealed class OrganizerFile
{
    public List<OrganizerFolder> Folders { get; set; } = new();
}

/// <summary>A folder in the Table Organizer. Folders can be nested. Each folder has its own colour (or no colour).</summary>
public sealed class OrganizerFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>"#RRGGBB", or null for the normal icon colour of the theme. Subfolders do not inherit it.</summary>
    public string? Color { get; set; }

    public List<OrganizerFolder> Folders { get; set; } = new();
    public List<OrganizerTable> Tables { get; set; } = new();
}

/// <summary>A table that the user dragged in, and the columns that the user selected (none = all columns).</summary>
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

/// <summary>The look of an organizer item: normal, dimmed (the server is not connected), or ⚠ not found.</summary>
public enum ItemState
{
    Ok,
    NotConnected,
    NotFound,

    /// <summary>Connected, but the app could not read the table list of the database. The item shows as normal.</summary>
    Unknown
}

/// <summary>A table from the Servers view: the full table, or one of its columns.</summary>
public sealed record DroppedTable(OrganizerTable Table, string? Column);

/// <summary>A table item together with its folder (you can move or remove an item only from its folder).</summary>
public sealed record TableInFolder(OrganizerTable Table, OrganizerFolder Folder);
