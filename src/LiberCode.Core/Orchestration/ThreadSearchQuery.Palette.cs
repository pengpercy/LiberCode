using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.Core.Orchestration;

public sealed partial class ThreadSearchQuery
{
    public bool HasPaletteTerms => _words.Length > 0;
    public bool IsPaletteQueryWithinLimit => _paletteQueryWithinLimit;

    /// <summary>One visible transcript hit per eligible conversation, after palette metadata results.</summary>
    public IReadOnlyList<(ThreadRecord Thread, ThreadMessageHit Hit)> RankPaletteMessages(
        IReadOnlyList<ThreadRecord> candidates, CancellationToken token = default)
    {
        if (!IsPaletteQueryWithinLimit || !CanSearchMessages) return [];
        var matches = new List<(ThreadRecord Thread, ThreadMessageHit Hit)>();
        foreach (var thread in candidates)
        {
            token.ThrowIfCancellationRequested();
            ThreadMessageHit? best = null;
            foreach (var source in FindMessages(thread, token, paletteCluster: true))
            {
                if (source.AttachmentIndex is not null) continue;
                // Use one spare integer rank within each existing tier for
                // nonquoted multi-term proximity. The palette's async merge
                // consumes this rank; sidebar and single/exact hits retain
                // their original Quality and qualification.
                var hit = !_exact && _words.Length > 1
                    ? source with { Quality = source.Quality * 2 + (source.HasNearMessageTerms ? 1 : 0) }
                    : source;
                // Turns arrive oldest first. At equal quality retain the newest
                // user question, even when the assistant later repeats the term.
                if (best is null || hit.Quality > best.Quality ||
                    hit.Quality == best.Quality && (hit.IsUser || !best.IsUser)) best = hit;
            }
            if (best is not null) matches.Add((thread, best));
        }
        return matches.OrderByDescending(match => match.Hit.Quality)
            .ThenByDescending(match => match.Hit.IsUser)
            .ThenByDescending(match => match.Thread.LastActivityAt)
            .Take(50).ToArray();
    }

    public string PalettePickKey
    {
        get
        {
            if (!IsPaletteQueryWithinLimit) return "";
            var key = _phrase.ToUpperInvariant();
            if (key.Length <= 32) return key;
            return key[..(char.IsHighSurrogate(key[31]) ? 31 : 32)].TrimEnd();
        }
    }

    /// <summary>Usage can break a title tie, not create a match or change group quality.</summary>
    public double? ScorePaletteTitle(string title, DateTimeOffset? activityAt, DateTimeOffset now,
        PaletteThreadPick? open, bool pinned = false, bool settled = false)
    {
        if (PalettePickKey.Length < 3) return null;
        // The palette has already ranked its integer match tiers. Within a tied
        // tier a whole title word contributes one unit, not the native sort key.
        var tier = ScorePaletteTerm(title);
        if (tier < 8) return null;
        var quality = tier >= 12 ? 1d : 0.7;
        var activity = activityAt is { } at ? PaletteThreadPick.Decay(now, at) : 0;
        var count = open is not null && open.HasOpenScore(now)
            ? open.Score!.Value * PaletteThreadPick.Decay(now, open.ScoredAt ?? open.At) : 0;
        var lifecycle = (pinned ? 0.15 : 0) - (settled ? 0.15 : 0);
        return quality * Math.Min(2.5, 1 + activity + 0.5 * Math.Log2(1 + count) + lifecycle);
    }

    public bool IsPaletteWholeName(string text) =>
        IsPaletteQueryWithinLimit && _phrase.Length > 0 &&
        Comparison.Compare(_phrase, Normalize(BoundPaletteText(text)), Fold) == 0;

