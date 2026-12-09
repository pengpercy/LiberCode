using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>A bounded read-only hover projection; never persisted as the task's result.</summary>
public readonly record struct NativeAgentResultPreview(string Text, bool IsOmitted)
{
    public const int MaximumDisplayCharacters = 280;
    private const string Omission = "…";

    public string DisplayText => IsOmitted ? Text + Omission : Text;

    public static NativeAgentResultPreview FromSummary(string? summary)
    {
        if (string.IsNullOrEmpty(summary)) return new("", false);
        var preview = new StringBuilder(Math.Min(summary.Length, MaximumDisplayCharacters));
        var gap = false;
        Span<char> encoded = stackalloc char[2];
        var remaining = summary.AsSpan();
        while (!remaining.IsEmpty)
        {
            var width = StringInfo.GetNextTextElementLength(remaining);
            var segment = remaining[..width];
            if (IsWhitespace(segment))
            {
                gap = preview.Length > 0;
                remaining = remaining[width..];
                continue;
            }
            if (preview.Length + width + (gap ? 1 : 0) > MaximumDisplayCharacters)
            {
                // The next cluster will not fit. Retire an earlier *whole*
                // cluster if needed to reserve room for the visible marker.
                var clipped = ComposerContextPresentation.GraphemePrefix(preview.ToString(), MaximumDisplayCharacters - Omission.Length);
                return new(TrimTrailingGraphemeSpace(clipped), true);
            }
            if (gap) preview.Append(' ');
            foreach (var rune in segment.EnumerateRunes())
            {
                var length = rune.EncodeToUtf16(encoded);
                preview.Append(encoded[..length]);
            }
            gap = false;
            remaining = remaining[width..];
        }
        return new(preview.ToString(), false);
    }

    private static string TrimTrailingGraphemeSpace(string text)
    {
        var kept = 0;
        for (var offset = 0; offset < text.Length;)
        {
            var elementLength = StringInfo.GetNextTextElementLength(text.AsSpan(offset));
            offset += elementLength;
            // Remove the *whole* final grapheme when its final scalar is whitespace;
            // leaving a detached Prepend scalar could alter the omission marker.
            if (Rune.DecodeLastFromUtf16(text.AsSpan(offset - elementLength, elementLength), out var last, out _) !=
                System.Buffers.OperationStatus.Done || !Rune.IsWhiteSpace(last)) kept = offset;
        }
        return text[..kept];
    }

    private static bool IsWhitespace(ReadOnlySpan<char> segment)
    {
        foreach (var rune in segment.EnumerateRunes())
            if (!Rune.IsWhiteSpace(rune)) return false;
        return true;
    }
}
