namespace LeanSQL.Services;

/// <summary>
/// Items selected with Ctrl+click (tables in the Servers view and in the Table Organizer). <c>mark</c> shows or hides the
/// selected look of an item. <c>together</c> (optional) tells which items you can select together. If you select an item that
/// does not go with the other items, a new set starts.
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

    /// <summary>A Ctrl+click. The first Ctrl+click also adds the item that was already selected, the same as in Windows Explorer.</summary>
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

    /// <summary>Removes the selected items that are no longer valid (for example, tables that an edit removed).</summary>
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
