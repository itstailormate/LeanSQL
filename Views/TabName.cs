namespace LeanSQL.Views;

/// <summary>
/// The name on a tab: the name that the user gave, or the automatic one ("Query 2", "orders.sql"). A new name changes only the tab, never a
/// file. Pure.
/// </summary>
internal sealed class TabName(Func<string> automatic)
{
    public const int MaxLength = 60; // a longer name hides the other tabs

    /// <summary>The name that the user gave. Null if the tab has its automatic name.</summary>
    public string? Given { get; private set; }

    public string Text => Given ?? automatic();

    /// <summary>Gives the tab a name. An empty one, or the automatic one, brings the automatic name back.</summary>
    public void Give(string typed)
    {
        var name = typed.Trim();
        Given = name.Length == 0 || name == automatic() ? null : name;
    }

    public void Forget() => Given = null;
}
