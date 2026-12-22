namespace LeanSQL.Builder.OpenJson;

/// <summary>
/// The keys that the user selected in the JSON viewer. The writer opens with these keys selected.
/// <see cref="WithNested"/> also takes the keys below a path: a value that is null in one row can be an object in others.
/// </summary>
public sealed record KeyPick(IReadOnlyCollection<string> Paths, bool WithNested = false)
{
    public bool Takes(KeySample key) =>
        Paths.Contains(key.Path) ||
        (WithNested && !key.IsJson && Paths.Any(path => key.Path.StartsWith(path + ".", StringComparison.Ordinal)));
}
