using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>
/// Bounded display-only projection for a simple authored [label](web-url).
/// It may only replace a destination that the existing raw bare-link route
/// already recognizes at exactly the same source boundary.
/// </summary>
public sealed class AuthoredWebLinkProjection
{
    public readonly record struct LinkSpan(int RawStart, int RawEnd, int VisibleStart, int VisibleEnd,
        string Label, Uri Destination);
    private const int MaximumSourceLength = 131_072;
    private const int MaximumLinks = 64;
    private readonly string _raw;
    public string Display { get; }
    public IReadOnlyList<LinkSpan> Links { get; }

    private AuthoredWebLinkProjection(string raw, string display, LinkSpan[] links) =>
        (_raw, Display, Links) = (raw, display, Array.AsReadOnly(links));

    public static AuthoredWebLinkProjection? TryCreate(string source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        // Do not compose independent formatting projections or interpret an
        // authored context, code, citation, image, HTML or thread token.
        // This initial subset is printable ASCII single-line prose only;
        // indented code and any non-ASCII (including mixed-direction) text
        // retain their exact existing native raw/strike path.
        if (source.Length > MaximumSourceLength || !source.Contains('[') ||
            source.StartsWith("    ", StringComparison.Ordinal) ||
            source.Any(character => character is < ' ' or > '~') ||
            source.AsSpan().IndexOfAny("`<>~\\\r\n") >= 0 ||
            source.Contains("t3-", StringComparison.OrdinalIgnoreCase) ||
            source.Contains(NativeThreadLinks.HostedPrefix, StringComparison.OrdinalIgnoreCase) ||
            source.Contains("![", StringComparison.Ordinal) ||
            ChatProseDirection.Resolve(source) != ProseDirection.LeftToRight) return null;
        var display = new StringBuilder(source.Length);
        var links = new List<LinkSpan>();
        var consumedRaw = 0;
        for (var i = 0; i < source.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            if (source[i] == '[')
            {
                if (links.Count >= MaximumLinks || !TranscriptMarkdown.TryReadInlineLink(source, i, out var parsed) ||
                    !PlainLabel(parsed.Label) || parsed.Destination.AsSpan().IndexOfAny("()[]") >= 0 ||
                    !source.AsSpan(i, parsed.End - i).SequenceEqual($"[{parsed.Label}]({parsed.Destination})")) return null;
                var destinationStart = i + parsed.Label.Length + 3;
                if (!ChatWebUrls.TryCreate(parsed.Destination, out var explicitUri) ||
                    !ChatWebUrls.TryReadBare(source, destinationStart, out var bareEnd, out var bareUri) ||
                    bareEnd != parsed.End - 1 || bareUri != explicitUri ||
                    !string.Equals(bareUri.OriginalString, parsed.Destination, StringComparison.Ordinal)) return null;
                display.Append(source, consumedRaw, i - consumedRaw);
                var visibleStart = display.Length;
                display.Append(parsed.Label);
                links.Add(new(i, parsed.End, visibleStart, display.Length, parsed.Label, bareUri));
                consumedRaw = i = parsed.End;
                continue;
            }
            if (source[i] == ']') return null;
            // The raw renderer already skips the whole span of a bare URL.
            // Do not discover an apparent Markdown token inside that URL.
            if (ChatWebUrls.TryReadBare(source, i, out var end, out _)) { i = end; continue; }
            i++;
        }
        if (links.Count == 0) return null;
        display.Append(source, consumedRaw, source.Length - consumedRaw);
        var visible = display.ToString();
        if (ChatProseDirection.Resolve(visible) != ProseDirection.LeftToRight) return null;
        return new(source, visible, links.ToArray());
    }

    private static bool PlainLabel(string label) =>
        label.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(label[0]) &&
        char.IsAsciiLetterOrDigit(label[^1]) && label.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is ' ' or '-' or '.');

    // A Find occurrence in a visible label points to the authored label's
    // actual UTF-16 offset, not the destination or the opening bracket.
    public int RawOccurrenceOffset(int visibleOffset)
    {
        var delta = 0;
        foreach (var link in Links)
        {
            if (visibleOffset < link.VisibleStart) break;
            if (visibleOffset < link.VisibleEnd) return link.RawStart + 1 + visibleOffset - link.VisibleStart;
            delta = link.RawEnd - link.VisibleEnd;
        }
        return visibleOffset + delta;
    }

    // The actual inline link is one atomic layout slot. Copy only exact
    // projected boundaries; an interior label offset may exist for Find but
    // is not an eligible native selection boundary for the atomic link.
    public string CopyRawRange(int start, int end)
    {
        if (start < 0 || end > Display.Length || start >= end ||
            RawBoundary(start) is not { } rawStart || RawBoundary(end) is not { } rawEnd || rawEnd < rawStart)
            return "";
        return _raw[rawStart..rawEnd];
    }

    private int? RawBoundary(int visibleOffset)
    {
        var delta = 0;
        foreach (var link in Links)
        {
            if (visibleOffset < link.VisibleStart) break;
            if (visibleOffset == link.VisibleStart) return link.RawStart;
            if (visibleOffset < link.VisibleEnd) return null;
            delta = link.RawEnd - link.VisibleEnd;
        }
        return visibleOffset + delta;
    }
}
