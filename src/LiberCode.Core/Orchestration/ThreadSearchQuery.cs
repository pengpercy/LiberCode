using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public enum ThreadSearchField { Title, Branch, PullRequest, Project, Device, Reference }

public sealed record ThreadSearchEntry(ThreadRecord Thread, string Title, string Project, string? Branch, string? PullRequest);
public sealed record ThreadMetadataHit(ThreadSearchEntry Entry, ThreadSearchField Field, string Text, double Score, bool Strong);
public sealed record ThreadMessageHit(string TurnId, bool IsUser, string Snippet, int Quality, int? AttachmentIndex = null)
{
    public sealed record ExactOccurrence(string PlainSource, int Offset, string Literal)
    {
        public override string ToString() => nameof(ExactOccurrence);
    }
    public ExactOccurrence? RankedPlainOccurrence { get; init; }
    // Internal ranking evidence only; sidebar keeps its existing Quality.
    internal bool HasNearMessageTerms { get; init; }
}
public readonly record struct SearchSpan(int Start, int Length);

/// <summary>Ranks sidebar metadata separately from the best message in each conversation.</summary>
public sealed partial class ThreadSearchQuery
{
    public const int MaximumLength = 200;
    public const int SidebarTitleLimit = 50;
    private static readonly ConditionalWeakTable<ThreadRecord, SearchActivity> Activities = new();
    private const CompareOptions Fold = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
    private static readonly CompareInfo Comparison = CultureInfo.InvariantCulture.CompareInfo;
    private static readonly Regex MarkdownLink = new(@"!?\[([^\]]*)\]\([^\r\n)]*\)", RegexOptions.CultureInvariant);
    private static readonly Regex WhiteSpace = new(@"[\u0009-\u000D\p{Z}\uFEFF]+", RegexOptions.CultureInvariant);
    private static readonly Regex PullRequestPrefix = new(@"^(?:pr|pull request|pull)\s*(?=#?\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly string[] _words;
    private readonly string _phrase;
    private readonly bool _exact;
    // The palette must not search a silently clipped prefix. Keep existing
    // bounded shared/sidebar query normalization and remember raw admission
    // separately for palette consumers.
    private readonly bool _paletteQueryWithinLimit;

    public ThreadSearchQuery(string text)
    {
        _paletteQueryWithinLimit = text.Length <= MaximumLength;
        // Attachment cards intentionally use their literal display names, not
        // the transcript's search grammar (e.g. a filename may start with a backtick).
        var literal = Limit(text.Trim());
        if (literal.Length > 1 && ((literal[0] == '"' && literal[^1] == '"') || (literal[0] == '“' && literal[^1] == '”')))
            literal = literal[1..^1];
        LiteralQuery = literal.Trim();

        var query = Limit(TrimEdges(text, includeQuotes: false));
        _exact = query.Length > 2 && IsDoubleQuote(query[0]) && IsDoubleQuote(query[^1]);
        _phrase = Normalize(TrimEdges(query, includeQuotes: true));
        _words = _phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public string LiteralQuery { get; }

    public bool CanSearchMessages => _words.Any(IsGradedMessageTerm);

    private static bool IsGradedMessageTerm(string word)
    {
        var length = word.EnumerateRunes().Count();
        return length >= 3 || length == 2 && word.Any(IsCjk);
    }

    public IReadOnlyList<ThreadMetadataHit> RankMetadata(IReadOnlyList<ThreadSearchEntry> entries,
        int titleLimit = int.MaxValue, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var ranked = entries.Select(entry => MatchMetadata(entry)).OfType<ThreadMetadataHit>().ToArray();
        if (!ranked.Any(hit => hit.Strong) && !_exact && _words is [var word] && word.Length >= 4)
            ranked = entries.Select(entry => MatchMetadata(entry, includeTypos: true)).OfType<ThreadMetadataHit>().ToArray();
        // Limit the presented titles before the caller suppresses duplicate message hits.
        return ranked.OrderByDescending(hit => hit.Strong)
            .ThenByDescending(hit => hit.Score * UseBoost(hit.Entry.Thread, at))
            .Take(titleLimit).ToArray();
    }

    private static double UseBoost(ThreadRecord thread, DateTimeOffset now)
    {
        // Native records have activity and pin/settled state, but not T3's open-count telemetry.
        if (IsUntouchedAutomation(thread)) return 0.65;
        var recent = thread.LastActivityAt is { } lastActivity
            ? Math.Pow(2, -Math.Max(0, (now - lastActivity).TotalDays) / 14) : 0;
        return 1 + recent + (thread.IsPinned ? 0.15 : 0) - (thread.IsSettled ? 0.15 : 0);
    }

    public static bool IsUntouchedAutomation(ThreadRecord thread) =>
        Activities.GetValue(thread, static record => new(
            record.Turns.Any(turn => turn.Execution is { IsAgentWake: true, Started: true }) &&
            !record.Turns.Any(turn => ComposerPromptHistory.CanRecall(turn) ||
                turn.Execution is { NativeFollowUps.Count: > 0 }))).UntouchedAutomated;

    private sealed record SearchActivity(bool UntouchedAutomated);

    private ThreadMetadataHit? MatchMetadata(ThreadSearchEntry entry, bool includeTypos = false)
    {
        if (_words.Length == 0) return null;
        var branch = entry.Branch?.Replace("refs/heads/", "", StringComparison.Ordinal);
        var prQuery = PullRequestPrefix.Replace(_phrase, "").TrimStart('#', ' ');
        var fields = new (ThreadSearchField Field, string? Text, string[] Words, double Weight)[]
        {
            (ThreadSearchField.Title, entry.Title, _words, 1),
            (ThreadSearchField.PullRequest, entry.PullRequest?.TrimStart('#'), prQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries), 0.95),
            (ThreadSearchField.Branch, branch, _words, 0.6),
            (ThreadSearchField.Project, entry.Project, _words, 0.25),
            (ThreadSearchField.Device, entry.Thread.DeviceLabel, _words, 0.25)
        };

        // A project or device name may qualify a title or branch in the same query.
        ThreadMetadataHit? best = null;
        foreach (var (field, text, words, weight) in fields)
        {
            if (string.IsNullOrWhiteSpace(text) || words.Length == 0) continue;
            var normalized = Normalize(text);
            var primaryWords = words;
            if (!_exact && words.Length > 1 && field is ThreadSearchField.Title or ThreadSearchField.Branch or ThreadSearchField.PullRequest)
            {
                var qualified = words.Where(word => Comparison.IndexOf(normalized, word, Fold) >= 0).ToArray();
                if (qualified.Length > 0 && qualified.Length < words.Length &&
                    words.Except(qualified).All(word => Comparison.IndexOf(entry.Project, word, Fold) >= 0 ||
                        Comparison.IndexOf(entry.Thread.DeviceLabel, word, Fold) >= 0))
                    primaryWords = qualified;
            }
            var match = Match(normalized, primaryWords, requireWordStart: false);
            if (match is null && includeTypos && field is ThreadSearchField.Title or ThreadSearchField.Branch &&
                Regex.Split(normalized, @"[^\p{L}\p{N}]+").Any(word => WithinOneEdit(word, _words[0])))
            {
                if (best is null) best = new(entry, field, text, 0.25 * weight, false);
                continue;
            }
            if (match is null || (best is not null && best.Score >= match.Value.Quality * weight)) continue;
            best = new(entry, field, field == ThreadSearchField.PullRequest ? entry.PullRequest! : text,
                match.Value.Quality * weight, match.Value.Strong);
        }

        if (best is not null) return best;
        return string.Equals(entry.Thread.ThreadId, _phrase, StringComparison.OrdinalIgnoreCase)
            ? new(entry, ThreadSearchField.Reference, entry.Thread.ThreadId, 10, true)
            : null;
    }

    public IEnumerable<ThreadMessageHit> FindMessages(ThreadRecord thread, CancellationToken ct = default) =>
        FindMessages(thread, ct, paletteCluster: false);

    private IEnumerable<ThreadMessageHit> FindMessages(ThreadRecord thread, CancellationToken ct, bool paletteCluster)
    {
        if (!CanSearchMessages) yield break;
        var importedCount = ImportedHistoryLength(thread);
        var importedInstance = thread.ImportedConversation?.InstanceId;
        for (var i = 0; i < thread.Turns.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var turn = thread.Turns[i];
            // Signals like a delegated-agent wake are not user messages in the searchable transcript.
            if (turn.Execution?.IsAgentWake != true)
            {
                if (MatchMessage(turn.TurnId, turn.UserMessage, true,
                    allowExactOccurrence: !turn.IsInherited && thread.ImportedConversation is null, token: ct,
                    paletteCluster: paletteCluster) is { } user)
                    yield return user;
                if (SentAttachmentPresentation.DisplayedRecords(turn.Attachments) is { Count: > 0 } attachments)
                {
                    // Sent attachment metadata is already in the loaded transcript.
                    // Search only what the card shows; no file lookup or path indexing.
                    foreach (var hit in ThreadFind.AttachmentHits(turn.TurnId, attachments, LiteralQuery))
                        if (hit.AttachmentIndex is { } index)
                            yield return new(turn.TurnId, true, attachments[index].Name, Quality: 3, AttachmentIndex: index);
                }
            }
            if (MatchMessage(turn.TurnId, SearchableAssistantText(turn, i < importedCount ? importedInstance : null), false,
                token: ct, paletteCluster: paletteCluster) is { } assistant)
                yield return assistant;
        }
    }

    internal static int ImportedHistoryLength(ThreadRecord thread)
    {
        if (thread.ImportedConversation?.LastImportedTurn is not { Length: > 0 } tail) return 0;
        for (var i = 0; i < thread.Turns.Count; i++)
            if (thread.Turns[i].TurnId == tail) return i + 1;
        return 0;
    }

    internal static string SearchableAssistantText(ChatTurnRecord turn, string? importedInstance)
    {
        // Imported turns never started locally. Only the persisted source
        // prefix can use this sentinel; unstarted local turns stay hidden.
        if ((turn.Execution is { Started: false } execution &&
            (execution.Selection.InstanceId != importedInstance ||
             execution != new TurnExecutionInfo(execution.Selection, null, null, Started: false))) ||
            turn.Execution?.Status is
            ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting)
            return "";
        var displayed = turn.WorkLog?.FinalMarkdown ?? turn.AssistantMarkdown ?? "";
        // Do not parse plain responses on a hot indexing path. The existing
        // renderer projection hides link targets and citation metadata while preserving literal code.
        return displayed.Contains("](", StringComparison.Ordinal) ||
            displayed.Contains(TranscriptMarkdown.CodexCitationPrefix, StringComparison.Ordinal)
            ? ThreadFind.VisibleMarkdown(displayed, turn.ReferencedFiles)
            : displayed;
    }

    /// <summary>Uses the spelling displayed in a sidebar result for the transcript's literal find.</summary>
    public static string FindQueryForMessageMatch(string snippet, string query)
    {
        var phrase = query.Trim().Trim('"', '“', '”');
        // A literal length is insufficient when the last letter includes a
        // combining mark. Use the existing whole-phrase source spans first.
        var source = snippet.Replace('’', '\'').Replace('‘', '\'');
        var normalizedPhrase = Normalize(phrase);
        if (normalizedPhrase.Length > 0)
        {
            for (var start = 0; start < source.Length;)
            {
                if (FindSpan(source, normalizedPhrase, start) is not { } matched) break;
                if (WordQuality(source, normalizedPhrase, matched, messageBody: true) == 3)
                    return snippet.Substring(matched.Start, matched.Length);
                start = NextScalar(source, matched.Start);
            }
        }

        if (ThreadFind.Occurrences(snippet, phrase).Any()) return phrase;
        var word = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .OrderByDescending(token => token.Length).FirstOrDefault();
        if (word is null) return phrase;
        var spans = new ThreadSearchQuery(word).HighlightSpans(snippet);
        return spans.Count == 0 ? word : snippet.Substring(spans[0].Start, spans[0].Length);
    }

    public IReadOnlyList<SearchSpan> HighlightSpans(string text)
    {
        // Curly apostrophes fold one-for-one, so offsets still address the
        // original displayed text. Match length comes from that source, not
        // the query, because a decomposed accent takes more UTF-16 units.
        var source = text.Replace('’', '\'').Replace('‘', '\'');
        var spans = new List<SearchSpan>();
        if (_words.Length == 0) return spans;
        foreach (var word in _exact ? [_phrase] : _words)
            for (var start = 0; start < source.Length;)
            {
                if (FindSpan(source, word, start) is not { } span) break;
                if (!_exact || WordQuality(source, word, span) == 3)
                {
                    spans.Add(span);
                    start = span.Start + span.Length;
                }
                else start = NextScalar(source, span.Start);
            }

        if (_exact) return spans;
        var merged = new List<SearchSpan>();
        foreach (var span in spans.OrderBy(span => span.Start))
        {
            if (merged.Count > 0 && merged[^1] is var previous && previous.Start + previous.Length >= span.Start)
                merged[^1] = new(previous.Start, Math.Max(previous.Start + previous.Length, span.Start + span.Length) - previous.Start);
            else merged.Add(span);
        }
        return merged;
    }

    private ThreadMessageHit? MatchMessage(string turnId, string text, bool isUser, bool allowExactOccurrence = false,
        CancellationToken token = default, bool paletteCluster = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var displayed = Normalize((isUser ? MarkdownLink.Replace(text, "$1") : text).Replace("**", "").Replace("`", ""));
        if (Match(displayed, _words, requireWordStart: true, messageBody: true, token: token,
            paletteCluster: paletteCluster) is not { } match) return null;

        var start = PreviousTextBoundary(displayed, 0, Math.Max(0, match.Offset - 24));
        var tentativeEnd = start + Math.Min(238, displayed.Length - start);
        var end = PreviousTextBoundary(displayed, start, tentativeEnd);
        var snippet = (start > 0 ? "…" : "") + displayed[start..end] +
            (end < displayed.Length ? "…" : "");
        var hit = new ThreadMessageHit(turnId, isUser, snippet, match.Quality)
            { HasNearMessageTerms = match.NearCluster };
        // Carry a receipt only for one literally displayed, untransformed
        // user word which acquired a camel-case boundary. Never infer raw
        // offsets through Markdown, normalization, or an assistant projection.
        if (isUser && allowExactOccurrence && _words.Length == 1 && IsPlainSelectionSource(text) &&
            string.Equals(text, displayed, StringComparison.Ordinal) &&
            FindSpan(text, _words[0], match.Offset) is { } span && span.Start == match.Offset &&
            (IsMessageCaseBoundary(text, span.Start) || IsMessageCaseBoundary(text, span.Start + span.Length)))
            hit = hit with { RankedPlainOccurrence = new(text, span.Start, text.Substring(span.Start, span.Length)) };
        return hit;
    }

    private static bool IsPlainSelectionSource(string text) =>
        text.AsSpan().IndexOfAny("<>[]`*_\\#\r\n".AsSpan()) < 0;

    // Use the same UTF-16 size budget, but don't emit half of a flag, joined
    // emoji, or accented letter. The span overload avoids allocating an array
    // of all text-element offsets in long transcripts.
    private static int PreviousTextBoundary(string text, int knownBoundary, int cut)
    {
        if (cut == text.Length) return cut;
        for (var index = knownBoundary; index < cut;)
        {
            var next = index + StringInfo.GetNextTextElementLength(text.AsSpan(index));
            if (next > cut) return index;
            if (next == cut) return cut;
            index = next;
        }
        return cut;
    }

    private readonly record struct QualifiedMessageTerm(string Word, int Quality, int First);
    private const int NearMessageSpan = 60;
    // Each cursor advances over actual matching UTF-16 positions. The query
    // already caps the cursor count; this additionally bounds total probes in
    // very repetitive transcripts. If interrupted by this cap, retain the
    // original qualified snippet and quality rather than claiming proximity.
    private const int MaximumMessageClusterProbes = 4096;

    private (int Quality, int Offset, bool Strong, bool NearCluster)? Match(string text, string[] words,
        bool requireWordStart, bool messageBody = false, CancellationToken token = default, bool paletteCluster = false)
    {
        var quality = 3;
        var first = text.Length;
        QualifiedMessageTerm[]? terms = messageBody && paletteCluster && !_exact && words.Length > 1
            ? new QualifiedMessageTerm[words.Length] : null;
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            var best = FindWord(text, word, messageBody);
            if (best.Quality == 0 || (requireWordStart && word.Length < 4 && best.Quality == 1)) return null;
            quality = Math.Min(quality, best.Quality);
            first = Math.Min(first, best.Offset);
            if (terms is not null) terms[i] = new(word, best.Quality, best.Offset);
        }

        var phrase = FindWord(text, string.Join(' ', words), messageBody);
        if (_exact && phrase.Quality != 3) return null;
        if (phrase.Quality == 3) return (quality + 2, phrase.Offset, true, false);
        if (phrase.Quality == 2) return (quality + 1, phrase.Offset, true, false);
        if (terms is null || ShortestQualifiedMessageSpan(text, terms, token) is not { } cluster)
            return (quality, first, quality >= 2, false);
        var graded = terms.Where(term => IsGradedMessageTerm(term.Word)).ToArray();
        var near = graded.Length > 1 && cluster.Length <= NearMessageSpan;
        // Short filters still must match at the existing qualification tier.
        // If one is distant, prefer a snippet that actually shows the long
        // searched text instead of an early short filter.
        if (cluster.Length > NearMessageSpan && graded.Length > 0 && graded.Length < terms.Length)
        {
            if (ShortestQualifiedMessageSpan(text, graded, token) is not { } focused)
                return (quality, first, quality >= 2, false);
            cluster = focused;
        }
        return (quality, cluster.Start, quality >= 2, near);
    }