    // A narrow typo fallback is useful only for an ordinary single ASCII
    // title word. IDs, quotations, phrases and long pasted text never gain
    // fuzzy eligibility, and the palette invokes it only when all ordinary
    // metadata candidates failed.
    public bool CanUsePaletteTitleTypo => IsPaletteQueryWithinLimit && !_exact && _words.Length == 1 &&
        LiteralQuery.Length is >= 4 and <= 24 &&
        LiteralQuery.All(char.IsAsciiLetterOrDigit) && LiteralQuery.Count(char.IsAsciiLetter) >= 3;

    public bool IsPaletteTitleTypo(string title)
    {
        if (!CanUsePaletteTitleTypo || title.Length is 0 or > 1024) return false;
        for (var start = 0; start < title.Length;)
        {
            if (!char.IsAsciiLetterOrDigit(title[start])) { start++; continue; }
            var end = start + 1;
            while (end < title.Length && char.IsAsciiLetterOrDigit(title[end])) end++;
            // Don't infer an ASCII fragment within a non-ASCII word. Keep
            // the same literal source/title intact, and use the existing
            // sidebar's bounded one-edit/transposition primitive.
            if (start == 0 || char.IsAscii(title[start - 1]))
                if (end == title.Length || char.IsAscii(title[end]))
                    if (end - start >= 4 && Math.Abs(end - start - LiteralQuery.Length) <= 1 &&
                        char.ToUpperInvariant(title[start]) == char.ToUpperInvariant(LiteralQuery[0]) &&
                        IsPaletteTitleEdit(title[start..end], LiteralQuery))
                        return true;
            start = end;
        }
        return false;
    }

    // The existing palette's narrow four-character fallback must not
    // confuse a different short word with a typo (lint vs Link). Only
    // an adjacent swap or one omitted character is eligible, matching
    // the frozen short-token rule without widening native fuzzy admission.
    // Ordinary palette matching, longer words and sidebar matching stay unchanged.
    private static bool IsPaletteTitleEdit(string word, string query)
    {
        if (query.Length != 4 || word.Length == query.Length + 1)
            return WithinOneEdit(word, query);
        if (word.Length != query.Length) return false;
        var left = word.ToUpperInvariant();
        var right = query.ToUpperInvariant();
        for (var i = 0; i + 1 < left.Length; i++)
            if (left[i] != left[i + 1] && left[i] == right[i + 1] && left[i + 1] == right[i] &&
                left.AsSpan(0, i).SequenceEqual(right.AsSpan(0, i)) &&
                left.AsSpan(i + 2).SequenceEqual(right.AsSpan(i + 2)))
                return true;
        return false;
    }

    /// <summary>Ranks one displayed palette term; words from unrelated labels are not pooled.</summary>
    public int ScorePaletteTerm(string text)
    {
        if (!IsPaletteQueryWithinLimit) return -1;
        if (!HasPaletteTerms) return 0;
        var source = Normalize(BoundPaletteText(text));
        if (_exact) return FindPaletteWord(source, _phrase, exact: true) == 3 ? 16 : -1;
        var rank = 3;
        var joined = false;
        foreach (var word in _words)
        {
            var found = FindPaletteWord(source, word);
            if (found == 0)
            {
                if (FindJoinedPaletteWord(source, word) is null) return -1;
                found = 1;
                joined = true;
            }
            rank = Math.Min(rank, found);
        }
        return rank * 4 + (FindPaletteWord(source, _phrase) == 3 ? 2 : 0) - (joined ? 1 : 0);
    }

    /// <summary>Qualifies all query terms against one conversation's own displayed metadata.</summary>
    public int ScorePaletteThreadFields(string title, string project, string branch)
    {
        if (!IsPaletteQueryWithinLimit) return -1;
        if (!HasPaletteTerms) return 0;
        var fields = new[] { title, project, branch }.Select(BoundPaletteText).Select(Normalize).ToArray();
        if (_exact) return fields.Any(field => FindPaletteWord(field, _phrase, exact: true) == 3) ? 15 : -1;
        var quality = 3;
        foreach (var word in _words)
        {
            var hit = fields.Max(field => FindPaletteWord(field, word));
            if (hit == 0 && fields.Any(field => FindJoinedPaletteWord(field, word) is not null))
                hit = 1;
            if (hit == 0) return -1;
            quality = Math.Min(quality, hit);
        }
        // Cross-field qualification is weaker than the same match in one
        // visible label. Ranking of non-thread commands stays intact.
        return quality * 4 - 1;
    }

