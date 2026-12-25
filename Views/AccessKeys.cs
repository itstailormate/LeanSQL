namespace LeanSQL.Views;

/// <summary>
/// WPF reads an underscore in the text of a button, a checkbox or a menu item as the mark of an access key, and does not show it:
/// db_owner shows as dbowner. Lists and column headers do not do this.
/// </summary>
public static class AccessKeys
{
    /// <summary>The text for such a control, with all its underscores.</summary>
    public static string Literal(string text) => text.Replace("_", "__");
}
