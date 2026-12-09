namespace LiberCode.Core.Orchestration;

/// <summary>Normalized range across realized selectable text blocks in one transcript body.</summary>
public readonly record struct TranscriptSelectionRange(int First, int Start, int Last, int End)
{
    public static TranscriptSelectionRange? Normalize(int blockCount, int anchor, int start, int extent, int end)
    {
        // A detached or recycled text block is not part of this body anymore.
        if (blockCount <= 0 || (uint)anchor >= (uint)blockCount || (uint)extent >= (uint)blockCount ||
            start < 0 || end < 0) return null;
        return anchor > extent || anchor == extent && start > end
            ? new(extent, end, anchor, start)
            : new(anchor, start, extent, end);
    }
}
