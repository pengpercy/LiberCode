using System.Globalization;

namespace LiberCode.Core.Orchestration;

/// <summary>Analysis of a literal proposal. The preview is always a prefix of the original text, not rewritten Markdown.</summary>
public readonly record struct PlanProposalDisclosure(bool CanCollapse, int PreviewLength)
{
    public const int CharacterThreshold = 900;
    public const int LineThreshold = 20;
    private const int PreviewCharacters = 600;
    private const int PreviewVisibleLines = 10;
    // Bound leading/intervening blank lines too: the desktop preview shows literal text.
    private const int PreviewPhysicalLines = 16;

    public static PlanProposalDisclosure Analyze(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var lines = 1;
        var visiblePreviewLines = 0;
        var previewEnd = 0;
        var lineStart = 0;
        for (int i = 0; i <= body.Length; i++)
        {
            if (i < body.Length && body[i] is not ('\r' or '\n')) continue;
            if (lines <= PreviewPhysicalLines && visiblePreviewLines < PreviewVisibleLines &&
                !body.AsSpan(lineStart, i - lineStart).IsWhiteSpace())
            {
                visiblePreviewLines++;
                previewEnd = i;
            }
            if (i == body.Length) break;
            if (body[i] == '\r' && i + 1 < body.Length && body[i + 1] == '\n') i++;
            lines++;
            lineStart = i + 1;
        }

        if (body.Length <= CharacterThreshold && lines <= LineThreshold) return new(false, body.Length);
        int limit = Math.Min(previewEnd, PreviewCharacters);
        int prefix = 0;
        while (prefix < limit)
        {
            int length = StringInfo.GetNextTextElementLength(body.AsSpan(prefix));
            if (length > limit - prefix) break;
            prefix += length;
        }

        return new(true, prefix);
    }

    public bool HidesOccurrence(int offset, int length) =>
        CanCollapse && offset >= 0 && length > 0 && (long)offset + length > PreviewLength;
}