    public IReadOnlyList<SearchSpan> PaletteHighlightSpans(string text)
    {
        if (!IsPaletteQueryWithinLimit) return [];
        var source = BoundPaletteText(text).Replace('’', '\'').Replace('‘', '\'');
        var spans = new List<SearchSpan>();
        foreach (var word in _exact ? [_phrase] : _words)
        {
            var cjk = word.Any(IsCjk);
            if (word.EnumerateRunes().Count() < 3 && !cjk) continue;
            var startCount = spans.Count;
            for (var index = 0; index < source.Length;)
            {
                if (FindSpan(source, word, index) is not { } span) break;
                if (cjk && !_exact || PaletteBoundary(source, span.Start) &&
                    (!_exact || PaletteBoundary(source, span.Start + span.Length)))
                    spans.Add(span);
                index = span.Start + span.Length;
            }
            if (!_exact && spans.Count == startCount && FindJoinedPaletteWord(source, word) is { } joined)
                spans.AddRange(joined);
        }
        var ordered = new List<SearchSpan>();
        foreach (var span in spans.OrderBy(span => span.Start))
        {
            if (ordered.Count > 0 && ordered[^1] is var previous && previous.Start + previous.Length >= span.Start)
                ordered[^1] = new(previous.Start, Math.Max(previous.Start + previous.Length, span.Start + span.Length) - previous.Start);
            else ordered.Add(span);
        }
        return ordered;
    }

    /// <summary>Recognizes only an already-qualified complete joined title prefix for palette display ordering.</summary>
    public bool IsPaletteJoinedWholeTitlePrefix(string title)
    {
        if (!CanUsePaletteTitleTypo || title.Length is 0 or > 1024 ||
            FindPaletteWord(Normalize(title), _words[0]) != 0 ||
            FindJoinedPaletteWord(title, _words[0]) is not { Count: > 1 } spans ||
            spans[0].Start != 0) return false;
        var end = 0;
        var space = false;
        foreach (var span in spans)
        {
            if (span.Start < end) return false;
            if (span.Start != end)
            {
                if (space || span.Start != end + 1 || title[end] != ' ') return false;
                space = true;
            }
            end = span.Start + span.Length;
        }
        // Existing joining admits an adjacent partial final word. The
        // display-only preference requires exactly two whole literal leading words.
        return space && (end == title.Length || title[end] == ' ');
    }

    // A whole word followed by an adjacent prefix, never initials or a
    // subsequence of distant words. The usual Unicode path remains unchanged.
    private static List<SearchSpan>? FindJoinedPaletteWord(string source, string word)
    {
        if (word.Length < 2 || !word.All(char.IsAsciiLetterOrDigit)) return null;
        var firstWord = -1;
        for (var start = 0; start < source.Length; start++)
        {
            if (!char.IsLetterOrDigit(source, start) || !PaletteBoundary(source, start)) continue;
            if (firstWord < 0) firstWord = start;
            var cursor = start;
            var consumed = 0;
            List<SearchSpan>? ranges = null;
            while (cursor < source.Length && consumed < word.Length && char.IsAsciiLetterOrDigit(source[cursor]))
            {
                var end = cursor + 1;
                while (end < source.Length && char.IsAsciiLetterOrDigit(source[end]) && !PaletteBoundary(source, end))
                    end++;
                if (!PaletteBoundary(source, end) || end < source.Length && IsCombiningMark(source, end)) break;
                var take = Math.Min(end - cursor, word.Length - consumed);
                if (!source.AsSpan(cursor, take).Equals(word.AsSpan(consumed, take), StringComparison.OrdinalIgnoreCase))
                    break;
                (ranges ??= []).Add(new(cursor, take));
                consumed += take;
                if (consumed == word.Length)
                {
                    if (ranges.Count >= 2 && (take == end - cursor || take >= 3 || start == firstWord ||
                        ranges.Take(ranges.Count - 1).All(part => part.Length >= 3)))
                        return ranges;
                    break;
                }

                cursor = end;
                while (cursor < source.Length && !char.IsLetterOrDigit(source, cursor))
                    cursor++;
                if (!PaletteBoundary(source, cursor)) break;
            }
        }
        return null;
    }

