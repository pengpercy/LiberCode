using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    private const string InsightTitle = "Insight";

    // Recognize only a stand-alone marker. A lazy line after a quote or paragraph
    // is not enough proof of a new callout in the native transcript parser.
    private static bool TryInsightStart(string[] lines, int index, out int indentation)
    {
        indentation = 0;
        if (index > 0 && !string.IsNullOrWhiteSpace(lines[index - 1])) return false;
        var line = lines[index].AsSpan();
        if (index == 0 && !line.IsEmpty && line[0] == '\uFEFF') line = line[1..];
        var trimmed = line.TrimStart(' ');
        indentation = line.Length - trimmed.Length;
        return indentation <= 3 && IsInsightRule(trimmed, opening: true);
    }

    public readonly record struct InsightParagraph(int QuoteDepth, string Text);

    /// <summary>Reads a conservative, inert native insight block, shared by render and find.</summary>
    public static IReadOnlyList<InsightParagraph>? ReadInsight(string[] lines, ref int index, CancellationToken cancellation = default)
    {
        if (!TryInsightStart(lines, index, out var indentation)) return null;
        var paragraphs = new List<InsightParagraph>();
        var text = new StringBuilder(InsightTitle);
        var paragraphDepth = 0;
        (int Depth, CodeFence Fence)? insideFence = null;
        while (++index < lines.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var raw = lines[index].AsSpan();
            if (index == lines.Length - 1 && raw.IsEmpty) break; // trailing newline delimiter
            if (insideFence is { } fenced)
            {
                var fenceLine = raw;
                // Only peel the fence's own quote prefix. Literal additional
                // > characters belong to the fenced content, not nested rails.
                if (fenced.Depth == 0 || ReadQuotePrefixes(ref fenceLine, fenced.Depth) == fenced.Depth)
                {
                    if (IsClosingFence(fenceLine, fenced.Fence)) insideFence = null;
                    Append(fenced.Depth, fenceLine);
                    continue;
                }
                // Explicit quote ended, so its fence cannot consume the outer rule.
                insideFence = null;
            }

            var trimmed = raw.TrimStart(' ');
            if (raw.Length - trimmed.Length == indentation && IsInsightRule(trimmed, opening: false))
            {
                index++;
                break;
            }
            var content = raw;
            var depth = ReadQuotePrefixes(ref content, maximumDepth: 3);
            if (ReadFence(content) is { } opener) insideFence = (depth, opener);
            Append(depth, content);
        }
        paragraphs.Add(new(paragraphDepth, text.ToString()));
        return paragraphs;

        void Append(int depth, ReadOnlySpan<char> line)
        {
            if (paragraphDepth != depth)
            {
                paragraphs.Add(new(paragraphDepth, text.ToString()));
                paragraphDepth = depth;
                text.Clear();
            }
            else text.Append('\n');

            // Do not interpret other Markdown, links or raw HTML inside this native callout.
            text.Append(line);
        }
    }

    internal static int ReadQuotePrefixes(ref ReadOnlySpan<char> line, int maximumDepth)
    {
        var depth = 0;
        while (depth < maximumDepth)
        {
            var trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length > 3 || trimmed.IsEmpty || trimmed[0] != '>') break;
            line = trimmed[1..];
            if (!line.IsEmpty && line[0] is ' ' or '\t') line = line[1..];
            depth++;
        }
        return depth;
    }

    private static bool IsInsightRule(ReadOnlySpan<char> line, bool opening)
    {
        line = line.TrimEnd(" \t");
        if (!line.IsEmpty && line[0] == '`')
        {
            if (line.Length < 2 || line[^1] != '`') return false;
            line = line[1..^1];
        }
        if (opening)
        {
            const string title = "★ " + InsightTitle;
            if (!line.StartsWith(title, StringComparison.Ordinal) || line.Length <= title.Length ||
                line[title.Length] is not (' ' or '\t')) return false;
            line = line[title.Length..].TrimStart(" \t");
        }
        return line.Length >= 3 && line.IndexOfAnyExcept('─') < 0;
    }
}
