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
    public sealed record LocalFootnoteTableCell(int Column, string Text);
    public sealed record LocalFootnoteTableRow(string Source, IReadOnlyList<LocalFootnoteTableCell> Cells);
    private static readonly IReadOnlyDictionary<int, LocalFootnoteTableRow> EmptyLocalTables =
        new Dictionary<int, LocalFootnoteTableRow>();
    public sealed record Footnotes(IReadOnlyList<FootnoteDefinition> Definitions,
        IReadOnlyList<FootnoteReference> References)
    {
        // Preserve exact recognized duplicate spans without changing the first-definition map.
        public IReadOnlyList<FootnoteDefinition> DuplicateDefinitions { get; init; } = [];
        public IReadOnlyDictionary<int, LocalInlineMathLine> LocalInlineMath { get; init; } = EmptyLocalMath;
        public IReadOnlyDictionary<int, LocalFootnoteTableRow> LocalTables { get; init; } = EmptyLocalTables;
    }

    private static readonly Footnotes EmptyFootnotes = new([], []);
    private readonly record struct FootnoteLine(int Start, int End);

    /// <summary>Projects source spans for local footnote navigation, without rewriting or interpreting definition bodies.</summary>
    public static Footnotes ReadFootnotes(string source, CancellationToken cancellation = default) =>
        ReadFootnotes(source, cancellation, localInlineMath: false, localMathOffTables: false);

    /// <summary>Explicit local Files preview only; never activates resources or evaluates math.</summary>
    public static Footnotes ReadOwnedLocalMathFootnotes(string source, CancellationToken cancellation = default) =>
        ReadFootnotes(source, cancellation, localInlineMath: true, localMathOffTables: false);

    /// <summary>Owned complete local Files preview with math OFF; only exact literal rectangular tables.</summary>
    public static Footnotes ReadOwnedLocalMathOffFootnotes(string source, CancellationToken cancellation = default) =>
        ReadFootnotes(source, cancellation, localInlineMath: false, localMathOffTables: true);

    private static Footnotes ReadFootnotes(string source, CancellationToken cancellation, bool localInlineMath, bool localMathOffTables)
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
        var tableRows = new Dictionary<int, LocalFootnoteTableRow>();
        var numbers = new Dictionary<string, (int Number, int Occurrence)>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        foreach (var span in prose)
        {
            cancellation.ThrowIfCancellationRequested();
            var (start, length) = span.GetOffsetAndLength(source.Length);
            if (length > FootnoteParagraphLimit) continue;
            var paragraph = masked.Substring(start, length);
            while (lineNumber + 1 < lines.Count && lines[lineNumber + 1].Start <= start) lineNumber++;
            // The ordinary parser cannot infer inline coordinates in tables. The
            // owned math-OFF route may instead admit a complete physical table
            // whose exact source-to-cell correspondence has been established.
            if (paragraph.Contains('|'))
            {
                if (localMathOffTables && TryReadOwnedLocalFootnoteTable(source, masked, lines,
                    lineNumber, start, start + length) is { } table)
                {
                    foreach (var (row, cells) in table.OrderBy(pair => pair.Key))
                    {
                        tableRows.Add(row, cells);
                        foreach (var cell in cells.Cells)
                            if (!ScanReferences(cell.Text, lines[row].Start + cell.Column, null))
                                return EmptyFootnotes;
                    }
                }
                continue;
            }
            if (paragraph.Contains('<')) continue;
            // A supported line is captured once from the complete physical
            // source and is consumed by the same owner-bound rendered paragraph.
            // Do not guess math across trimmed, masked or multiple source rows.
            IReadOnlyDictionary<int, int>? math = null;
            if (localInlineMath && start == lines[lineNumber].Start &&
                start + length == lines[lineNumber].End &&
                source.AsSpan(start, length).SequenceEqual(paragraph) &&
                ReadLocalInlineMathSpans(paragraph) is { Count: > 0 } admitted)
            {
                math = admitted;
                mathLines.Add(lineNumber, new(paragraph, admitted));
            }
            if (!ScanReferences(paragraph, start, math)) return EmptyFootnotes;
        }
        return new(orderedDefinitions.AsReadOnly(), references.AsReadOnly())
        {
            DuplicateDefinitions = duplicateDefinitions.AsReadOnly(),
            LocalInlineMath = mathLines.Count == 0 ? EmptyLocalMath : mathLines,
            LocalTables = tableRows.Count == 0 ? EmptyLocalTables : tableRows
        };

        bool ScanReferences(string paragraph, int start, IReadOnlyDictionary<int, int>? math)
        {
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
                    if (references.Count == FootnoteReferenceLimit) return false;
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
            return true;
        }

        void FlushParagraph()
        {
            if (paragraphStart >= 0) prose.Add(new(paragraphStart, paragraphEnd));
            paragraphStart = paragraphEnd = -1;
        }
    }

    private static Dictionary<int, LocalFootnoteTableRow>? TryReadOwnedLocalFootnoteTable(
        string source, string masked, List<FootnoteLine> lines, int first, int start, int end)
    {
        if (start != lines[first].Start || first + 2 >= lines.Count) return null;
        var result = new Dictionary<int, LocalFootnoteTableRow>();
        var width = 0;
        for (var row = first; row < lines.Count && lines[row].Start < end; row++)
        {
            // Three header/body lines minimum, at most 64 data rows and 8 columns.
            // The whole physical block must be rectangular: never give a dropped
            // extra cell a navigation target or number a note from hidden text.
            var (from, to) = lines[row];
            if (row - first >= 66 || to > end ||
                !source.AsSpan(from, to - from).SequenceEqual(masked.AsSpan(from, to - from))) return null;
            var line = source[from..to];
            if (line.Length < 3 || line[0] != '|' || line[^1] != '|') return null;
            var cells = new List<LocalFootnoteTableCell>();
            for (var left = 1; left < line.Length;)
            {
                var right = line.IndexOf('|', left);
                if (right < 0 || cells.Count == 8) return null;
                var column = left;
                while (column < right && line[column] == ' ') column++;
                var after = right;
                while (after > column && line[after - 1] == ' ') after--;
                if (after == column) return null;
                var text = line[column..after];
                if (row == first + 1)
                {
                    if (text.Trim(':') is not { Length: >= 3 } dashes || !dashes.All(c => c == '-')) return null;
                }
                else if (!IsLiteralFootnoteTableCell(text, allowReference: row > first + 1)) return null;
                cells.Add(new(column, text));
                left = right + 1;
            }
            // Confirm the existing actual renderer will consume precisely the
            // same cells. This also excludes any decoding/pipe transformation.
            if (!SplitCells(line).SequenceEqual(cells.Select(cell => cell.Text), StringComparer.Ordinal)) return null;
            if (row == first) width = cells.Count;
            else if (cells.Count != width) return null;
            if (row > first + 1)
                result.Add(row, new(line, cells.AsReadOnly()));
            if (to == end) return result.Count > 0 ? result : null;
        }
        return null;
    }

    // Math OFF leaves only a literal paired TeX spelling in a cell. Other
    // escaped punctuation, active markup, links, code, paths and ambiguous
    // nested syntax are not granted new footnote controls.
    private static bool IsLiteralFootnoteTableCell(string text, bool allowReference)
    {
        if (text.Contains("www.", StringComparison.OrdinalIgnoreCase)) return false;
        var tex = false;
        for (var i = 0; i < text.Length;)
        {
            if (allowReference && TryReadFootnoteLabel(text.AsSpan(i), out _, out var width))
            {
                i += width;
                continue;
            }
            if (allowReference && text[i] == '\\' && i + 1 < text.Length &&
                (text[i + 1] == '(' && !tex || text[i + 1] == ')' && tex))
            {
                tex = !tex;
                i += 2;
                continue;
            }
            var ch = text[i++];
            if (!char.IsAsciiLetterOrDigit(ch) &&
                ch is not (' ' or '$' or '.' or ',' or '+' or '-' or '(' or ')' or '!' or '?')) return false;
        }
        return !tex;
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