    private static SearchSpan? ShortestQualifiedMessageSpan(string text, QualifiedMessageTerm[] terms, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var earliest = terms.Min(term => term.First);
        var latest = terms.Max(term => term.First);
        var best = new SearchSpan(earliest, latest - earliest);
        if (terms.Length <= 1 || best.Length == 0) return best;

        // A k-way walk over one ordered occurrence cursor per term. Unlike a
        // flattened hit list it allocates only O(query words), not O(text).
        var positions = new PriorityQueue<int, int>(terms.Length);
        for (var i = 0; i < terms.Length; i++) positions.Enqueue(i, terms[i].First);
        var remaining = MaximumMessageClusterProbes;
        while (positions.TryDequeue(out var index, out var start))
        {
            token.ThrowIfCancellationRequested();
            var distance = latest - start;
            if (distance < best.Length) best = new(start, distance);
            if (best.Length == 0) return best;

            var term = terms[index];
            int? next = null;
            for (var offset = NextScalar(text, start); offset < text.Length;)
            {
                token.ThrowIfCancellationRequested();
                if (remaining == 0) return null;
                remaining--;
                if (FindSpan(text, term.Word, offset) is not { } span) break;
                // The same highest-quality occurrences used to qualify the
                // hit, never a closer lesser-quality or invalid short token.
                if (WordQuality(text, term.Word, span, messageBody: true) == term.Quality)
                {
                    next = span.Start;
                    break;
                }
                offset = NextScalar(text, span.Start);
            }
            if (next is not { } found) return best;
            latest = Math.Max(latest, found);
            positions.Enqueue(index, found);
        }
        return best;
    }

