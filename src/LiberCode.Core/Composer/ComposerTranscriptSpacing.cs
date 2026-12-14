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


    /// <summary>Insert recognized text into an unchanged draft at its original UTF-16 caret.</summary>
    public static bool TryInsert(string draft, int caret, string transcript, string locale, out string result)
    {
        result = draft;
        if ((uint)caret > (uint)draft.Length ||
            caret > 0 && caret < draft.Length && char.IsHighSurrogate(draft[caret - 1]) && char.IsLowSurrogate(draft[caret]))
            return false;

        transcript = transcript.Trim();
        if (transcript.Length == 0) return false;
        var separator = locale.AsSpan().IndexOfAny('-', '_');
        var language = (separator < 0 ? locale : locale[..separator]).ToLowerInvariant();
        if (language == "auto" && caret == draft.Length)
        {
            result = Append(draft, transcript);
            return true;
        }

        var left = draft.AsSpan(0, caret);
        var right = draft.AsSpan(caret);
        var before = false;
        var after = false;
        if (language is not ("ja" or "zh" or "cmn" or "yue" or "th" or "lo" or "km" or "my"))
        {
            var auto = language == "auto";
            before = (right.IsEmpty || char.IsWhiteSpace(right[0])) &&
                (!auto || StartsWord(transcript)) &&
                Rune.DecodeLastFromUtf16(left, out var edge, out _) == OperationStatus.Done &&
                (IsWord(edge) && (!auto || !IsHanOrKana(edge)) || edge.Value is '.' or '!' or '?' or ',' or ':' or ';' or ')' or ']' or '}' or '\'' or '"');
            after = (left.IsEmpty || char.IsWhiteSpace(left[^1])) &&
                (!auto || Rune.DecodeLastFromUtf16(transcript, out var last, out _) == OperationStatus.Done &&
                    IsWord(last) && !IsHanOrKana(last)) &&
                Rune.DecodeFromUtf16(right, out var first, out _) == OperationStatus.Done &&
                (IsWord(first) && (!auto || !IsHanOrKana(first)) || first.Value is '(' or '[' or '{' or '\'' or '"');
        }
        var insertion = (before ? " " : "") + transcript + (after ? " " : "");
        result = draft.Insert(caret, insertion);
        return true;
    }

    private static bool StartsWord(ReadOnlySpan<char> text) =>
        Rune.DecodeFromUtf16(text, out var first, out _) == OperationStatus.Done && IsWord(first) && !IsHanOrKana(first);

    private static bool IsWord(Rune value) => Rune.IsLetterOrDigit(value) || Rune.GetUnicodeCategory(value) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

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
