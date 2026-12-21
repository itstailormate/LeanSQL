namespace LeanSQL.Services;

/// <summary>
/// Handlers on LeanSQL's app-wide events (theme, shortcuts, settings, catalog), all removed together by
/// <see cref="Dispose"/>. A static event holds on to whatever listens to it, so a tab that forgot one
/// unsubscribe would stay in memory after closing; collecting them here makes that one call.
/// </summary>
public sealed class Subscriptions : IDisposable
{
    private readonly List<Action> _undo = new();

    public Subscriptions OnThemeChanged(EventHandler handler) =>
        Add(handler, h => Theme.Changed += h, h => Theme.Changed -= h);

    public Subscriptions OnShortcutsChanged(EventHandler handler) =>
        Add(handler, h => KeyBindings.Changed += h, h => KeyBindings.Changed -= h);

    public Subscriptions OnSettingsSaved(EventHandler handler) =>
        Add(handler, h => AppSettings.Saved += h, h => AppSettings.Saved -= h);

    public Subscriptions OnCatalogChanged(EventHandler handler) =>
        Add(handler, h => SqlCatalog.Changed += h, h => SqlCatalog.Changed -= h);

    public Subscriptions OnRunBoardChanged(EventHandler handler) =>
        Add(handler, h => Plans.RunBoard.Changed += h, h => Plans.RunBoard.Changed -= h);

    private Subscriptions Add(EventHandler handler, Action<EventHandler> subscribe, Action<EventHandler> unsubscribe)
    {
        subscribe(handler);
        _undo.Add(() => unsubscribe(handler));
        return this;
    }

    /// <summary>Removes every handler added so far; safe to call more than once.</summary>
    public void Dispose()
    {
        foreach (var undo in _undo) undo();
        _undo.Clear();
    }
}