    private static (int Quality, int Offset) FindWord(string text, string word, bool messageBody)
    {
        var best = (Quality: 0, Offset: 0);
        for (var index = 0; index < text.Length;)
        {
            if (FindSpan(text, word, index) is not { } span) break;
            var quality = WordQuality(text, word, span, messageBody);
            if (quality > best.Quality) best = (quality, span.Start);
            if (quality == 3) break;
            index = NextScalar(text, span.Start);
        }
        return best;
    }

    private static SearchSpan? FindSpan(string source, string word, int start)
    {
        var index = Comparison.IndexOf(source.AsSpan(start), word.AsSpan(), Fold, out var matchLength);
        if (index < 0 || matchLength == 0) return null;
        var at = start + index;
        var end = at + matchLength;
        while (end < source.Length && IsCombiningMark(source, end))
            end = NextScalar(source, end);
        return new(at, end - at);
    }

    private static int WordQuality(string source, string word, SearchSpan span, bool messageBody = false)
    {
        if (word.Any(IsCjk)) return 3;
        var before = span.Start;
        while (before > 0)
        {
            before--;
            if (before > 0 && char.IsLowSurrogate(source[before]) && char.IsHighSurrogate(source[before - 1]))
                before--;
            if (!IsCombiningMark(source, before)) break;
        }
        var startOfWord = span.Start == 0 || !char.IsLetterOrDigit(source, before) ||
            messageBody && IsMessageCaseBoundary(source, span.Start);
        var end = span.Start + span.Length;
        var endOfWord = end == source.Length || !char.IsLetterOrDigit(source, end) ||
            messageBody && IsMessageCaseBoundary(source, end);
        return startOfWord ? endOfWord ? 3 : 2 : 1;
    }

