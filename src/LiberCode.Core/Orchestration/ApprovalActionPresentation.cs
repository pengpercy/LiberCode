using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Display-only approval text. The provider request and its decision are never rewritten.</summary>
public static class ApprovalActionPresentation
{
    // Bound the expanded display, not merely the source: one hidden code point
    // can turn into several glyphs. Always keep the end when anything is cut.
    private const int HeadBudget = 96_000;
    private const int TailBudget = 4_000;

    public readonly record struct Projection(string Head, string Tail, int OmittedCodeUnits, bool HasEscapes);

    public static Projection Project(string source)
    {
        var head = new StringBuilder(Math.Min(source.Length, HeadBudget));
        var index = 0;
        var escaped = false;
        while (index < source.Length)
        {
            var value = CodePointAt(source, index, out var width);
            var name = Name(source, index, value);
            if (head.Length + (name?.Length ?? width) > HeadBudget) break;
            Append(head, source, index, width, name);
            escaped |= name is not null;
            index += width;
        }

        if (index == source.Length)
            return new(escaped ? head.ToString() : source, "", 0, escaped);

        var end = source.Length;
        var tailStart = end;
        var tailSize = 0;
        // Scan backwards within the tail budget, then render forwards. Cuts
        // never bisect UTF-16 surrogate pairs or the names of hidden characters.
        while (tailStart > index)
        {
            var previous = PreviousIndex(source, tailStart);
            var value = CodePointAt(source, previous, out var width);
            var name = Name(source, previous, value);
            var length = name?.Length ?? width;
            if (tailSize + length > TailBudget) break;
            tailSize += length;
            tailStart = previous;
        }
        var tail = new StringBuilder(tailSize);
        for (var i = tailStart; i < end;)
        {
            var value = CodePointAt(source, i, out var width);
            var name = Name(source, i, value);
            Append(tail, source, i, width, name);
            escaped |= name is not null;
            i += width;
        }
        var omitted = tailStart - index;
        if (omitted == 0)
            return new(escaped ? head.Append(tail).ToString() : source, "", 0, escaped);
        return new(head.ToString(), tail.ToString(), omitted, escaped);
    }

    private static void Append(StringBuilder builder, string source, int index, int width, string? name)
    {
        if (name is not null) builder.Append(name);
        else builder.Append(source, index, width);
    }

