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

    /// <summary>Reads a conservative, inert native insight block, shared by render and find.</summary>
    public static string? ReadInsight(string[] lines, ref int index, CancellationToken cancellation = default)
    {
        if (!TryInsightStart(lines, index, out var indentation)) return null;
        var text = new StringBuilder(InsightTitle);
        CodeFence? insideFence = null;
        while (++index < lines.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = lines[index];
            if (index == lines.Length - 1 && line.Length == 0) break; // trailing newline delimiter
            if (insideFence is { } fence)
            {
                if (IsFenceClosing(line, fence)) insideFence = null;
            }
            else if (ReadFence(line) is { } opener)
                insideFence = opener;
            else
            {
                var trimmed = line.AsSpan().TrimStart(' ');
                if (line.Length - trimmed.Length == indentation && IsInsightRule(trimmed, opening: false))
                {
                    index++;
                    break;
                }
            }
            // Do not interpret Markdown, links or raw HTML inside this native callout.
            text.Append('\n').Append(line);
        }
        return text.ToString();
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
