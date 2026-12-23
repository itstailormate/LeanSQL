using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// One key of the items of an array, with the keys of the objects in it. The tree keeps the columns of one object
/// together, also if a later item has more keys. The root has no name and no parent. Pure.
/// </summary>
internal sealed class JsonKey(string name, JsonKey? parent)
{
    private readonly List<JsonKey> _children = new();
    private readonly Dictionary<string, JsonKey> _byName = new(); // the same keys: an object can have thousands of them
    private bool _hasValue; // an item has a value here that is not null and not an object with keys

    /// <summary>The columns of these items together. An item that is not an object has no keys.</summary>
    public static IReadOnlyList<JsonKey> ColumnsOf(IEnumerable<JsonElement> items)
    {
        var root = new JsonKey("", null);
        foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object)) root.Add(item);
        return root.Columns().ToList();
    }

    /// <summary>The columns of these items with their values. <paramref name="count"/> is the number that the share uses.</summary>
    public static IEnumerable<KeySample> SamplesOf(IReadOnlyList<JsonElement> items, int count) =>
        ColumnsOf(items).Select(key => new KeySample(key.Members, items.Select(key.Value).OfType<JsonElement>().ToList(), count));

    /// <summary>The keys from the item to this key.</summary>
    public IReadOnlyList<string> Members => parent == null ? Array.Empty<string>() : parent.Members.Append(name).ToList();

    /// <summary>Adds the keys of an item (or of an object in it).</summary>
    private void Add(JsonElement value)
    {
        if (!HasKeys(value))
        {
            _hasValue |= value.ValueKind != JsonValueKind.Null;
            return;
        }
        foreach (var property in value.EnumerateObject())
        {
            if (!_byName.TryGetValue(property.Name, out var child))
            {
                child = _byName[property.Name] = new JsonKey(property.Name, this);
                _children.Add(child);
            }
            child.Add(property.Value);
        }
    }

    /// <summary>The keys that are columns. A key with only nulls and objects is not a column, because its children show the values.</summary>
    private IEnumerable<JsonKey> Columns()
    {
        if (parent != null && (_hasValue || _children.Count == 0)) yield return this;
        foreach (var child in _children)
            foreach (var column in child.Columns())
                yield return column;
    }

    /// <summary>The value of this column in <paramref name="item"/>. Null if there is no value, or if the children show it.</summary>
    public JsonElement? Value(JsonElement item) =>
        Find(item) is not { } value || value.ValueKind == JsonValueKind.Null || (_children.Count > 0 && HasKeys(value)) ? null : value;

    /// <summary>The value as the text of a cell.</summary>
    public string? Read(JsonElement item) =>
        Value(item) is not { } value ? null : value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();

    private JsonElement? Find(JsonElement item)
    {
        if (parent == null) return item;
        if (parent.Find(item) is not { } owner || owner.ValueKind != JsonValueKind.Object) return null;
        return owner.TryGetProperty(name, out var value) ? value : (JsonElement?)null;
    }

    private static bool HasKeys(JsonElement value) => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any();
}
