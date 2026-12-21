using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>
/// One value in the JSON viewer's tree. Children are made the first time they're asked for, so a large
/// document costs only what is opened. The documents behind the elements belong to the viewer, which
/// disposes them when it shows another value.
/// </summary>
public sealed partial class JsonNode : INotifyPropertyChanged
{
    private readonly JsonElement _element;
    private readonly Action<JsonDocument> _keepAlive;
    private IReadOnlyList<JsonNode>? _children;
    private bool _expanded;
    private bool _selected;

    private JsonNode(JsonElement element, JsonNode? parent, string? name, int? index, string path, bool insideString, Action<JsonDocument> keepAlive)
    {
        _element = element;
        Parent = parent;
        Name = name;
        Index = index;
        Path = path;
        InsideString = insideString;
        _keepAlive = keepAlive;
    }

    /// <summary>The root of a document.</summary>
    public static JsonNode Root(JsonElement element, Action<JsonDocument> keepAlive) =>
        new(element, null, null, null, "$", false, keepAlive) { IsExpanded = true };

    public JsonNode? Parent { get; }
    public string? Name { get; }
    public int? Index { get; }

    /// <summary>The SQL JSON path, e.g. $.tests[0]."unit price".</summary>
    public string Path { get; }

    /// <summary>Inside JSON that was stored as a string in another JSON value: its path isn't reachable with one SQL call.</summary>
    public bool InsideString { get; }

    public JsonValueKind Kind => _element.ValueKind;
    public bool IsContainer => Kind is JsonValueKind.Object or JsonValueKind.Array;
    public JsonElement Element => _element;

    /// <summary>"tests", "0", or the root's "JSON".</summary>
    public string Key => Name ?? (Index is { } i ? i.ToString() : InsideString ? "parsed" : "JSON");
    public bool IsArrayItem => Index != null;

    /// <summary>A scalar as JSON shows it ("text", 12.5, true, null); for a container, its size: { 3 } or [ 12 ].</summary>
    public string ValueText => Kind switch
    {
        JsonValueKind.Object => $"{{ {_element.EnumerateObject().Count()} }}",
        JsonValueKind.Array => $"[ {_element.GetArrayLength()} ]",
        JsonValueKind.String => Shorten(JsonSerializer.Serialize(_element.GetString(), Compact), 400),
        _ => _element.GetRawText()
    };

    /// <summary>The first few members of a closed container: code: "HBA1C", price: 12.5 …</summary>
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

    /// <summary>A string that holds JSON (an object or array), not yet opened as JSON.</summary>
    public bool CanParseInner => Kind == JsonValueKind.String && _children == null && (_holdsJson ??= Probe());

    private bool? _holdsJson;

    private bool Probe()
    {
        using var doc = InnerDocument();
        return doc != null;
    }

    /// <summary>Opens a string's JSON as this node's one child.</summary>
    public void ParseInner()
    {
        if (Kind != JsonValueKind.String || InnerDocument() is not { } doc) return;
        _keepAlive(doc);
        _children = new[] { new JsonNode(doc.RootElement, this, null, null, "$", true, _keepAlive) { IsExpanded = true } };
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
            .Select(p => new JsonNode(p.Value, this, p.Name, null, Path + Member(p.Name), InsideString, _keepAlive)).ToList(),
        JsonValueKind.Array => _element.EnumerateArray()
            .Select((v, i) => new JsonNode(v, this, null, i, $"{Path}[{i}]", InsideString, _keepAlive)).ToList(),
        _ => Array.Empty<JsonNode>()
    };

    /// <summary>.name, or ."odd name" when it isn't a plain identifier (SQL Server's path syntax).</summary>
    private static string Member(string name) =>
        PlainName().IsMatch(name) ? "." + name : ".\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    [GeneratedRegex(@"^[A-Za-z_$][A-Za-z0-9_$]*$")]
    private static partial Regex PlainName();

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Brief(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => "{…}",
        JsonValueKind.Array => "[…]",
        JsonValueKind.String => Shorten(JsonSerializer.Serialize(e.GetString(), Compact), 30),
        _ => e.GetRawText()
    };

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    /// <summary>Opens every node down to <paramref name="budget"/> nodes (a huge document stays usable); returns what's left.</summary>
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

    /// <summary>Nodes whose key or value contains <paramref name="text"/>, in document order (inside opened strings too).</summary>
    public IEnumerable<JsonNode> Find(string text)
    {
        if (Parent != null && (Key.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                               (!IsContainer && ValueText.Contains(text, StringComparison.OrdinalIgnoreCase))))
            yield return this;
        if (!IsContainer && _children == null) yield break;
        foreach (var child in Children)
            foreach (var hit in child.Find(text))
                yield return hit;
    }

    /// <summary>The value as JSON text: indented or on one line.</summary>
    public string ToJson(bool indented) =>
        JsonSerializer.Serialize(_element, new JsonSerializerOptions { WriteIndented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
