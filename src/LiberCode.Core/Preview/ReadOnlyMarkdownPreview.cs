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
        var priorBlank = true;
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
            // Only move a complete, independently bounded explicit table across
            // a section boundary. Never reinterpret a fenced or partial row.
            if (offset > start && fence is null && !continued && priorBlank &&
                line.StartsWith("|", StringComparison.Ordinal) &&
                IsIndependentProse(source.AsSpan(start, offset - start)) &&
                TryReadBoundedTable(source, offset, token, out var tableEnd, out var tableLines) &&
                (tableEnd - start > SectionLength || lines + tableLines > SectionLines))
                Flush(offset);
            // A complete top-level math block can be cut by the ordinary blank
            // or size threshold before its closing marker. Only repair the
            // first source section after independently classified prose; a
            // later section might begin inside an untracked containing block.
            if (start == 0 && offset > 0 && fence is null && !continued && priorBlank &&
                line.SequenceEqual("$$") && IsIndependentProse(source.AsSpan(0, offset)) &&
                TryReadBoundedDisplayMath(source, offset, lines, token, out var mathEnd, out var mathLines))
            {
                Flush(offset);
                // The existing literal-math parser has admitted this whole
                // bounded span. Do not reinterpret an interior blank as a
                // prose section boundary; retain all original source characters.
                lines = mathLines;
                priorBlank = false;
                offset = mathEnd;
                continue;
            }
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
            priorBlank = line.IsEmpty;
            offset = end;
        }
        Flush(source.Length);
        return sections;
    }

    private static bool TryReadBoundedDisplayMath(string source, int start, int prefixLines,
        CancellationToken token, out int end, out int lines)
    {
        end = start;
        lines = 0;
        var rows = new List<string>(SectionLines);
        var offset = start;
        var internalBlank = false;
        var wouldSplit = false;
        while (rows.Count < SectionLines && TryReadLine(source, offset, out var row, out var next))
        {
            token.ThrowIfCancellationRequested();
            // The preview's budget includes both delimiters and original CR/LF,
            // which is stricter than the parser's normalized formula body.
            if (next - start > SectionLength) return false;
            if (rows.Count > 0 && (next > SectionLength || prefixLines + rows.Count >= SectionLines))
                wouldSplit = true;
            rows.Add(row);
            if (rows.Count > 1)
            {
                if (row.AsSpan().Trim().SequenceEqual("$$"))
                {
                    // Only exact unindented standalone markers. The parser,
                    // not a second formula grammar, admits the complete body.
                    if (row != "$$" || !internalBlank || !wouldSplit ||
                        !TranscriptMarkdown.TryReadNativeDisplayMath(rows.ToArray(), 0, out _, out var after) ||
                        after != rows.Count) return false;
                    end = next;
                    lines = rows.Count;
                    return true;
                }
                // Preserve the sectioner's existing quoted or top-level fence
                // behavior even if a formula-body parser would accept it.
                if (TranscriptMarkdown.ReadFenceBlockStart(row, out _) is not null) return false;
                if (row.Length == 0)
                {
                    internalBlank = true;
                    if (prefixLines + rows.Count >= 16 || next >= SectionLength / 2) wouldSplit = true;
                }
            }
            offset = next;
        }
        return false;
    }

    private static bool TryReadBoundedTable(string source, int start, CancellationToken token,
        out int end, out int lines)
    {
        end = start;
        lines = 0;
        var offset = start;
        if (!TryReadLine(source, offset, out var header, out offset) || !ExplicitRow(header, out var columns) ||
            !TryReadLine(source, offset, out var separator, out offset) || !ExplicitRow(separator, out _) ||
            !TranscriptMarkdown.IsTableStart([header, separator], 0) || offset - start > SectionLength)
            return false;

        lines = 2;
        end = offset;
        while (offset < source.Length)
        {
            token.ThrowIfCancellationRequested();
            // A long/ambiguous following line is not proof of a complete table.
            // The existing renderer accepts any nonempty pipe-containing row.
            if (!TryReadLine(source, offset, out var row, out var next)) return false;
            if (!row.Contains('|') || TranscriptMarkdown.SplitCells(row).Length == 0) break;
            if (lines >= SectionLines || next - start > SectionLength ||
                !ExplicitRow(row, out var cells) || cells != columns) return false;
            lines++;
            offset = next;
            end = offset;
        }
        return lines > 2;
    }

    // Do not create a new parser boundary inside another Markdown construct.
    // Restrict this first repair to ordinary prose preceding the blank line;
    // open disclosures/math/frontmatter/list/code/HTML are not classified here.
    private static bool IsIndependentProse(ReadOnlySpan<char> prefix)
    {
        var atLineStart = true;
        foreach (var character in prefix)
        {
            if (character is '\r' or '\n') { atLineStart = true; continue; }
            if (atLineStart && !char.IsLetter(character)) return false;
            atLineStart = false;
            if (!char.IsLetterOrDigit(character) && !char.IsWhiteSpace(character) &&
                character is not ('.' or ',' or ':' or ';' or '!' or '?' or '\'' or '"'))
                return false;
        }
        return true;
    }

    private static bool ExplicitRow(string line, out int columns)
    {
        var trimmed = line.Trim();
        columns = 0;
        if (!line.StartsWith('|') || !trimmed.EndsWith('|')) return false;
        columns = TranscriptMarkdown.SplitCells(trimmed).Length;
        return columns > 1;
    }

    private static bool TryReadLine(string source, int offset, out string line, out int end)
    {
        line = "";
        end = offset;
        if (offset >= source.Length) return false;
        var remaining = source.AsSpan(offset, Math.Min(SectionLength + 1, source.Length - offset));
        var length = remaining.IndexOfAny('\r', '\n');
        if (length < 0)
        {
            if (remaining.Length > SectionLength || offset + remaining.Length != source.Length) return false;
            length = remaining.Length;
        }
        end = offset + length;
        if (end < source.Length && source[end++] == '\r' && end < source.Length && source[end] == '\n') end++;
        if (end - offset > SectionLength) return false;
        line = source.Substring(offset, length);
        return true;
    }
}
