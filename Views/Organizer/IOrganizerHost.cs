using LeanSQL.Explorer;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>What the Table Organizer asks of the main window, which owns the sessions, tabs and the Servers view.</summary>
public interface IOrganizerHost
{
    /// <summary>The explorer's table node when the table's server is connected, else null (a drag then carries no table).</summary>
    ExplorerNode? NodeFor(OrganizerTable table);

    void SelectTop(OrganizerTable table);

    /// <summary>Tables in Visual Query, one per connected server. <paramref name="what"/> names them in dialogs.</summary>
    void OpenInVisualQuery(string what, IReadOnlyList<OrganizerTable> tables);

    void ShowInServers(OrganizerTable table);
    void InsertName(OrganizerTable table);
    void CopyName(OrganizerTable table);
}
