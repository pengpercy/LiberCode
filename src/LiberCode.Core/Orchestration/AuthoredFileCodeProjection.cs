namespace LiberCode.Core.Orchestration;

/// <summary>Stable display and raw source mapping for one simple relative authored code path.
/// Recognition is lexical only; this type does not resolve, read or authorize files.</summary>
public sealed class AuthoredFileCodeProjection
{
    private const int MaximumSourceLength = 8192;
    private readonly string _raw;
    public string Display { get; }
    public string Spelling { get; }
    public string Label { get; }
    public int RawStart { get; }
    public int RawEnd { get; }
    public int VisibleEnd => RawStart + Label.Length;
    private int LabelRawStart => RawEnd - 1 - Label.Length;

    private AuthoredFileCodeProjection(string raw, int start, int end, string spelling, string label) =>
        (_raw, RawStart, RawEnd, Spelling, Label, Display) =
        (raw, start, end, spelling, label, raw[..start] + label + raw[end..]);

    public static AuthoredFileCodeProjection? TryCreate(string source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceLength || source.StartsWith("    ", StringComparison.Ordinal) ||
            source.Any(character => character is < ' ' or > '~') ||
            ChatProseDirection.Resolve(source) != ProseDirection.LeftToRight) return null;
        var start = source.IndexOf('`');
        if (start < 0 || !TranscriptMarkdown.TryReadInlineCode(source, start, out var spelling, out var end) ||
            end - start != spelling.Length + 2 || spelling.Length is < 3 or > 256 ||
            source.AsSpan(start + 1, spelling.Length).SequenceEqual(spelling) == false ||
            source.AsSpan(0, start).IndexOfAny("`[]<>~\\*_#|$@") >= 0 ||
            source.AsSpan(end).IndexOfAny("`[]<>~\\*_#|$@") >= 0 ||
            source.Contains("://", StringComparison.Ordinal)) return null;
        var parts = spelling.Split('/');
        if (parts.Length is < 2 or > 8 || parts.Any(part => part.Length == 0 ||
            !char.IsAsciiLetterOrDigit(part[0]) || !char.IsAsciiLetterOrDigit(part[^1]) ||
            part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))) return null;
        var label = parts[^1];
        var dot = label.LastIndexOf('.');
        if (dot <= 0 || label.Length - dot - 1 is < 1 or > 12 ||
            !label[(dot + 1)..].All(char.IsAsciiLetterOrDigit)) return null;
        return new(source, start, end, spelling, label);
    }

    public int RawOccurrenceOffset(int visibleOffset) => visibleOffset < RawStart ? visibleOffset :
        visibleOffset < VisibleEnd ? LabelRawStart + visibleOffset - RawStart :
        visibleOffset + RawEnd - VisibleEnd;

    // The label is an atomic inline slot. Interior label offsets are useful
    // for Find but cannot authorize partial clipboard ranges of the chip.
    public string CopyRawRange(int start, int end)
    {
        if (start < 0 || end > Display.Length || start >= end ||
            RawBoundary(start) is not { } rawStart || RawBoundary(end) is not { } rawEnd || rawEnd < rawStart) return "";
        return _raw[rawStart..rawEnd];
    }

    private int? RawBoundary(int offset) => offset <= RawStart ? offset :
        offset < VisibleEnd ? null : offset + RawEnd - VisibleEnd;
}
