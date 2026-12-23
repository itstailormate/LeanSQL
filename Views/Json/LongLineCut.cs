using ICSharpCode.AvalonEdit.Rendering;

namespace LeanSQL.Views.Json;

/// <summary>
/// Shows only the start of a very long line in an editor. WPF needs a very long time to draw a line with, for example, a file as
/// text. The document keeps the full line. Thus, a copy is complete, and positions stay correct.
/// </summary>
internal sealed class LongLineCut : VisualLineElementGenerator
{
    private const int ShownChars = 5_000;

    /// <summary>A line that is only a little longer shows in full.</summary>
    private const int MinCut = 200;

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var line = CurrentContext.VisualLine.LastDocumentLine;
        if (line.Length < ShownChars + MinCut || startOffset >= line.EndOffset) return -1;
        return Math.Max(startOffset, line.Offset + ShownChars);
    }

    public override VisualLineElement ConstructElement(int offset)
    {
        var rest = CurrentContext.VisualLine.LastDocumentLine.EndOffset - offset;
        return new FormattedTextElement($"… ({rest:N0} more characters, a copy has all of them)", rest);
    }
}
