using LeanSQL.Explorer;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>
/// The functions that the Table Organizer needs from the main window. The main window owns the sessions, tabs and the
/// Servers view.
/// </summary>
public interface IOrganizerHost
{
    /// <summary>The table node of the explorer if the server of the table is connected. If not, null (then a drag has no table).</summary>
    ExplorerNode? NodeFor(OrganizerTable table);

    void SelectTop(OrganizerTable table);

    /// <summary>Tables in Visual Query, one for each connected server. <paramref name="what"/> gives their name in dialogs.</summary>
    void OpenInVisualQuery(string what, IReadOnlyList<OrganizerTable> tables);

    void ShowInServers(OrganizerTable table);
    void InsertName(OrganizerTable table);
    void CopyName(OrganizerTable table);
}
