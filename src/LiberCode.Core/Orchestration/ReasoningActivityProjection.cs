using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects only text already supplied as a visible reasoning event by an adapter.</summary>
public static partial class ReasoningActivityProjection
{
    public const int MaximumRows = 128;
    public const int MaximumDetailCharacters = 16_384;
    public const int MaximumPreviewSourceCharacters = 8_192;
    public const int MaximumPreviewCharacters = 2_048;
    private const string KeyedPrefix = "thought:id:";
    private const string AnonymousPrefix = "thought:local:";

    /// <summary>Returns true when an activity row was added or updated in the current run.</summary>
    public static bool Apply(List<TurnActivityItem> activities, string? providerId, string text, bool replace,
        bool allowAnonymousContinuation, string timestamp)
    {
        if (providerId is { Length: < 1 or > 512 } || replace && providerId is null) return false;
        var id = providerId is null ? null : KeyedPrefix + providerId;
        var index = id is not null
            ? activities.FindIndex(item => item.Kind == ActivityKind.Reasoning && item.Id == id)
            : allowAnonymousContinuation && activities.Count > 0 &&
                activities[^1] is { Kind: ActivityKind.Reasoning } previous &&
                previous.Id.StartsWith(AnonymousPrefix, StringComparison.Ordinal) ? activities.Count - 1 : -1;

        if (index >= 0)
        {
            var row = activities[index];
            var next = replace ? Prefix(text, MaximumDetailCharacters) :
                row.Detail + Prefix(text, Math.Max(0, MaximumDetailCharacters - row.Detail.Length));
            if (string.Equals(next, row.Detail, StringComparison.Ordinal)) return false;
            // Empty replacements keep their slot so turn-progress and pending-tool
            // indices don't shift; presentation hides the empty reasoning row.
            activities[index] = row with { Detail = next };
            return true;
        }

        if (string.IsNullOrWhiteSpace(text) ||
            activities.Count(item => item.Kind == ActivityKind.Reasoning) >= MaximumRows)
            return false;
        var detail = Prefix(text, MaximumDetailCharacters);
        if (string.IsNullOrWhiteSpace(detail)) return false;
        activities.Add(new(id ?? AnonymousPrefix + Guid.NewGuid().ToString("N"),
            ActivityKind.Reasoning, "思考", detail, timestamp));
        return true;
    }

    public static string Preview(string markdown, string fallback)
    {
        var source = Prefix(markdown, MaximumPreviewSourceCharacters);
        var heading = BoldHeading().Match(source);
        if (heading.Success) source = heading.Groups[1].Value;
        source = Link().Replace(source, "$1");
        source = ListOrHeading().Replace(source, "");
        var text = StripBold(source);
        text = TickOrStrike().Replace(text, "");
        text = SingleEmphasis().Replace(text, "$1$3");
        text = Space().Replace(text, " ").Trim();

        if (!heading.Success && SentenceEnd().Match(text) is { Success: true } end)
            text = text[..(end.Index + end.Length)];
        return text.Length == 0 ? fallback : Prefix(text, MaximumPreviewCharacters);
    }

    public readonly record struct Caption(string Text, IReadOnlyList<Range>? Formulas = null);

    // Decorate only the already-visible, sentence/length-limited label. The original
    // summary can veto a match (e.g. backticks removed by Preview), never supply text.
    public static Caption Decorate(string markdown, string visible)
    {
        if (visible.Length > MaximumPreviewCharacters || !visible.AsSpan().ContainsAny('$', '\\'))
            return new(visible);
        var source = Prefix(markdown, MaximumPreviewSourceCharacters);
        // Destinations are omitted by Preview. Never let their delimiters
        // displace a subsequent code span or masquerade as visible math.
        if (source.Contains("](", StringComparison.Ordinal)) source = Link().Replace(source, "$1");
        var code = source.Contains('`') ? CodeSpan().Matches(source) : null;
        if (source.Contains("~~~", StringComparison.Ordinal) ||
            code is not null && CodeSpan().Replace(source, "").Contains('`')) return new(visible);
        int codeIndex = 0, cursor = 0, copied = 0;
        StringBuilder? text = null;
        List<Range>? formulas = null;
        for (var i = 0; i < visible.Length; i++)
        {
            if (visible[i] is not ('$' or '\\')) continue;
            // Match delimiters in source order. If flattening removed a marker
            // or changed the formula's bytes, don't guess which token survived.
            var offset = source.AsSpan(cursor).IndexOfAny('$', '\\');
            if (offset < 0) break;
            var at = cursor + offset;
            if (source[at] != visible[i]) break;
            cursor = at + 1;
            if (visible[i] == '\\' && (i + 1 == visible.Length || visible[i + 1] is not ('(' or '['))) continue;
            if (!TranscriptMarkdown.TryReadNativeMath(visible, i, out var math)) continue;
            if (!TranscriptMarkdown.TryReadNativeMath(source, at, out var original) ||
                !source.AsSpan(at, original.End - at).SequenceEqual(visible.AsSpan(i, math.End - i))) break;

            if (code is not null)
            {
                while (codeIndex < code.Count && at >= code[codeIndex].Index + code[codeIndex].Length) codeIndex++;
                if (codeIndex < code.Count && at >= code[codeIndex].Index)
                {
                    cursor = original.End;
                    i = math.End - 1;
                    continue;
                }
            }

            text ??= new StringBuilder(visible.Length);
            text.Append(visible, copied, i - copied);
            var start = text.Length;
            text.Append(math.Tex);
            (formulas ??= []).Add(start..text.Length);
            copied = math.End;
            cursor = original.End;
            i = math.End - 1;
            if (formulas.Count == 32) break; // Bound per-row native inline allocations.
        }
        return text is null ? new(visible) : new(text.Append(visible.AsSpan(copied)).ToString(), formulas);
    }

