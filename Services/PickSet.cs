namespace LeanSQL.Services;

/// <summary>
/// Items picked with Ctrl+click (tables in the Servers view and in the Table Organizer). <c>mark</c> shows or hides an
/// item's picked look; <c>together</c>, when given, says which items may be picked together: picking one that
/// doesn't go with the others starts a new set.
/// </summary>
public sealed class PickSet<T> where T : class
{
    private readonly List<T> _items = new();
    private readonly Action<T, bool> _mark;
    private readonly Func<T, T, bool>? _together;

    public PickSet(Action<T, bool> mark, Func<T, T, bool>? together = null)
    {
        _mark = mark;
        _together = together;
    }

    public IReadOnlyList<T> Items => _items;

    public bool Contains(T item) => _items.Contains(item);

    /// <summary>A Ctrl+click: the first one also takes the item that was already selected, as in Windows Explorer.</summary>
    public void CtrlClick(T clicked, T? current)
    {
        if (_items.Count == 0 && current != null && !ReferenceEquals(current, clicked)) Toggle(current);
        Toggle(clicked);
    }

    public void Toggle(T item)
    {
        if (_items.Remove(item))
        {
            _mark(item, false);
            return;
        }
        if (_items.Count > 0 && _together != null && !_together(_items[0], item)) Clear();
        _items.Add(item);
        _mark(item, true);
    }

    /// <summary>Drops the picks that no longer pass (e.g. tables removed by an edit).</summary>
    public void KeepOnly(Func<T, bool> keep)
    {
        foreach (var item in _items.Where(i => !keep(i)).ToList())
        {
            _items.Remove(item);
            _mark(item, false);
        }
    }

    public void Clear()
    {
        foreach (var item in _items) _mark(item, false);
        _items.Clear();
    }
}