    private static string? Name(string source, int index, int value)
    {
        // A literal marker delimiter is doubled, so a provider cannot spoof
        // a named control token with ordinary text. Other drawn characters
        // (including ordinary backslashes or U+XXXX literals) stay as written.
        if (value == '⟦') return "⟦⟦";
        if (value == '⟧') return "⟧⟧";
        if (value is '\n' or '\t') return null;
        var isValidRune = Rune.TryCreate(value, out var rune);
        if (isValidRune && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) &&
            !IsDefaultIgnorable(value)) return null;
        if (IsInsideEmoji(source, index, value)) return null;
        var name = value switch
        {
            '\r' => "\\r",
            '\b' => "\\b",
            0x1b => "\\e",
            _ => "U+" + value.ToString("X4", CultureInfo.InvariantCulture)
        };
        return "⟦" + name + "⟧";
    }

    private static int CodePointAt(string source, int index, out int width)
    {
        if (index >= source.Length) { width = 0; return -1; }
        if (index + 1 < source.Length && char.IsSurrogatePair(source[index], source[index + 1]))
        {
            width = 2;
            return char.ConvertToUtf32(source[index], source[index + 1]);
        }
        width = 1;
        return source[index];
    }

    private static int PreviousIndex(string source, int end) =>
        end >= 2 && char.IsSurrogatePair(source[end - 2], source[end - 1]) ? end - 2 : end - 1;

    // Preserve the normal presentation of an adjacent emoji selector and
    // genuine pictographic joiner; a joiner between ordinary letters is named.
    private static bool IsInsideEmoji(string source, int index, int value)
    {
        if (index == 0 || value is not (0x200d or 0xfe0e or 0xfe0f)) return false;
        var previous = PreviousIndex(source, index);
        var before = CodePointAt(source, previous, out _);
        var after = CodePointAt(source, index + 1, out _);
        if (value != 0x200d)
            return IsPicture(before) || (value == 0xfe0f && before is ('#' or '*' or >= '0' and <= '9') && after == 0x20e3);
        if (!IsPicture(after)) return false;
        if (IsPicture(before)) return true;
        if (previous == 0) return false;
        var modifierBase = CodePointAt(source, PreviousIndex(source, previous), out _);
        return before == 0xfe0f && IsPicture(modifierBase) ||
            before is >= 0x1f3fb and <= 0x1f3ff && IsEmojiModifierBase(modifierBase);
    }

    // Unicode 17.0 property ranges (Default_Ignorable_Code_Point,
    // Extended_Pictographic ∩ Emoji, and Emoji_Modifier_Base). Explicit data
    // keeps the check independent of font selection and localized UI text.
    private static bool IsDefaultIgnorable(int value) => value is
        0xad or 0x34f or 0x61c or >= 0x115f and <= 0x1160 or >= 0x17b4 and <= 0x17b5 or >= 0x180b and <= 0x180f or
        >= 0x200b and <= 0x200f or >= 0x202a and <= 0x202e or >= 0x2060 and <= 0x206f or 0x3164 or
        >= 0xfe00 and <= 0xfe0f or 0xfeff or 0xffa0 or >= 0xfff0 and <= 0xfff8 or >= 0x1bca0 and <= 0x1bca3 or
        >= 0x1d173 and <= 0x1d17a or >= 0xe0000 and <= 0xe0fff;

    private static bool IsPicture(int value) => value is
        0xa9 or 0xae or 0x203c or 0x2049 or 0x2122 or 0x2139 or >= 0x2194 and <= 0x2199 or
        >= 0x21a9 and <= 0x21aa or >= 0x231a and <= 0x231b or 0x2328 or 0x23cf or >= 0x23e9 and <= 0x23f3 or
        >= 0x23f8 and <= 0x23fa or 0x24c2 or >= 0x25aa and <= 0x25ab or 0x25b6 or 0x25c0 or
        >= 0x25fb and <= 0x25fe or >= 0x2600 and <= 0x2604 or 0x260e or 0x2611 or >= 0x2614 and <= 0x2615 or
        0x2618 or 0x261d or 0x2620 or >= 0x2622 and <= 0x2623 or 0x2626 or 0x262a or >= 0x262e and <= 0x262f or
        >= 0x2638 and <= 0x263a or 0x2640 or 0x2642 or >= 0x2648 and <= 0x2653 or >= 0x265f and <= 0x2660 or
        0x2663 or >= 0x2665 and <= 0x2666 or 0x2668 or 0x267b or >= 0x267e and <= 0x267f or
        >= 0x2692 and <= 0x2697 or 0x2699 or >= 0x269b and <= 0x269c or >= 0x26a0 and <= 0x26a1 or 0x26a7 or
        >= 0x26aa and <= 0x26ab or >= 0x26b0 and <= 0x26b1 or >= 0x26bd and <= 0x26be or >= 0x26c4 and <= 0x26c5 or
        0x26c8 or >= 0x26ce and <= 0x26cf or 0x26d1 or >= 0x26d3 and <= 0x26d4 or >= 0x26e9 and <= 0x26ea or
        >= 0x26f0 and <= 0x26f5 or >= 0x26f7 and <= 0x26fa or 0x26fd or 0x2702 or 0x2705 or
        >= 0x2708 and <= 0x270d or 0x270f or 0x2712 or 0x2714 or 0x2716 or 0x271d or 0x2721 or 0x2728 or
        >= 0x2733 and <= 0x2734 or 0x2744 or 0x2747 or 0x274c or 0x274e or >= 0x2753 and <= 0x2755 or 0x2757 or
        >= 0x2763 and <= 0x2764 or >= 0x2795 and <= 0x2797 or 0x27a1 or 0x27b0 or 0x27bf or
        >= 0x2934 and <= 0x2935 or >= 0x2b05 and <= 0x2b07 or >= 0x2b1b and <= 0x2b1c or 0x2b50 or 0x2b55 or
        0x3030 or 0x303d or 0x3297 or 0x3299 or 0x1f004 or 0x1f0cf or >= 0x1f170 and <= 0x1f171 or
        >= 0x1f17e and <= 0x1f17f or 0x1f18e or >= 0x1f191 and <= 0x1f19a or >= 0x1f201 and <= 0x1f202 or 0x1f21a or
        0x1f22f or >= 0x1f232 and <= 0x1f23a or >= 0x1f250 and <= 0x1f251 or >= 0x1f300 and <= 0x1f321 or
        >= 0x1f324 and <= 0x1f393 or >= 0x1f396 and <= 0x1f397 or >= 0x1f399 and <= 0x1f39b or
        >= 0x1f39e and <= 0x1f3f0 or >= 0x1f3f3 and <= 0x1f3f5 or >= 0x1f3f7 and <= 0x1f3fa or
        >= 0x1f400 and <= 0x1f4fd or >= 0x1f4ff and <= 0x1f53d or >= 0x1f549 and <= 0x1f54e or
        >= 0x1f550 and <= 0x1f567 or >= 0x1f56f and <= 0x1f570 or >= 0x1f573 and <= 0x1f57a or 0x1f587 or
        >= 0x1f58a and <= 0x1f58d or 0x1f590 or >= 0x1f595 and <= 0x1f596 or >= 0x1f5a4 and <= 0x1f5a5 or 0x1f5a8 or
        >= 0x1f5b1 and <= 0x1f5b2 or 0x1f5bc or >= 0x1f5c2 and <= 0x1f5c4 or >= 0x1f5d1 and <= 0x1f5d3 or
        >= 0x1f5dc and <= 0x1f5de or 0x1f5e1 or 0x1f5e3 or 0x1f5e8 or 0x1f5ef or 0x1f5f3 or
        >= 0x1f5fa and <= 0x1f64f or >= 0x1f680 and <= 0x1f6c5 or >= 0x1f6cb and <= 0x1f6d2 or
        >= 0x1f6d5 and <= 0x1f6d8 or >= 0x1f6dc and <= 0x1f6e5 or 0x1f6e9 or >= 0x1f6eb and <= 0x1f6ec or 0x1f6f0 or
        >= 0x1f6f3 and <= 0x1f6fc or >= 0x1f7e0 and <= 0x1f7eb or 0x1f7f0 or >= 0x1f90c and <= 0x1f93a or
        >= 0x1f93c and <= 0x1f945 or >= 0x1f947 and <= 0x1f9ff or >= 0x1fa70 and <= 0x1fa7c or
        >= 0x1fa80 and <= 0x1fa8a or >= 0x1fa8e and <= 0x1fac6 or 0x1fac8 or >= 0x1facd and <= 0x1fadc or
        >= 0x1fadf and <= 0x1faea or >= 0x1faef and <= 0x1faf8;

    private static bool IsEmojiModifierBase(int value) => value is
        0x261d or 0x26f9 or >= 0x270a and <= 0x270d or 0x1f385 or >= 0x1f3c2 and <= 0x1f3c4 or 0x1f3c7 or
        >= 0x1f3ca and <= 0x1f3cc or >= 0x1f442 and <= 0x1f443 or >= 0x1f446 and <= 0x1f450 or
        >= 0x1f466 and <= 0x1f478 or 0x1f47c or >= 0x1f481 and <= 0x1f483 or >= 0x1f485 and <= 0x1f487 or 0x1f48f or
        0x1f491 or 0x1f4aa or >= 0x1f574 and <= 0x1f575 or 0x1f57a or 0x1f590 or >= 0x1f595 and <= 0x1f596 or
        >= 0x1f645 and <= 0x1f647 or >= 0x1f64b and <= 0x1f64f or 0x1f6a3 or >= 0x1f6b4 and <= 0x1f6b6 or 0x1f6c0 or
        0x1f6cc or 0x1f90c or 0x1f90f or >= 0x1f918 and <= 0x1f91f or 0x1f926 or >= 0x1f930 and <= 0x1f939 or
        >= 0x1f93c and <= 0x1f93e or 0x1f977 or >= 0x1f9b5 and <= 0x1f9b6 or >= 0x1f9b8 and <= 0x1f9b9 or 0x1f9bb or
        >= 0x1f9cd and <= 0x1f9cf or >= 0x1f9d1 and <= 0x1f9dd or >= 0x1fac3 and <= 0x1fac5 or
        >= 0x1faf0 and <= 0x1faf8;

}