    // Break camel-case in persisted message text, without changing metadata
    // matching. Combining marks belong to the preceding letter, not the split.
    private static bool IsMessageCaseBoundary(string source, int position)
    {
        if (Rune.DecodeFromUtf16(source.AsSpan(position), out var next, out _) != OperationStatus.Done ||
            !Rune.IsUpper(next)) return false;
        var before = source.AsSpan(0, position);
        while (Rune.DecodeLastFromUtf16(before, out var previous, out var length) == OperationStatus.Done)
        {
            if (Rune.GetUnicodeCategory(previous) is not (UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                return Rune.IsLower(previous);
            before = before[..^length];
        }
        return false;
    }

    private static bool IsCombiningMark(string source, int index) =>
        CharUnicodeInfo.GetUnicodeCategory(source, index) is UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static int NextScalar(string source, int index) => index + (char.IsSurrogatePair(source, index) ? 2 : 1);

    private static bool WithinOneEdit(string left, string right)
    {
        if (left.Length < 3 || Math.Abs(left.Length - right.Length) > 1) return false;
        left = left.ToLowerInvariant();
        right = right.ToLowerInvariant();
        var prefix = 0;
        while (prefix < left.Length && prefix < right.Length && left[prefix] == right[prefix]) prefix++;
        if (left.Length == right.Length)
        {
            if (prefix == left.Length) return false;
            if (left.AsSpan(prefix + 1).SequenceEqual(right.AsSpan(prefix + 1))) return true;
            return prefix + 1 < left.Length && left[prefix] == right[prefix + 1] && left[prefix + 1] == right[prefix] &&
                left.AsSpan(prefix + 2).SequenceEqual(right.AsSpan(prefix + 2));
        }
        var (longer, shorter) = left.Length > right.Length ? (left, right) : (right, left);
        return longer.AsSpan(prefix + 1).SequenceEqual(shorter.AsSpan(prefix));
    }

    private static bool IsCjk(char ch) => ch is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uac00' and <= '\ud7af';
    private static string Limit(string query) => query.Length <= MaximumLength ? query :
        query[..(char.IsHighSurrogate(query[MaximumLength - 1]) ? MaximumLength - 1 : MaximumLength)];

    private static bool IsDoubleQuote(char value) => value is '"' or '“' or '”';

    private static bool IsSearchWhitespace(char value) =>
        value == '\uFEFF' || (value != '\u0085' && char.IsWhiteSpace(value));

    private static string TrimEdges(string text, bool includeQuotes)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsWrapper(text[start])) start++;
        while (end > start && IsWrapper(text[end - 1])) end--;
        return text[start..end];

        bool IsWrapper(char value) => IsSearchWhitespace(value) ||
            (includeQuotes && (IsDoubleQuote(value) || value is '\'' or '`' or '‘' or '’'));
    }

    private static string Normalize(string value) =>
        WhiteSpace.Replace(TrimEdges(value, includeQuotes: false), " ").Replace('’', '\'').Replace('‘', '\'');
}
