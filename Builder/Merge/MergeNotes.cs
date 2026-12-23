namespace LeanSQL.Builder.Merge;

/// <summary>A change that the merge makes, in words for the user. A warning can change the rows or needs a decision.</summary>
public sealed record MergeNote(string Text, bool IsWarning = false);

/// <summary>The notes, in the sequence of the window.</summary>
internal sealed class MergeNotes(IEnumerable<MergeNote>? before = null)
{
    private readonly List<MergeNote> _all = new(before ?? Array.Empty<MergeNote>());

    public IReadOnlyList<MergeNote> All => _all;

    public void Add(string text) => _all.Add(new MergeNote(text));

    public void Warn(string text) => _all.Add(new MergeNote(text, IsWarning: true));
}
