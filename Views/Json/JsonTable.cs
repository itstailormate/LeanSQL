using System.Text.Json;

namespace LeanSQL.Views.Json;

/// <summary>
/// An array of objects as a table: one row for each item. Nested objects become columns with their path, for example
/// "question.code". Nested arrays stay JSON in one cell. Pure.
/// </summary>
public sealed record JsonTable(IReadOnlyList<string> Columns, IReadOnlyList<string?[]> Rows)
{
    /// <summary>The columns come from this number of items at the start of the array.</summary>
    private const int SampleItems = 200;

    /// <summary>Returns null if <paramref name="array"/> is not an array, is empty, or has an item that is not an object.</summary>
    public static JsonTable? From(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return null;
        var items = array.EnumerateArray().ToList();
        if (items.Count == 0 || items.Any(i => i.ValueKind != JsonValueKind.Object)) return null;

        var root = new Key("", null);
        foreach (var item in items.Take(SampleItems)) root.Add(item);
        var columns = root.Columns().ToList();
        return new JsonTable(columns.Select(c => c.Path).ToList(), items.Select(item => columns.Select(c => c.Read(item)).ToArray()).ToList());
    }

    /// <summary>
    /// One key of the items, with the keys of the objects in it. The tree keeps the columns of one object together, also
    /// if a later item has more keys.
    /// </summary>
    private sealed class Key(string name, Key? parent)
    {
        private readonly List<Key> _children = new();
        private bool _hasValue; // an item has a value here that is not null and not an object with keys

        public string Path => parent is { Path.Length: > 0 } ? $"{parent.Path}.{name}" : name;

        public void Add(JsonElement value)
        {
            if (!HasKeys(value))
            {
                _hasValue |= value.ValueKind != JsonValueKind.Null;
                return;
            }
            foreach (var property in value.EnumerateObject())
            {
                var child = _children.Find(c => c.Is(property.Name));
                if (child == null) _children.Add(child = new Key(property.Name, this));
                child.Add(property.Value);
            }
        }

        private bool Is(string other) => name == other;

        /// <summary>The keys that are columns. A key with only nulls and objects is not a column, because its children show the values.</summary>
        public IEnumerable<Key> Columns()
        {
            if (parent != null && (_hasValue || _children.Count == 0)) yield return this;
            foreach (var child in _children)
                foreach (var column in child.Columns())
                    yield return column;
        }

        /// <summary>The cell of this column in <paramref name="item"/>. Null if there is no value, or if the children show it.</summary>
        public string? Read(JsonElement item) =>
            Find(item) is not { } value || (_children.Count > 0 && HasKeys(value)) ? null : value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => value.GetString(),
                _ => value.GetRawText()
            };

        private JsonElement? Find(JsonElement item)
        {
            if (parent == null) return item;
            if (parent.Find(item) is not { } owner || owner.ValueKind != JsonValueKind.Object) return null;
            return owner.TryGetProperty(name, out var value) ? value : (JsonElement?)null;
        }

        private static bool HasKeys(JsonElement value) => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any();
    }
}