    private readonly record struct Marker(int Start, int End, bool Certain, bool Path, bool Unclosed);

    // Strip recognized Markdown emphasis, not every asterisk. Inline code,
    // globstars, escaped markers, exponents, and punctuation are all legitimate
    // literal provider output. A possible path pair is left literal when other
    // unpaired globstars in that paragraph disambiguate it.
    private static string StripBold(string text)
    {
        if (!text.Contains("**", StringComparison.Ordinal)) return text;

        var removed = new SortedDictionary<int, int>();
        var candidates = new List<(int Start, int Length)>();
        var pathMarkers = new HashSet<int>();
        var openers = new Stack<Marker>();
        var codeSpans = CodeSpan().Matches(text);
        int codeIndex = 0;
        int scan = 0;
        foreach (Match match in BoldMarker().Matches(text))
        {
            var start = match.Index;
            var end = start + match.Length;
            while (codeIndex < codeSpans.Count &&
                start >= codeSpans[codeIndex].Index + codeSpans[codeIndex].Length) codeIndex++;
            if (codeIndex < codeSpans.Count && start > codeSpans[codeIndex].Index) continue;

            if (BlankLine().IsMatch(text.AsSpan(scan, start - scan))) EndParagraph();
            scan = end;
            var prev = start == 0 ? '\0' : text[start - 1];
            var next = end == text.Length ? '\0' : text[end];
            if (IsPath(prev) || IsPath(next)) pathMarkers.Add(start);
            if (prev == '\\' || prev == '/' && IsPath(next)) continue;

            var left = !IsBlank(next) && (!IsPunctuation(next) || IsBlank(prev) || IsPunctuation(prev));
            var right = !IsBlank(prev) && (!IsPunctuation(prev) || IsBlank(next) || IsPunctuation(next));
            if (right && openers.TryPeek(out var opener))
            {
                var inner = text.AsSpan(opener.End, start - opener.End);
                var certain = opener.Certain || !left && prev != '/';
                var pathPair = opener.Path && prev == '/' && !inner.Contains('*');
                if (certain || !Space().IsMatch(inner) || pathPair)
                {
                    openers.Pop();
                    if (!certain && pathPair)
                    {
                        candidates.Add((opener.Start, opener.End - opener.Start));
                        candidates.Add((start, match.Length));
                    }
                    else
                    {
                        removed[opener.Start] = opener.End - opener.Start;
                        removed[start] = match.Length;
                    }
                    continue;
                }
            }
            if (left)
                openers.Push(new(start, end,
                    !right && !IsPath(next) && prev is not (')' or ']' or '}'),
                    !right && IsPath(next),
                    IsBlank(prev) && (char.IsLetterOrDigit(next) || next == '`')));
        }
        EndParagraph();
        if (removed.Count == 0) return text;
        var builder = new StringBuilder(text.Length);
        var offset = 0;
        foreach (var (index, length) in removed)
        {
            builder.Append(text, offset, index - offset);
            offset = index + length;
        }
        builder.Append(text, offset, text.Length - offset);
        return builder.ToString();

        void EndParagraph()
        {
            foreach (var opener in openers)
                if (opener.Unclosed) removed[opener.Start] = opener.End - opener.Start;
            var paired = candidates.Select(item => item.Start).ToHashSet();
            if (pathMarkers.All(index => removed.ContainsKey(index) || paired.Contains(index)))
                foreach (var (index, length) in candidates) removed[index] = length;
            openers.Clear();
            candidates.Clear();
            pathMarkers.Clear();
        }
    }

    private static string Prefix(string text, int maximum)
    {
        if (text.Length <= maximum) return text;
        if (maximum <= 0) return "";
        // StringInfo avoids cutting a surrogate pair, combining sequence, or
        // joined emoji. Only the bounded prefix is traversed.
        var offset = 0;
        while (offset < maximum)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(offset));
            if (length > maximum - offset) break;
            offset += length;
        }
        return text[..offset];
    }

    private static bool IsPath(char character) => character is '/' or '\\';
    private static bool IsBlank(char character) => character == '\0' || char.IsWhiteSpace(character);
    private static bool IsPunctuation(char character) => char.IsPunctuation(character) || char.IsSymbol(character);

    [GeneratedRegex(@"^\s*\*\*([^*\r\n]+)\*\*[ \t]*\r?(?:\n|$)")]
    private static partial Regex BoldHeading();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"^[ \t]*(?:#{1,6}|[-*+]|\d+\.)[ \t]+", RegexOptions.Multiline)]
    private static partial Regex ListOrHeading();

    [GeneratedRegex(@"(?<!`)(`+)(?!`)[\s\S]*?(?<!`)\1(?!`)")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"(?<!\*)\*{2,3}(?!\*)")]
    private static partial Regex BoldMarker();

    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"`+|~~")]
    private static partial Regex TickOrStrike();

    [GeneratedRegex(@"(^|[^\w*])([*_])(?!\s)([^*_\n]+)(?<!\s)\2(?![\w*])")]
    private static partial Regex SingleEmphasis();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"[.?!][""'”’)]?(?=\s)|[。！？][""'”’）」』]?")]
    private static partial Regex SentenceEnd();
}