    private static string BoundPaletteText(string text) => text.Length <= 1024 ? text :
        text[..(char.IsHighSurrogate(text[1023]) ? 1023 : 1024)];

    private static int FindPaletteWord(string source, string word, bool exact = false)
    {
        var quality = 0;
        var cjk = word.Any(IsCjk);
        var allowMiddle = word.EnumerateRunes().Count() >= 4;
        for (var index = 0; index < source.Length;)
        {
            if (FindSpan(source, word, index) is not { } span) break;
            var end = span.Start + span.Length;
            var score = (cjk && !exact || PaletteBoundary(source, span.Start)) ?
                cjk && !exact || PaletteBoundary(source, end) ? 3 : 2 : allowMiddle ? 1 : 0;
            quality = Math.Max(quality, score);
            if (quality == 3) break;
            index = NextScalar(source, span.Start);
        }
        return quality;
    }

    private static bool PaletteBoundary(string source, int index)
    {
        if (index == 0 || index == source.Length) return true;
        var before = index;
        do
        {
            before--;
            if (before > 0 && char.IsLowSurrogate(source[before]) && char.IsHighSurrogate(source[before - 1]))
                before--;
        } while (before > 0 && IsCombiningMark(source, before));

        // Joiners in an Indic cluster do not make the preceding fragment a complete word.
        if (source[index] is '\u200C' or '\u200D' && index + 1 < source.Length &&
            char.IsLetter(source, index + 1) && IsCombiningMark(source, index - 1))
            return false;
        var previous = char.GetUnicodeCategory(source, before);
        var current = char.GetUnicodeCategory(source, index);
        static bool Word(UnicodeCategory category) =>
            category is >= UnicodeCategory.UppercaseLetter and <= UnicodeCategory.OtherLetter
                or >= UnicodeCategory.DecimalDigitNumber and <= UnicodeCategory.OtherNumber;
        if (IsCjk(source[before]) || IsCjk(source[index]) || !Word(previous) || !Word(current)) return true;
        var next = NextScalar(source, index);
        return char.IsDigit(source, before) != char.IsDigit(source, index) ||
            char.IsUpper(source, index) &&
            (char.IsLower(source, before) || char.IsUpper(source, before) && next < source.Length && char.IsLower(source, next));
    }

    /// <summary>Palette-only projected label; does not resolve, access, or change the actual path.</summary>
    public static string ProjectSearchPathTerm(string path)
    {
        var normalized = path.Replace('\\', '/');
        // Never surface UNC server, share or account identifiers in the palette.
        if (normalized.StartsWith("//", StringComparison.Ordinal) || normalized.Contains("://", StringComparison.Ordinal)) return "";
        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
            normalized = normalized[2..];
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is "." or "..")) return "";
        bool At(int index, string value) => index < parts.Length &&
            parts[index].Equals(value, StringComparison.OrdinalIgnoreCase);
        var skip = At(0, "users") || At(0, "home") ? 2 : At(0, "root") ? 1 :
            At(0, "var") && At(1, "home") ? 3 :
            At(0, "mnt") && parts.Length > 2 && parts[1].Length == 1 && At(2, "users") ? 4 : 0;
        return string.Join('/', parts.Skip(skip));
    }
}
