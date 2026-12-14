using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Canonical, comment-free T3 quote data. Never an executable URI or a request to load a thread.</summary>
public sealed record AssistantQuoteLink(string EnvironmentId, string ThreadId, string MessageId, AssistantTextSelector Selector)
{
    private const string Scheme = "t3-citation://v1/";
    private const string Marker = "[Assistant quote](";
    private const int MaxHref = 9 * (8000 + 3 * 4096 + 2 * 32) + 1000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string? Serialize() => FormatHref() is { } href ? Marker + href + ")" : null;

    public string? FormatHref()
    {
        if (!Valid(EnvironmentId, 4096) || !Valid(ThreadId, 4096) || !Valid(MessageId, 4096) ||
            !Valid(Selector.Text, 8000) || !Valid(Selector.Prefix, 32, allowEmpty: true) ||
            !Valid(Selector.Suffix, 32, allowEmpty: true) || Selector.Start < 0 || Selector.End <= Selector.Start ||
            AssistantTextSelector.Capture(Selector.Text, 0, Selector.Text.Length) is not { } quote ||
            quote.End != Selector.End - Selector.Start) return null;
        return Scheme + Uri.EscapeDataString(EnvironmentId) + "/" + Uri.EscapeDataString(ThreadId) + "/" +
            Uri.EscapeDataString(MessageId) + "?text=" + Form(Selector.Text) +
            "&start=" + Selector.Start.ToString(CultureInfo.InvariantCulture) +
            "&end=" + Selector.End.ToString(CultureInfo.InvariantCulture) +
            "&prefix=" + Form(Selector.Prefix) + "&suffix=" + Form(Selector.Suffix);
    }

    public static AssistantQuoteLink? Parse(string? marker) =>
        marker is { Length: <= MaxHref + 32 } && marker.StartsWith(Marker, StringComparison.Ordinal) &&
        marker.EndsWith(')') ? ParseHref(marker[Marker.Length..^1]) : null;

    public static AssistantQuoteLink? ParseHref(string href)
    {
        if (href.Length > MaxHref || !href.StartsWith(Scheme, StringComparison.Ordinal)) return null;
        var at = href.IndexOf('?');
        if (at <= Scheme.Length) return null;
        // Split the raw path before decoding. A literal slash or percent in an ID
        // must not gain a second meaning through URI canonicalization.
        var ids = href[Scheme.Length..at].Split('/', 4);
        var fields = href[(at + 1)..].Split('&', 6);
        if (ids.Length != 3 || fields.Length != 5 ||
            !fields[0].StartsWith("text=", StringComparison.Ordinal) ||
            !fields[1].StartsWith("start=", StringComparison.Ordinal) ||
            !fields[2].StartsWith("end=", StringComparison.Ordinal) ||
            !fields[3].StartsWith("prefix=", StringComparison.Ordinal) ||
            !fields[4].StartsWith("suffix=", StringComparison.Ordinal) ||
            !int.TryParse(fields[1].AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
            !int.TryParse(fields[2].AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var end)) return null;
        var link = new AssistantQuoteLink(Uri.UnescapeDataString(ids[0]), Uri.UnescapeDataString(ids[1]),
            Uri.UnescapeDataString(ids[2]), new(Unform(fields[0][5..]), start, end,
                Unform(fields[3][7..]), Unform(fields[4][7..])));
        // Accept exactly the bytes this action emits, not fragments, malformed
        // escapes, duplicate keys, alternate spellings, or embedded comments.
        return link.FormatHref() == href ? link : null;
    }

    public (int Start, int End)? LocateLocal(string threadId, string turnId, string visible)
    {
        if (EnvironmentId != "local" || ThreadId != threadId || MessageId != turnId ||
            Selector.LocateSelection(visible) is not { } match ||
            AssistantTextSelector.Capture(visible, match.Start, match.End) is not { } actual ||
            actual.Text != Selector.Text || !actual.Prefix.EndsWith(Selector.Prefix, StringComparison.Ordinal) ||
            !actual.Suffix.StartsWith(Selector.Suffix, StringComparison.Ordinal)) return null;
        return match;
    }

    // URLSearchParams and RFC 3986 path components have different safe sets.
    private static string Form(string value) => Uri.EscapeDataString(value)
        .Replace("%20", "+", StringComparison.Ordinal).Replace("%2A", "*", StringComparison.Ordinal)
        .Replace("~", "%7E", StringComparison.Ordinal);

    private static string Unform(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static bool Valid(string value, int limit, bool allowEmpty = false)
    {
        if (value.Length > limit || !allowEmpty && string.IsNullOrWhiteSpace(value)) return false;
        try { _ = StrictUtf8.GetByteCount(value); return true; }
        catch (EncoderFallbackException) { return false; }
    }
}
