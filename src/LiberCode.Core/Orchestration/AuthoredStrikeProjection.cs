using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Display-only strike markup for authored prose. The raw draft remains the copy authority.</summary>
public sealed class AuthoredStrikeProjection
{
    public readonly record struct StrikeSpan(int Start, int End, int RawStart, int RawEnd);
    private const int MaxSourceLength = 131_072;
    private const int MaxProbes = 512;
    private readonly string _raw;
    public string Display { get; }
    public IReadOnlyList<StrikeSpan> Strikes { get; }

    private AuthoredStrikeProjection(string raw, string display, IReadOnlyList<StrikeSpan> strikes) =>
        (_raw, Display, Strikes) = (raw, display, strikes);

    public static AuthoredStrikeProjection? TryCreate(string source, CancellationToken cancellation = default)
    {
        if (source.Length > MaxSourceLength || !source.Contains("~~", StringComparison.Ordinal)) return null;
        StringBuilder? display = null;
        List<StrikeSpan> spans = [];
        int unconsumed = 0, probes = 0;
        TranscriptMarkdown.CodeFence? fence = null;
        for (var i = 0; i < source.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            if (i == 0 || source[i - 1] is '\r' or '\n')
            {
                var newline = source.AsSpan(i).IndexOfAny('\r', '\n');
                var lineEnd = newline < 0 ? source.Length : i + newline;
                var line = source.AsSpan(i, lineEnd - i);
                if (fence is { } current)
                {
                    if (TranscriptMarkdown.IsClosingFence(line, current)) fence = null;
                    i = lineEnd + 1;
                    continue;
                }
                if (TranscriptMarkdown.ReadFence(line) is { } start)
                {
                    fence = start;
                    i = lineEnd + 1;
                    continue;
                }
            }
            if (ChatWebUrls.EndOfInertTag(source, i) is var tagEnd && tagEnd > i) { i = tagEnd; continue; }
            if (TranscriptMarkdown.TryReadInlineCode(source, i, out _, out var codeEnd)) { i = codeEnd; continue; }
            if (ChatWebUrls.TryReadBare(source, i, out var linkEnd, out _)) { i = linkEnd; continue; }
            if (source[i] != '~' || i + 1 == source.Length || source[i + 1] != '~') { i++; continue; }
            if (++probes > MaxProbes) return null;
            if (!TranscriptMarkdown.TryReadStrike(source, i, out var text, out var end) ||
                (i > 0 && char.IsLetterOrDigit(source[i - 1])) ||
                (end < source.Length && char.IsLetterOrDigit(source[end])) ||
                text.AsSpan().IndexOfAny("`<>[]") >= 0 ||
                text.Contains("://", StringComparison.Ordinal))
            {
                i++;
                continue;
            }
            display ??= new StringBuilder(source.Length);
            display.Append(source, unconsumed, i - unconsumed);
            var visibleStart = display.Length;
            display.Append(text);
            spans.Add(new(visibleStart, display.Length, i, end));
            unconsumed = i = end;
        }
        if (display is null) return null;
        display.Append(source, unconsumed, source.Length - unconsumed);
        return new(source, display.ToString(), spans);
    }

    public int RawOccurrenceOffset(int visibleOffset)
    {
        var delta = 0;
        foreach (var span in Strikes)
        {
            if (visibleOffset < span.Start) break;
            if (visibleOffset < span.End) return visibleOffset + delta + 2;
            delta += 4;
        }
        return visibleOffset + delta;
    }

    public bool IsUnchangedRawLink(int start, int end, Uri displayedUri)
    {
        var rawStart = RawOccurrenceOffset(start);
        return ChatWebUrls.TryReadBare(_raw, rawStart, out var rawEnd, out var rawUri) &&
            rawEnd - rawStart == end - start && rawUri == displayedUri;
    }

    public string CopyRawRange(int start, int end)
    {
        start = Math.Clamp(start, 0, Display.Length);
        end = Math.Clamp(end, start, Display.Length);
        if (start == end) return "";
        var rawStart = RawOccurrenceOffset(start);
        var rawEnd = RawOccurrenceOffset(end);
        foreach (var span in Strikes)
        {
            if (start == span.Start && end >= span.End) rawStart = span.RawStart;
            if (end == span.Start) rawEnd = span.RawStart;
            if (end == span.End) rawEnd = start <= span.Start ? span.RawEnd : span.RawEnd - 2;
            if (span.Start > end) break;
        }
        return _raw[rawStart..rawEnd];
    }
}
