using System.Text;
using LiberCode.Contracts;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Orchestration;

public sealed record ThreadFindHit(string TurnId, bool IsUser, int Occurrence, int Offset, int? ProgressIndex = null, int? AttachmentIndex = null);

public static class ThreadFind
{
    // Attachment cards are atomic scroll targets. Match their displayed/accessibility
    // name once per card without using its path, MIME type, or file contents.
    public static IEnumerable<ThreadFindHit> AttachmentHits(string turnId, IReadOnlyList<MessageAttachment> attachments, string query)
    {
        for (var index = 0; index < attachments.Count; index++)
            if (Occurrences(attachments[index].Name, query).Any())
                yield return new(turnId, IsUser: true, Occurrence: 0, Offset: 0, AttachmentIndex: index);
    }

    public static string VisibleMarkdown(string source, IReadOnlyList<InlineFileReference>? files = null) =>
        string.Join('\n', VisibleMarkdownBlocks(source, files));

    // The order and boundaries mirror the renderer's selectable text blocks.
    // This keeps ordinal matches aligned with highlighting and scroll targets.
    public static IEnumerable<string> VisibleMarkdownBlocks(string source, IReadOnlyList<InlineFileReference>? files = null)
    {
        if (string.IsNullOrEmpty(source)) yield break;
        var lines = SplitLines(source);
        for (var row = 0; row < lines.Length;)
        {
            var line = lines[row].Trim();
            if (line.Length == 0)
            {
                row++;
                continue;
            }

            if (IsFence(line))
            {
                var start = ++row;
                while (row < lines.Length && !IsFence(lines[row])) row++;
                yield return string.Join('\n', lines, start, row - start);
                row++;
            }
            else if (IsTableStart(lines, row))
            {
                var header = SplitCells(lines[row]);
                foreach (var cell in header) yield return VisibleInline(cell, files);
                row += 2; // The alignment/separator row isn't rendered.
                while (row < lines.Length && lines[row].Contains('|') && SplitCells(lines[row]) is { Length: > 0 } cells)
                {
                    for (var column = 0; column < header.Length; column++)
                        yield return column < cells.Length ? VisibleInline(cells[column], files) : "";
                    row++;
                }
            }
            else if (ListMarker(lines[row]) is { } item)
            {
                var block = new StringBuilder(item.Text);
                while (++row < lines.Length && ListMarker(lines[row]) is null && !string.IsNullOrWhiteSpace(lines[row]) &&
                       lines[row].TakeWhile(char.IsWhiteSpace).Count() > item.Indent)
                    block.Append('\n').Append(lines[row].Trim());
                yield return VisibleInline(block.ToString(), files);
            }
            else if (HeadingLevel(line) is var level && level > 0)
            {
                yield return VisibleInline(line[(level + 1)..], files);
                row++;
            }
            else
            {
                var block = new StringBuilder(line);
                while (++row < lines.Length && !string.IsNullOrWhiteSpace(lines[row]) && !IsFence(lines[row]) &&
                       HeadingLevel(lines[row].Trim()) == 0 && ListMarker(lines[row]) is null && !IsTableStart(lines, row))
                    block.Append('\n').Append(lines[row].Trim());
                yield return VisibleInline(block.ToString(), files);
            }
        }
    }

    private static bool IsFence(string line) => line.TrimStart().StartsWith("```", StringComparison.Ordinal);

    private static string VisibleInline(string source, IReadOnlyList<InlineFileReference>? files)
    {
        if (source.AsSpan().IndexOfAny('`', '*', '[') < 0) return source;
        var text = new StringBuilder(source.Length);
        AppendVisibleInline(text, source, files);
        return text.ToString();
    }

    private static void AppendVisibleInline(StringBuilder text, string line, IReadOnlyList<InlineFileReference>? files)
    {
        for (var i = 0; i < line.Length;)
        {
            // Match the order used by the timeline renderer: never parse
            // nested Markdown inside displayed code, bold, or a link label.
            if (line[i] == '`' && line.IndexOf('`', i + 1) is var codeEnd && codeEnd > i)
            {
                text.Append(line, i + 1, codeEnd - i - 1);
                i = codeEnd + 1;
            }
            else if (line.AsSpan(i).StartsWith("**", StringComparison.Ordinal) &&
                     line.IndexOf("**", i + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > i + 2)
            {
                text.Append(line, i + 2, boldEnd - i - 2);
                i = boldEnd + 2;
            }
            else if (line[i] == '[' && line.IndexOf("](", i + 1, StringComparison.Ordinal) is var labelEnd && labelEnd > i &&
                     line.IndexOf(')', labelEnd + 2) is var linkEnd && linkEnd > labelEnd)
            {
                var reference = files is { Count: > 0 } ? ResolveFileReference(line[(labelEnd + 2)..linkEnd], files) : null;
                if (reference is not null) text.Append(FileReferenceLabel(reference));
                else text.Append(line, i + 1, labelEnd - i - 1);
                i = linkEnd + 1;
            }
            else
            {
                text.Append(line[i++]);
            }
        }
    }

    public static IEnumerable<int> Occurrences(string text, string query)
    {
        if (query.Length == 0 || text.Length < query.Length) yield break;
        var haystack = Fold(text);
        var needle = Fold(query);
        for (var position = 0; position <= haystack.Length - needle.Length;)
        {
            var index = haystack.IndexOf(needle, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            yield return index;
            position = index + needle.Length;
        }
    }

    // An embedded link occupies one layout character even when its visible
    // label has several characters. Match the label, then map back to that slot.
    public static IEnumerable<(int Offset, int Length)> LayoutOccurrences(string layoutText, string query,
        IReadOnlyList<(int Offset, string Label)>? inlineLabels)
    {
        if (inlineLabels is not { Count: > 0 })
        {
            foreach (var offset in Occurrences(layoutText, query)) yield return (offset, query.Length);
            yield break;
        }

        var expanded = new StringBuilder(layoutText.Length);
        var positions = new List<int>(layoutText.Length);
        var next = 0;
        for (var index = 0; index < layoutText.Length; index++)
        {
            if (next < inlineLabels.Count && inlineLabels[next].Offset == index)
            {
                var label = inlineLabels[next++].Label;
                expanded.Append(label);
                for (var i = 0; i < label.Length; i++) positions.Add(index);
            }
            else
            {
                expanded.Append(layoutText[index]);
                positions.Add(index);
            }
        }
        foreach (var offset in Occurrences(expanded.ToString(), query))
            yield return (positions[offset], positions[offset + query.Length - 1] - positions[offset] + 1);
    }

    private static string Fold(string text) => text.Replace('’', '\'').Replace('‘', '\'').Replace('ς', 'σ');
}
