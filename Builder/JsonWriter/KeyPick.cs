namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// The keys that start selected in the writer. <see cref="WithNested"/> also takes the keys below a path: a value that is null
/// in one row can be an object in others.
/// </summary>
public sealed record KeyPick(IReadOnlyCollection<string> Paths, bool WithNested = false)
{
    /// <summary>The value at the end of these keys, and all keys below it. Without members, these are all keys.</summary>
    public static KeyPick Below(params string[] members) => new(new[] { JsonPaths.Of(members) }, WithNested: true);

    /// <summary>
    /// The keys to select. A nested list below a path is not one of them, but if there are only nested lists, they are. Thus,
    /// the writer does not open without the value that the user selected.
    /// </summary>
    /// <param name="isList">True for a key that this kind of query can only return as JSON.</param>
    public IReadOnlyList<KeySample> From(IReadOnlyList<KeySample> keys, Func<KeySample, bool> isList)
    {
        var picked = keys.Where(k => IsPath(k) || IsBelow(k)).ToList();
        var taken = picked.Where(k => IsPath(k) || !isList(k)).ToList();
        return taken.Count > 0 ? taken : picked;
    }

    private bool IsPath(KeySample key) => Paths.Contains(key.Path);

    private bool IsBelow(KeySample key) => WithNested && Paths.Any(path => key.Path.StartsWith(path + ".", StringComparison.Ordinal));
}
