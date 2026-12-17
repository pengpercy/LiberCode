using System.Buffers;
using System.Globalization;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Projects;

/// <summary>Case-insensitive, non-ASCII literal matching for workspace Contents, with original UTF-16 offsets.</summary>
internal sealed class ProjectSearchLiteral
{
    private readonly record struct Forms(string Exact, string? Lower, string? Extra)
    {
        public int Match(ReadOnlySpan<char> text)
        {
            if (text.StartsWith(Exact, StringComparison.Ordinal)) return Exact.Length;
            if (Lower is not null && text.StartsWith(Lower, StringComparison.Ordinal)) return Lower.Length;
            if (Extra is not null && text.StartsWith(Extra, StringComparison.Ordinal)) return Extra.Length;
            return 0;
        }
    }

    private readonly Forms[] _letters;
    private readonly bool _wholeWord;
    private readonly int _anchorOffset;
    private readonly SearchValues<char> _anchorStarts;

    internal ProjectSearchLiteral(string query, bool wholeWord)
    {
        _wholeWord = wholeWord;
        var letters = new List<Forms>(query.Length);
        for (var index = 0; index < query.Length;)
        {
            if (Rune.DecodeFromUtf16(query.AsSpan(index), out var rune, out var length) != OperationStatus.Done)
            {
                letters.Add(new(query[index].ToString(), null, null));
                index++;
                continue;
            }

            var exact = rune.ToString();
            // The full Unicode lowercase mapping of dotted capital I takes two scalars.
            // Capital sigma also matches the lowercase final sigma used at Greek word endings.
            var lower = rune.Value == 0x0130 ? "i\u0307" : Rune.ToLowerInvariant(rune).ToString();
            var extra = rune.Value == 0x03A3 ? "\u03C2" :
                rune.Value <= 0x7f && rune.Value is >= 'a' and <= 'z' ? Rune.ToUpperInvariant(rune).ToString() : null;
            letters.Add(new(exact, lower == exact ? null : lower, extra));
            index += length;
        }
        _letters = letters.ToArray();
        // The first non-ASCII rune is preceded by one UTF-16 unit per query
        // letter. Seek its possible starts before inspecting any ASCII prefix.
        _anchorOffset = Array.FindIndex(_letters, item => item.Exact[0] > 0x7f);
        if (_anchorOffset < 0)
            throw new ArgumentException("Expected a non-ASCII workspace literal.", nameof(query));
        var anchor = _letters[_anchorOffset];
        Span<char> starts = stackalloc char[3];
        var count = 0;
        starts[count++] = anchor.Exact[0];
        if (anchor.Lower is { } lowerForm) starts[count++] = lowerForm[0];
        if (anchor.Extra is { } extraForm) starts[count++] = extraForm[0];
        _anchorStarts = SearchValues.Create(starts[..count]);
    }

    internal IReadOnlyList<FileWordRange> Find(string line, out bool truncated, CancellationToken token)
    {
        truncated = false;
        List<FileWordRange>? matches = null;
        for (var minimum = 0; minimum <= line.Length - _letters.Length;)
        {
            token.ThrowIfCancellationRequested();
            var anchorMinimum = minimum + _anchorOffset;
            var relative = line.AsSpan(anchorMinimum).IndexOfAny(_anchorStarts);
            if (relative < 0) break;
            var anchor = anchorMinimum + relative;
            var start = anchor - _anchorOffset;
            if (start > line.Length - _letters.Length) break;
            minimum = start + 1;
            if (InsidePair(line, start) || InsidePair(line, anchor)) continue;

            // Validate the anchor itself before inspecting the prefix: sharing
            // its first unit (e.g. a high surrogate) is not a full match.
            var anchorWidth = _letters[_anchorOffset].Match(line.AsSpan(anchor));
            if (anchorWidth == 0) continue;
            var end = start;
            var matched = true;
            for (var index = 0; index < _letters.Length; index++)
            {
                // Alternatives for a single query scalar have distinct first scalars,
                // so trying one cannot hide another viable path. No backtracking needed.
                var width = index == _anchorOffset ? anchorWidth : _letters[index].Match(line.AsSpan(end));
                if (width == 0)
                {
                    matched = false;
                    break;
                }
                end += width;
            }

            if (matched && (!_wholeWord || HasWordBoundaries(line, start, end)))
            {
                if (matches?.Count == VisibleFileContents.MaximumRanges)
                {
                    truncated = true;
                    break;
                }
                (matches ??= []).Add(new(start, end));
                minimum = end;
            }
            // A rejected whole-word match leaves minimum at start + 1 so
            // potentially overlapping starts still get checked.
        }
        return matches ?? [];
    }

    private static bool InsidePair(string text, int index) => index > 0 && index < text.Length &&
        char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private static bool HasWordBoundaries(string line, int start, int end)
    {
        Rune.DecodeLastFromUtf16(line.AsSpan(0, start), out var previous, out _);
        Rune.DecodeFromUtf16(line.AsSpan(end), out var following, out _);
        return !InWord(previous) && !InWord(following);
    }

    private static bool InWord(Rune rune) => rune.Value == '_' || Rune.IsLetter(rune) || Rune.IsNumber(rune) ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.EnclosingMark;
}
