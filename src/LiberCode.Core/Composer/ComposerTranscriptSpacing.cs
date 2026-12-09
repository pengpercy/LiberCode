using System.Buffers;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

/// <summary>Joins an accepted transcript at the existing end-of-draft insertion point.</summary>
public static class ComposerTranscriptSpacing
{
    public static string Append(string draft, string transcript)
    {
        if (draft.Length == 0 || transcript.Length == 0 ||
            char.IsWhiteSpace(draft[^1]) || char.IsWhiteSpace(transcript[0]))
            return draft + transcript;

        var left = draft.AsSpan();
        while (Rune.DecodeLastFromUtf16(left, out var edge, out var width) == OperationStatus.Done)
        {
            if (Rune.GetUnicodeCategory(edge) is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                left = left[..^width];
                continue;
            }
            if (IsHanOrKana(edge)) return draft + transcript;
            break;
        }
        if (Rune.DecodeFromUtf16(transcript.AsSpan(), out var first, out _) == OperationStatus.Done &&
            IsHanOrKana(first))
            return draft + transcript;

        return draft + " " + transcript;
    }

    // Auto-language Chinese/Japanese boundaries are spaceless. This narrow
    // display rule doesn't change explicit spacing (including Korean words).
    private static bool IsHanOrKana(Rune value) => value.Value is
        >= 0x3041 and <= 0x3096 or >= 0x309D and <= 0x309F or
        >= 0x30A1 and <= 0x30FA or >= 0x30FC and <= 0x30FF or
        >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x4DBF or
        >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or
        >= 0xFF66 and <= 0xFF9D or >= 0x1B000 and <= 0x1B16F or
        >= 0x20000 and <= 0x2EE5F or >= 0x2F800 and <= 0x2FA1F or
        >= 0x30000 and <= 0x323AF;
}
