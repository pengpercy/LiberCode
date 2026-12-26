using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>One passive, whole settled-reply log, not an HTML parser. No attributes,
/// nested fragments, entity decoding, URL resolution, file grants or executable interpretations.</summary>
public static class PlainPreTranscript
{
    private const int MaximumSource = 32 * 1024, MaximumLines = 256;

    public static bool HasExactRecordSource(ChatTurnRecord record, string source) =>
        source.StartsWith("<pre>", StringComparison.Ordinal) && !record.IsInherited && record.Execution is { Started: true, Status: ThreadStatus.Completed } &&
        source == (record.WorkLog?.FinalMarkdown ?? record.AssistantMarkdown) &&
        !record.Activities.Any(item => item.GeneratedImage?.MimeType == "image/png");

    public static bool TryRead(string source, out string text)
    {
        text = "";
        if (source.Length > MaximumSource || !source.StartsWith("<pre>", StringComparison.Ordinal) ||
            !source.EndsWith("\n</pre>", StringComparison.Ordinal)) return false;
        var body = source.AsSpan(5, source.Length - 11);
        var lines = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            // Do not recognize nested markup or entities. Keep ordinary log
            // characters, tabs, LF and CRLF; malformed Unicode stays fallback.
            if (c is '<' or '&' || char.IsControl(c) && c is not ('\r' or '\n' or '\t')) return false;
            if (c == '\r' && (i + 1 == body.Length || body[i + 1] != '\n')) return false;
            if (c == '\n' && ++lines > MaximumLines) return false;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 == body.Length || !char.IsLowSurrogate(body[++i])) return false;
            }
            else if (char.IsLowSurrogate(c)) return false;
        }
        if (body.StartsWith("\r\n", StringComparison.Ordinal)) body = body[2..];
        else if (body.StartsWith("\n", StringComparison.Ordinal)) body = body[1..];
        text = body.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        return !string.IsNullOrWhiteSpace(text);
    }
}
