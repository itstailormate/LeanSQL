namespace LeanSQL.Builder;

public enum JoinKind { Inner, Left, Right, Full }

/// <summary>
/// A join between two sources. Read <see cref="Kind"/> as "First KIND JOIN Second".
/// For example, Left keeps all rows of <see cref="First"/>.
/// </summary>
public sealed class Join
{
    public required BuilderTable First { get; init; }
    public required BuilderTable Second { get; init; }
    public JoinKind Kind { get; set; } = JoinKind.Inner;
    public List<Condition> Conditions { get; init; } = new();

    public bool Connects(BuilderTable a, BuilderTable b) => (First == a && Second == b) || (First == b && Second == a);
    public bool Touches(BuilderTable t) => First == t || Second == t;

    /// <summary>The source on the other side of <paramref name="t"/>.</summary>
    public BuilderTable Other(BuilderTable t) => First == t ? Second : First;

    public Join Clone() => new()
    {
        First = First,
        Second = Second,
        Kind = Kind,
        Conditions = Conditions.Select(c => c.Clone()).ToList()
    };
}
