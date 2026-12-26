using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Display-only recognition of bounded, literal authored mention
/// reference syntax. Never resolves a context, authorizes a file, or opens a
/// link. The supplied raw source remains the clipboard and Find identity.</summary>
public sealed class AuthoredContextLabelProjection
{
    private const int MaxSource = 8192;
    private const int MaxReferences = 16;
    private const string MentionStart = "(t3-context://v1/mention/";
    private const string ContextScheme = "t3-context://";
    private readonly string _raw;
    private readonly LabelSpan[] _labels;
    private readonly record struct LabelSpan(int Start, int End, int RawStart, int RawEnd);
    public string Display { get; }

    private AuthoredContextLabelProjection(string raw, string display, LabelSpan[] labels) =>
        (_raw, Display, _labels) = (raw, display, labels);

    public static AuthoredContextLabelProjection? TryCreate(string source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length is 0 or > MaxSource || !source.Contains(MentionStart, StringComparison.Ordinal))
            return null;
        // Exact small literal prose subset. Do not combine independent rich
        // projections or reinterpret code/HTML, mixed direction, controls or
        // a reference embedded in an indented code block.
        if (source.Any(ch => (ch is < ' ' or > '~') && ch is not ('\r' or '\n')) ||
            source.AsSpan().IndexOfAny("`<>~\\#|$@") >= 0 ||
            source.StartsWith("    ", StringComparison.Ordinal) ||
            source.Contains("\n    ", StringComparison.Ordinal) ||
            source.Contains("\r    ", StringComparison.Ordinal))
            return null;
        var labels = new List<LabelSpan>();
        var display = new StringBuilder(source.Length);
        var unconsumed = 0;
        for (var i = 0; i < source.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            if (source[i] != '[')
            {
                if (i == 0 || source[i - 1] is '\r' or '\n')
                {
                    var line = source.AsSpan(i);
                    if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("+ ", StringComparison.Ordinal) ||
                        line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("===", StringComparison.Ordinal))
                        return null;
                    var digits = 0;
                    while (digits < line.Length && digits < 10 && char.IsAsciiDigit(line[digits])) digits++;
                    if (digits > 0 && digits + 1 < line.Length &&
                        (line[digits] is '.' or ')') && line[digits + 1] == ' ') return null;
                }
                if (source[i] is ']' or '*' or '_' ||
                    source.AsSpan(i).StartsWith(ContextScheme, StringComparison.Ordinal))
                    return null;
                i++;
                continue;
            }
            if (labels.Count == MaxReferences || i > 0 && !char.IsWhiteSpace(source[i - 1]))
                return null;
            var labelEnd = source.IndexOf(']', i + 1);
            if (labelEnd <= i + 1 || labelEnd - i - 1 > 96 ||
                !source.AsSpan(labelEnd + 1).StartsWith(MentionStart, StringComparison.Ordinal))
                return null;
            var label = source.AsSpan(i + 1, labelEnd - i - 1);
            if (label[0] == ' ' || label[^1] == ' ' ||
                !PlainLabel(label))
                return null;
            var idStart = labelEnd + 1 + MentionStart.Length;
            var end = source.IndexOf(')', idStart);
            if (end <= idStart || end - idStart > 128 || !PlainId(source.AsSpan(idStart, end - idStart)))
                return null;
            end++;
            if (end < source.Length && !char.IsWhiteSpace(source[end]) && source[end] is not ('.' or ',' or '!' or '?' or ';' or ':'))
                return null;

            display.Append(source, unconsumed, i - unconsumed);
            var visibleStart = display.Length;
            display.Append(label);
            labels.Add(new(visibleStart, display.Length, i, end));
            unconsumed = i = end;
        }
        if (labels.Count == 0) return null;
        display.Append(source, unconsumed, source.Length - unconsumed);
        return new(source, display.ToString(), labels.ToArray());

        static bool PlainLabel(ReadOnlySpan<char> label)
        {
            foreach (var ch in label)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '.' or '_' or '*' or '=' or '-')) return false;
            return true;
        }
        static bool PlainId(ReadOnlySpan<char> id)
        {
            foreach (var ch in id)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')) return false;
            return true;
        }
    }

    public int RawOccurrenceOffset(int visibleOffset)
    {
        var delta = 0;
        foreach (var label in _labels)
        {
            if (visibleOffset < label.Start) break;
            if (visibleOffset < label.End) return label.RawStart + 1 + visibleOffset - label.Start;
            delta = label.RawEnd - label.End;
        }
        return visibleOffset + delta;
    }

    // Only an already-present literal bare URL outside every label may be
    // supplied to the existing ordinary chat browser link presentation.
    public bool IsUnchangedRawLink(int start, int end, Uri displayedUri)
    {
        if (_labels.Any(label => label.Start < end && label.End > start)) return false;
        var rawStart = RawOccurrenceOffset(start);
        return ChatWebUrls.TryReadBare(_raw, rawStart, out var rawEnd, out var rawUri) &&
            rawEnd - rawStart == end - start && rawUri == displayedUri;
    }

    // Whole label selection copies its exact authored reference, including
    // delimiters; a partial literal selection copies only those actual label
    // characters. Prose outside a reference is never rewritten.
    public string CopyRawRange(int start, int end)
    {
        if (start < 0 || end > Display.Length || start >= end) return "";
        var copied = new StringBuilder();
        var visible = 0;
        var raw = 0;
        foreach (var label in _labels)
        {
            AppendLiteral(visible, label.Start, raw);
            var first = Math.Max(start, label.Start);
            var last = Math.Min(end, label.End);
            if (first < last)
            {
                if (first == label.Start && last == label.End)
                    copied.Append(_raw, label.RawStart, label.RawEnd - label.RawStart);
                else
                    copied.Append(_raw, label.RawStart + 1 + first - label.Start, last - first);
            }
            visible = label.End;
            raw = label.RawEnd;
        }
        AppendLiteral(visible, Display.Length, raw);
        return copied.ToString();

        void AppendLiteral(int visibleStart, int visibleEnd, int rawStart)
        {
            var first = Math.Max(start, visibleStart);
            var last = Math.Min(end, visibleEnd);
            if (first < last) copied.Append(_raw, rawStart + first - visibleStart, last - first);
        }
    }
}
