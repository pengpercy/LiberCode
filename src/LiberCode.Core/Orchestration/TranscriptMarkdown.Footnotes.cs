namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    private const int FootnoteDocumentLimit = 120_000;
    private const int FootnoteDefinitionLimit = 128;
    private const int FootnoteReferenceLimit = 512;
    private const int FootnoteParagraphLimit = 8192;

    public sealed record FootnoteDefinition(string Id, Range Source, int Line, int Column, Range Marker);
    public sealed record FootnoteReference(string Id, int Number, int Occurrence, Range Source,
        int Line, int Column);
    // A confirmed physical source line and its literal, passive math ranges.
    // End offsets are exclusive and retain all authored delimiters.
    public sealed record LocalInlineMathLine(string Source, IReadOnlyDictionary<int, int> Spans);
    private static readonly IReadOnlyDictionary<int, LocalInlineMathLine> EmptyLocalMath =
        new Dictionary<int, LocalInlineMathLine>();
    public sealed record Footnotes(IReadOnlyList<FootnoteDefinition> Definitions,
        IReadOnlyList<FootnoteReference> References)
    {
        // Preserve exact recognized duplicate spans without changing the first-definition map.
        public IReadOnlyList<FootnoteDefinition> DuplicateDefinitions { get; init; } = [];
        public IReadOnlyDictionary<int, LocalInlineMathLine> LocalInlineMath { get; init; } = EmptyLocalMath;
    }

    private static readonly Footnotes EmptyFootnotes = new([], []);
    private readonly record struct FootnoteLine(int Start, int End);

    /// <summary>Projects source spans for local footnote navigation, without rewriting or interpreting definition bodies.</summary>
    public static Footnotes ReadFootnotes(string source, CancellationToken cancellation = default) =>
        ReadFootnotes(source, cancellation, localInlineMath: false);

    /// <summary>Explicit local Files preview only; never activates resources or evaluates math.</summary>
    public static Footnotes ReadOwnedLocalMathFootnotes(string source, CancellationToken cancellation = default) =>
        ReadFootnotes(source, cancellation, localInlineMath: true);

    private static Footnotes ReadFootnotes(string source, CancellationToken cancellation, bool localInlineMath)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length == 0 || source.Length > FootnoteDocumentLimit ||
            (!source.Contains("[^", StringComparison.Ordinal) &&
                (!localInlineMath || !source.Contains('$')))) return EmptyFootnotes;

        var masked = MaskMarkdownFrontmatter(source, cancellation);
        var lines = new List<FootnoteLine>();
        for (var start = 0; start < masked.Length;)
        {
            var relative = masked.AsSpan(start).IndexOfAny('\r', '\n');
            var end = relative < 0 ? masked.Length : start + relative;
            lines.Add(new(start, end));
            start = end < masked.Length ? AfterFrontmatterBreak(masked, end) : end;
        }

        var definitions = new Dictionary<string, FootnoteDefinition>(StringComparer.OrdinalIgnoreCase);
        var orderedDefinitions = new List<FootnoteDefinition>();
        var duplicateDefinitions = new List<FootnoteDefinition>();
        var prose = new List<Range>();
        CodeFence? fence = null;
        var comment = false;
        var displayMath = false;
        var paragraphStart = -1;
        var paragraphEnd = -1;
        var container = false;
        var afterBlank = true;
        var definitionsSeen = 0;
        for (var number = 0; number < lines.Count; number++)
        {
            cancellation.ThrowIfCancellationRequested();
            var (start, end) = lines[number];
            var line = masked.AsSpan(start, end - start);
            if (number == 0 && !line.IsEmpty && line[0] == '\uFEFF') { start++; line = line[1..]; }
            if (fence is { } active)
            {
                if (IsClosingFence(line, active)) fence = null;
                continue;
            }
            var trimmed = line.Trim(" \t");
            if (comment || trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                comment = !trimmed.Contains("-->", StringComparison.Ordinal);
                FlushParagraph();
                continue;
            }
            if (trimmed.SequenceEqual("$$")) { displayMath = !displayMath; FlushParagraph(); continue; }
            if (displayMath) continue;
            if (ReadFence(line) is { } open) { fence = open; FlushParagraph(); continue; }
            if (trimmed.IsEmpty) { FlushParagraph(); afterBlank = true; continue; }
            if (StartsWebReferenceRawHtml(trimmed)) return EmptyFootnotes;

            var unpadded = line.TrimStart(' ');
            var indent = line.Length - unpadded.Length;
            var startsContainer = unpadded[0] == '>' ||
                (unpadded[0] is '-' or '*' or '+' || char.IsAsciiDigit(unpadded[0])) &&
                    ListMarker(line.ToString()) is not null;
            var blockStart = paragraphStart < 0;
            if (afterBlank && indent == 0 && !startsContainer) container = false;
            afterBlank = false;
            if (startsContainer) { container = true; FlushParagraph(); continue; }
            if (indent > 3 || unpadded[0] == '\t' || container) { FlushParagraph(); continue; }

            if (blockStart && TryReadFootnoteLabel(unpadded, out var id, out var width) &&
                width < unpadded.Length && unpadded[width] == ':' &&
                !unpadded[(width + 1)..].Trim(" \t").IsEmpty)
            {
                if (++definitionsSeen > FootnoteDefinitionLimit) return EmptyFootnotes;
                var firstLine = number;
                for (var next = number + 1; next < lines.Count; next++)
                {
                    var continuation = masked.AsSpan(lines[next].Start, lines[next].End - lines[next].Start);
                    if (continuation.Trim(" \t").IsEmpty) continue;
                    if (!continuation.StartsWith("    ", StringComparison.Ordinal) && continuation[0] != '\t') break;
                    number = next;
                }
                var definition = new FootnoteDefinition(id, new Range(start, lines[number].End), firstLine,
                    start + indent - lines[firstLine].Start, new Range(start + indent, start + indent + width));
                if (definitions.TryAdd(id, definition)) orderedDefinitions.Add(definition);
                else duplicateDefinitions.Add(definition with { Id = definitions[id].Id });
                continue;
            }

            if (unpadded[0] == '#' && HeadingLevel(unpadded.ToString()) > 0)
            { FlushParagraph(); continue; }
            if (paragraphStart < 0) paragraphStart = start;
            paragraphEnd = end;
        }

        FlushParagraph();
        if (definitions.Count == 0 && !localInlineMath) return EmptyFootnotes;
        var references = new List<FootnoteReference>();
        var mathLines = new Dictionary<int, LocalInlineMathLine>();
        var numbers = new Dictionary<string, (int Number, int Occurrence)>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        foreach (var span in prose)
        {
            cancellation.ThrowIfCancellationRequested();
            var (start, length) = span.GetOffsetAndLength(source.Length);
            if (length > FootnoteParagraphLimit) continue;
            var paragraph = masked.Substring(start, length);
            // Native table rendering has different source-to-inline mapping.
            if (paragraph.Contains('|') || paragraph.Contains('<')) continue;
            // A supported line is captured once from the complete physical
            // source and is consumed by the same owner-bound rendered paragraph.
            // Do not guess math across trimmed, masked or multiple source rows.
            while (lineNumber + 1 < lines.Count && lines[lineNumber + 1].Start <= start) lineNumber++;
            IReadOnlyDictionary<int, int>? math = null;
            if (localInlineMath && start == lines[lineNumber].Start &&
                start + length == lines[lineNumber].End &&
                source.AsSpan(start, length).SequenceEqual(paragraph) &&
                ReadLocalInlineMathSpans(paragraph) is { Count: > 0 } admitted)
            {
                math = admitted;
                mathLines.Add(lineNumber, new(paragraph, admitted));
            }
            for (var offset = 0; offset < paragraph.Length;)
            {
                if (math?.TryGetValue(offset, out var mathEnd) == true)
                {
                    offset = mathEnd;
                    continue;
                }
                if (paragraph[offset] == '`' && !IsEscaped(paragraph, offset) &&
                    TryReadInlineCode(paragraph, offset, out _, out var codeEnd)) { offset = codeEnd; continue; }
                if (paragraph[offset] == '!' && TryReadInlineImage(paragraph, offset, out _, out _, out var imageEnd))
                { offset = imageEnd; continue; }
                if (paragraph[offset] != '[' || IsEscaped(paragraph, offset)) { offset++; continue; }
                if (TryReadInlineLink(paragraph, offset, out var link)) { offset = link.End; continue; }
                if ((offset == 0 || paragraph[offset - 1] is not ('!' or '[' or ']')) &&
                    TryReadFootnoteLabel(paragraph.AsSpan(offset), out var id, out var width) &&
                    (offset + width == paragraph.Length || paragraph[offset + width] is not (':' or '(' or '[')) &&
                    definitions.TryGetValue(id, out var definition))
                {
                    if (references.Count == FootnoteReferenceLimit) return EmptyFootnotes;
                    var value = numbers.TryGetValue(id, out var seen)
                        ? (seen.Number, seen.Occurrence + 1) : (numbers.Count + 1, 1);
                    numbers[id] = value;
                    var absolute = start + offset;
                    while (lineNumber + 1 < lines.Count && lines[lineNumber + 1].Start <= absolute) lineNumber++;
                    references.Add(new(definition.Id, value.Item1, value.Item2,
                        new Range(absolute, absolute + width), lineNumber, absolute - lines[lineNumber].Start));
                    offset += width;
                    continue;
                }
                offset++;
            }
        }
        return new(orderedDefinitions.AsReadOnly(), references.AsReadOnly())
        { DuplicateDefinitions = duplicateDefinitions.AsReadOnly(), LocalInlineMath = mathLines.Count == 0 ? EmptyLocalMath : mathLines };

        void FlushParagraph()
        {
            if (paragraphStart >= 0) prose.Add(new(paragraphStart, paragraphEnd));
            paragraphStart = paragraphEnd = -1;
        }
    }

    // Only explicit owner-bound local Files preview opts into this subset.
    // The ordinary source line must be literal apart from admitted footnote
    // labels and closed native single-dollar spans. Mixed markup, URL/file
    // spellings, containers, escapes and every other math grammar are untouched.
    private static IReadOnlyDictionary<int, int>? ReadLocalInlineMathSpans(string line)
    {
        if (line.Length == 0 || line.Length > FootnoteParagraphLimit || !char.IsLetter(line[0]) ||
            char.IsWhiteSpace(line[^1]) || line.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("mailto:", StringComparison.OrdinalIgnoreCase)) return null;
        var spans = new Dictionary<int, int>();
        for (var i = 0; i < line.Length;)
        {
            if (line[i] == '$' && TryReadNativeMath(line, i, out var math) && !math.Display)
            {
                // Math is a literal run rather than an evaluator. Reject all
                // path, link, escape or markup spellings within that run.
                foreach (var ch in line.AsSpan(i + 1, math.End - i - 2))
                    if (!char.IsAsciiLetterOrDigit(ch) &&
                        ch is not (' ' or '[' or ']' or '^' or '_' or '+' or '-' or '*' or '=' or '(' or ')' or '.' or ','))
                        return null;
                spans.Add(i, math.End);
                i = math.End;
                continue;
            }
            if (TryReadFootnoteLabel(line.AsSpan(i), out _, out var width))
            {
                i += width;
                continue;
            }
            var value = line[i++];
            if (!char.IsLetterOrDigit(value) &&
                value is not (' ' or '$' or '.' or ',' or ':' or ';' or '?' or '!' or '(' or ')' or '+' or '-' or '\'')) return null;
        }
        return spans;
    }

    // Settled chat keeps exactly the same selectable block and Find ordinal
    // boundaries. Only ordinary, standalone, single-line authored notes and
    // reference paragraphs are admitted; the Files preview keeps its broader
    // existing source-span support.
    public static Footnotes ReadStandaloneSettledFootnotes(string source)
    {
        var notes = ReadFootnotes(source);
        if (notes.References.Count == 0) return EmptyFootnotes;
        var lines = SplitLines(source);
        bool Standalone(int line) => (uint)line < (uint)lines.Length &&
            (line == 0 || string.IsNullOrWhiteSpace(lines[line - 1])) &&
            (line + 1 == lines.Length || string.IsNullOrWhiteSpace(lines[line + 1]));
        foreach (var note in notes.Definitions)
        {
            var marker = "[^" + note.Id + "]:";
            if (!Standalone(note.Line) || source.AsSpan(note.Source).IndexOfAny('\r', '\n') >= 0 ||
                !lines[note.Line].StartsWith(marker, StringComparison.Ordinal) ||
                lines.Count(line => line.TrimStart().StartsWith(marker, StringComparison.OrdinalIgnoreCase)) != 1)
                return EmptyFootnotes;
            var definition = lines[note.Line].AsSpan(marker.Length).Trim();
            if (definition.IsEmpty || !Ordinary(definition)) return EmptyFootnotes;
        }
        foreach (var group in notes.References.GroupBy(reference => reference.Line))
        {
            if (!Standalone(group.Key)) return EmptyFootnotes;
            var line = lines[group.Key].AsSpan();
            if (line.IsEmpty || !char.IsLetter(line[0])) return EmptyFootnotes;
            var offset = 0;
            foreach (var reference in group.OrderBy(reference => reference.Column))
            {
                var marker = "[^" + reference.Id + "]";
                if (reference.Column < offset || reference.Column > line.Length - marker.Length ||
                    !line.Slice(reference.Column, marker.Length).Equals(marker, StringComparison.OrdinalIgnoreCase) ||
                    !Ordinary(line[offset..reference.Column])) return EmptyFootnotes;
                offset = reference.Column + marker.Length;
            }
            if (!Ordinary(line[offset..])) return EmptyFootnotes;
        }
        return notes;

        static bool Ordinary(ReadOnlySpan<char> text) => text.IndexOfAny("[]<>*_`~\\$") < 0 &&
            !text.Contains("://", StringComparison.Ordinal) &&
            !text.Contains("www.", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("mailto:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadFootnoteLabel(ReadOnlySpan<char> source, out string id, out int width)
    {
        id = "";
        width = 0;
        if (!source.StartsWith("[^", StringComparison.Ordinal)) return false;
        var end = 2;
        while (end < source.Length && end < 66)
        {
            if (source[end] == ']' && end > 2)
            {
                id = source[2..end].ToString();
                width = end + 1;
                return true;
            }
            if (!char.IsAsciiLetterOrDigit(source[end]) && source[end] is not ('_' or '-' or '.')) return false;
            end++;
        }
        return false;
    }
}
