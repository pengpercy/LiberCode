using System.Text;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Preview;

/// <summary>Inert sections for the virtualized inspector, never an editable document.</summary>
public sealed record ReadOnlyMarkdownPreview(string Source, bool Literal)
{
    public const int MaximumBytes = 2 * 1024 * 1024;
    private const int SectionLength = 4096;
    private const int SectionLines = 32;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IReadOnlyList<ReadOnlyMarkdownPreview>? Decode(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is 0 or > MaximumBytes || bytes.Contains((byte)0)) return null;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        string source;
        try { source = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }

        var sections = new List<ReadOnlyMarkdownPreview>();
        var start = 0;
        var lines = 0;
        TranscriptMarkdown.CodeFence? fence = null;
        var quoteDepth = 0;
        var continued = false;
        void Flush(int end)
        {
            if (end > start) sections.Add(new(source[start..end], continued || fence.HasValue));
            start = end;
            lines = 0;
            continued = fence.HasValue;
        }

        for (var offset = 0; offset < source.Length;)
        {
            token.ThrowIfCancellationRequested();
            var length = source.AsSpan(offset).IndexOfAny('\r', '\n');
            if (length < 0) length = source.Length - offset;
            var line = source.AsSpan(offset, length);
            var end = offset + length;
            if (end < source.Length && source[end++] == '\r' && end < source.Length && source[end] == '\n') end++;
            if (end - start > SectionLength || lines >= SectionLines) Flush(offset);
            var body = line;
            if (fence.HasValue && TranscriptMarkdown.ReadQuotePrefixes(ref body, quoteDepth) != quoteDepth)
            {
                // As in ReadFenceBody, the first shallower line belongs to the outer
                // document. Preserve it, even if it immediately opens a new fence.
                Flush(offset);
                fence = null;
                continued = false;
            }
            if (fence is { } open)
            {
                if (TranscriptMarkdown.IsClosingFence(body, open)) fence = null;
            }
            else if (TranscriptMarkdown.ReadFenceBlockStart(line, out quoteDepth) is { } next)
            {
                // Isolate the opener so a long example cannot force a preceding
                // real task into literal mode when this section fills.
                Flush(offset);
                fence = next;
            }

            // Never interpret fragments of an oversized line/fence as fresh Markdown tasks.
            if (end - offset > SectionLength)
            {
                while (offset < end)
                {
                    var cut = Math.Min(offset + SectionLength, end);
                    if (cut < end && (char.IsHighSurrogate(source[cut - 1]) || source[cut - 1] == '\r')) cut--;
                    sections.Add(new(source[offset..cut], true));
                    offset = cut;
                }
                continued = fence.HasValue;
                start = end;
            }
            else
            {
                lines++;
                if (fence is null && (continued || line.IsEmpty && (lines >= 16 || end - start >= SectionLength / 2)))
                    Flush(end);
            }
            offset = end;
        }
        Flush(source.Length);
        return sections;
    }
}
