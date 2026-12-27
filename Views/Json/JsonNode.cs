using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Media;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>
/// One value in the tree of the JSON viewer. The app makes the children the first time that a caller asks for them. Thus, a large
/// document uses only the resources for the opened parts. The viewer owns the documents of the elements. It
/// disposes them when it shows a different value.
/// </summary>
public sealed class JsonNode : INotifyPropertyChanged
{
    private readonly JsonElement _element;
    private readonly Action<JsonDocument> _keepAlive;
    private IReadOnlyList<JsonNode>? _children;
    private bool _expanded;
    private bool _selected;

    private JsonNode(JsonElement element, JsonNode? parent, string? name, int? index, bool insideString, Action<JsonDocument> keepAlive)
    {
        _element = element;
        Parent = parent;
        Name = name;
        Index = index;
        InsideString = insideString;
        _keepAlive = keepAlive;
    }

    /// <summary>The root of a document.</summary>
    public static JsonNode Root(JsonElement element, Action<JsonDocument> keepAlive) =>
        new(element, null, null, null, false, keepAlive) { IsExpanded = true };

    public JsonNode? Parent { get; }
    public string? Name { get; }
    public int? Index { get; }

    /// <summary>The SQL JSON path, for example $.tests[0]."unit price".</summary>
    public string Path => Index is { } i ? $"{Parent!.Path}[{i}]" : Name is { } name ? Parent!.Path + JsonPaths.Member(name) : "$";

    /// <summary>The keys from the root to this value. An array index is null.</summary>
    public IReadOnlyList<string?> Segments => Parent == null ? Array.Empty<string?>() : Parent.Segments.Append(Name).ToList();

    /// <summary>
    /// True if the value is in JSON that was stored as a string in a different JSON value. One SQL call cannot get to
    /// its path.
    /// </summary>
    public bool InsideString { get; }

    public JsonValueKind Kind => _element.ValueKind;
    public bool IsContainer => Kind is JsonValueKind.Object or JsonValueKind.Array;
    public JsonElement Element => _element;

    /// <summary>"tests", "0", or "JSON" for the root.</summary>
    public string Key => Name ?? (Index is { } i ? i.ToString() : InsideString ? "parsed" : "JSON");
    public bool IsArrayItem => Index != null;

    /// <summary>A scalar as JSON shows it ("text", 12.5, true, null). For a container, its size: { 3 } or [ 12 ].</summary>
    public string ValueText => Kind switch
    {
        JsonValueKind.Object => $"{{ {_element.EnumerateObject().Count()} }}",
        JsonValueKind.Array => $"[ {_element.GetArrayLength()} ]",
        JsonValueKind.String => Quoted(_element.GetString()!, 400),
        _ => _element.GetRawText()
    };

    /// <summary>The first few members of a closed container: code: "A-100", price: 12.5 …</summary>
    public string Summary
    {
        get
        {
            if (!IsContainer || IsExpanded) return "";
            var items = Kind == JsonValueKind.Object
                ? _element.EnumerateObject().Take(3).Select(p => $"{p.Name}: {Brief(p.Value)}")
                : _element.EnumerateArray().Take(3).Select(Brief);
            var more = (Kind == JsonValueKind.Object ? _element.EnumerateObject().Count() : _element.GetArrayLength()) > 3 ? " …" : "";
            return string.Join(", ", items) + more;
        }
    }

    public Brush ValueBrush => Theme.Brush(Kind switch
    {
        JsonValueKind.String => "Syntax.String",
        JsonValueKind.Number => "Syntax.Number",
        JsonValueKind.True or JsonValueKind.False => "Syntax.Keyword",
        JsonValueKind.Null => "Lean.MutedBrush",
        _ => "Lean.MutedBrush"
    });

    public IReadOnlyList<JsonNode> Children => _children ??= MakeChildren();

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Raise(nameof(IsExpanded));
            Raise(nameof(Summary));
        }
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Raise(nameof(IsSelected));
        }
    }

    /// <summary>A string that contains JSON (an object or array), not yet opened as JSON.</summary>
    public bool CanParseInner => Kind == JsonValueKind.String && _children == null && (_holdsJson ??= Probe());

    private bool? _holdsJson;

    private bool Probe()
    {
        using var doc = InnerDocument();
        return doc != null;
    }

    /// <summary>Opens the JSON of a string as the only child of this node.</summary>
    public void ParseInner()
    {
        if (Kind != JsonValueKind.String || InnerDocument() is not { } doc) return;
        _keepAlive(doc);
        _children = new[] { new JsonNode(doc.RootElement, this, null, null, true, _keepAlive) { IsExpanded = true } };
        Raise(nameof(Children));
        Raise(nameof(CanParseInner));
        IsExpanded = true;
    }

    private JsonDocument? InnerDocument()
    {
        var text = _element.GetString();
        if (text == null || text.TrimStart() is not ['{' or '[', ..]) return null;
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
    }

    private IReadOnlyList<JsonNode> MakeChildren() => Kind switch
    {
        JsonValueKind.Object => _element.EnumerateObject()
            .Select(p => new JsonNode(p.Value, this, p.Name, null, InsideString, _keepAlive)).ToList(),
        JsonValueKind.Array => _element.EnumerateArray()
            .Select((v, i) => new JsonNode(v, this, null, i, InsideString, _keepAlive)).ToList(),
        _ => Array.Empty<JsonNode>()
    };

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Brief(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => "{…}",
        JsonValueKind.Array => "[…]",
        JsonValueKind.String => Quoted(e.GetString()!, 30),
        _ => e.GetRawText()
    };

    /// <summary>The start of a text as JSON. It converts only the part that shows, because a text can have millions of characters.</summary>
    private static string Quoted(string text, int max)
    {
        var json = JsonSerializer.Serialize(text.Length <= max ? text : text[..max], Compact);
        return json.Length <= max ? json : json[..max] + "…";
    }

    /// <summary>
    /// Opens all nodes, to a maximum of <paramref name="budget"/> nodes (thus, a very large document stays usable).
    /// Returns the remaining budget.
    /// </summary>
    public int ExpandAll(int budget)
    {
        if (!IsContainer && _children == null) return budget;
        IsExpanded = true;
        budget -= 1;
        foreach (var child in Children)
        {
            if (budget <= 0) break;
            budget = child.ExpandAll(budget);
        }
        return budget;
    }

    public void CollapseAll()
    {
        if (_children == null) return;
        foreach (var child in _children) child.CollapseAll();
        if (Parent != null) IsExpanded = false;
    }

    /// <summary>The nodes whose key or value contains <paramref name="text"/>, in document sequence (also in opened strings).</summary>
    public IEnumerable<JsonNode> Find(string text)
    {
        if (Parent != null && (Key.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                               (!IsContainer && ValueHas(text))))
            yield return this;
        if (!IsContainer && _children == null) yield break;
        foreach (var child in Children)
            foreach (var hit in child.Find(text))
                yield return hit;
    }

    /// <summary>Searches the text as it shows ("a\"b"), and also the full text itself, because a long one shows only its start.</summary>
    private bool ValueHas(string text) => ValueText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        (Kind == JsonValueKind.String && _element.GetString()!.Contains(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value as JSON text: indented or on one line.</summary>
    public string ToJson(bool indented) =>
        JsonSerializer.Serialize(_element, new JsonSerializerOptions { WriteIndented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
