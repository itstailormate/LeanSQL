namespace LeanSQL.Services;

/// <summary>
/// Handlers on the app-wide events of LeanSQL (theme, shortcuts, settings, catalog, runs). <see cref="Dispose"/> removes
/// all of them together. A static event keeps a reference to each listener. Thus, if a tab does not unsubscribe one handler,
/// the tab stays in memory after it closes. This class collects the handlers, so that one call removes all of them.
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

    public Subscriptions OnHistoryChanged(EventHandler handler) =>
        Add(handler, h => History.RunHistory.Current.Changed += h, h => History.RunHistory.Current.Changed -= h);

    private Subscriptions Add(EventHandler handler, Action<EventHandler> subscribe, Action<EventHandler> unsubscribe)
    {
        subscribe(handler);
        _undo.Add(() => unsubscribe(handler));
        return this;
    }

    /// <summary>Removes all handlers added until now. You can call it more than one time.</summary>
    public void Dispose()
    {
        foreach (var undo in _undo) undo();
        _undo.Clear();
    }
}
