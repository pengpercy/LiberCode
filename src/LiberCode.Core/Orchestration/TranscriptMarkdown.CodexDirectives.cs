using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    private const string FollowUpPrefix = ":codex-followup[";
    private const string ArtifactPrefix = "::artifact-template{";

    public readonly record struct CodexArtifactCard(string Kind, string DisplayName, string SkillName, int SourceOffset, int End)
    {
        public string CopyLabel => $"{DisplayName} ({Kind switch
        {
            "google-docs" => "Google Doc", "google-slides" => "Google Slides", "google-sheets" => "Google Sheet",
            _ => char.ToUpperInvariant(Kind[0]) + Kind[1..],
        }} template)";
    }

    public static bool TryReadCodexFollowUp(string text, int start, out string label, out int end)
    {
        label = "";
        end = start;
        if ((uint)start >= (uint)text.Length || start > 0 && text[start - 1] == ':' || IsEscaped(text, start) ||
            !text.AsSpan(start).StartsWith(FollowUpPrefix, StringComparison.Ordinal)) return false;
        var labelAt = start + FollowUpPrefix.Length;
        var remaining = text.AsSpan(labelAt, Math.Min(513, text.Length - labelAt));
        var offset = remaining.IndexOf(']');
        if (offset <= 0 || remaining[..offset].IndexOfAny('[', '<', '>') >= 0) return false;
        var attributes = labelAt + offset + 1;
        if (!TryReadPresentationAttributes(text, attributes, out var values, out end) ||
            !values.TryGetValue("prompt", out var prompt) || string.IsNullOrWhiteSpace(prompt)) return false;
        label = remaining[..offset].ToString();
        return !string.IsNullOrWhiteSpace(label) && !label.Any(char.IsControl);
    }

    /// <summary>The visible runs of an already recognized native follow-up label.</summary>
    public static IEnumerable<(string Text, bool Bold)> CodexFollowUpLabelRuns(string label)
    {
        for (var labelAt = 0; labelAt < label.Length;)
        {
            var bold = label.IndexOf("**", labelAt, StringComparison.Ordinal);
            var close = bold < 0 ? -1 : label.IndexOf("**", bold + 2, StringComparison.Ordinal);
            if (close <= bold + 2)
            {
                yield return (label[labelAt..], false);
                yield break;
            }
            if (bold > labelAt) yield return (label[labelAt..bold], false);
            yield return (label[(bold + 2)..close], true);
            labelAt = close + 2;
        }
    }

    public static bool TryReadCodexArtifactCard(string text, int lineStart, out CodexArtifactCard card)
    {
        card = default;
        if ((uint)lineStart >= (uint)text.Length) return false;
        var start = lineStart;
        while (start < text.Length && text[start] == ' ' && start - lineStart < 4) start++;
        if (start - lineStart > 3 || !text.AsSpan(start).StartsWith(ArtifactPrefix, StringComparison.Ordinal) ||
            !TryReadPresentationAttributes(text, start + ArtifactPrefix.Length - 1, out var attributes, out var end))
            return false;
        for (var i = end; i < text.Length && text[i] is not ('\n' or '\r'); i++)
            if (text[i] is not (' ' or '\t')) return false;
        if (!attributes.TryGetValue("artifact_kind", out var kind) ||
            kind is not ("document" or "presentation" or "spreadsheet" or "site" or "google-docs" or "google-slides" or
                "google-sheets" or "image" or "email" or "slack") ||
            !attributes.TryGetValue("display_name", out var displayName) || displayName.Trim() is not { Length: > 0 and <= 256 } trimmed ||
            !attributes.TryGetValue("skill_name", out var skill) || !skill.StartsWith("artifact-template-", StringComparison.Ordinal) ||
            skill.Length > 128 || !skill.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !attributes.TryGetValue("skill_directory", out var directory) || MarkdownFileLinks.IsNetwork(directory) ||
            !(directory.StartsWith('/') || directory.Length >= 3 && char.IsAsciiLetter(directory[0]) && directory[1] == ':' &&
                directory[2] is '/' or '\\') ||
            attributes.TryGetValue("gallery_kind", out var gallery) && gallery is not ("imagegen" or "product-design"))
            return false;
        // The declared directory is syntax only. Never retain it in a view or a copy.
        card = new(kind, trimmed, skill, start, end);
        return true;
    }

    public static string RenderCodexInlineDirectivesAsMarkdown(string markdown) => TransformCodexDirectives(markdown, copy: false);

    public static string RenderCodexDirectivesForCopy(string markdown) => TransformCodexDirectives(markdown, copy: true);

    private static string TransformCodexDirectives(string markdown, bool copy)
    {
        if (!markdown.Contains(CodexCitationPrefix, StringComparison.Ordinal) &&
            !markdown.Contains(FollowUpPrefix, StringComparison.Ordinal) &&
            (!copy || !markdown.Contains(ArtifactPrefix, StringComparison.Ordinal))) return markdown;

        MaskMarkdownFrontmatter(markdown, out var frontmatterEnd);
        var rendered = new StringBuilder(markdown.Length);
        var start = 0;
        CodeFence? fence = null;
        while (start < markdown.Length)
        {
            var breakAt = markdown.AsSpan(start).IndexOfAny('\r', '\n');
            var end = breakAt < 0 ? markdown.Length : start + breakAt;
            var next = end == markdown.Length ? end : AfterFrontmatterBreak(markdown, end);
            var line = markdown[start..end];
            if (start < frontmatterEnd) rendered.Append(line);
            else if (fence is { } current)
            {
                rendered.Append(line);
                if (IsClosingFence(line, current)) fence = null;
            }
            else if (ReadFence(line) is { } opening)
            {
                fence = opening;
                rendered.Append(line);
            }
            else if (line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t')) rendered.Append(line);
            else if (copy && TryReadCodexArtifactCard(line, 0, out var card))
            {
                rendered.Append(line.AsSpan(0, card.SourceOffset));
                AppendProjectedLabel(rendered, EscapeCodexCopyLabel(card.CopyLabel), blockStart: true);
                rendered.Append(line.AsSpan(card.End));
            }
            else for (var i = 0; i < line.Length;)
            {
                if (TryReadInlineCode(line, i, out _, out var literalEnd))
                {
                    rendered.Append(line.AsSpan(i, literalEnd - i));
                    i = literalEnd;
                }
                else if (TryReadInlineLink(line, i, out var authoredLink))
                {
                    rendered.Append(line.AsSpan(i, authoredLink.End - i));
                    i = authoredLink.End;
                }
                else if (ChatWebUrls.EndOfInertTag(line, i) is var tagEnd && tagEnd > i)
                {
                    rendered.Append(line.AsSpan(i, tagEnd - i));
                    i = tagEnd;
                }
                else if (line[i] == ':' && TryReadCodexFileCitation(line, i, out var citation))
                {
                    var label = EscapeCodexCopyLabel(citation.Label);
                    if (citation.LocalDestination is { } safe)
                        rendered.Append('[').Append(label).Append("](<").Append(safe.Replace("\\", "%5C", StringComparison.Ordinal)
                            .Replace("&", "%26", StringComparison.Ordinal).Replace("<", "%3C", StringComparison.Ordinal)
                            .Replace(">", "%3E", StringComparison.Ordinal).Replace("|", "%7C", StringComparison.Ordinal)).Append(">)");
                    else rendered.Append(label);
                    i = citation.End;
                }
                else if (line[i] == ':' && TryReadCodexFollowUp(line, i, out var label, out var labelEnd))
                {
                    var blockStart = i <= 3 && line.AsSpan(0, i).Trim().IsEmpty;
                    if (copy) AppendProjectedLabel(rendered, label, blockStart);
                    else
                    {
                        if (blockStart && HeadingLevel(label) > 0) rendered.Append('\\');
                        rendered.Append(label);
                    }
                    i = labelEnd;
                }
                else rendered.Append(line[i++]);
            }
            rendered.Append(markdown.AsSpan(end, next - end));
            start = next;
        }
        return rendered.ToString();
    }

    private static void AppendProjectedLabel(StringBuilder target, string label, bool blockStart)
    {
        // Only the generated label needs protection; genuine source blocks
        // and Markdown emphasis inside an inline label retain their spelling.
        var marker = -1;
        if (blockStart)
        {
            var visible = label.TrimStart(' ');
            var indent = label.Length - visible.Length;
            if (indent <= 3 && HeadingLevel(visible) > 0) marker = indent;
            else if (indent <= 3 && ListMarker(visible) is { Indent: 0 } list)
                marker = list.Number is null ? indent : indent + visible.TakeWhile(char.IsAsciiDigit).Count();
        }
        if (marker < 0) target.Append(label);
        else target.Append(label.AsSpan(0, marker)).Append('\\').Append(label.AsSpan(marker));
    }

    private static string EscapeCodexCopyLabel(string label)
    {
        var escaped = new StringBuilder(label.Length);
        foreach (var c in label)
        {
            if ("\\[]*_\x60~<&|$^".Contains(c)) escaped.Append('\\');
            escaped.Append(c);
        }
        return escaped.ToString();
    }

    private static bool TryReadPresentationAttributes(string text, int start, out Dictionary<string, string> values, out int end)
    {
        values = new(StringComparer.Ordinal);
        end = start;
        if ((uint)start >= (uint)text.Length || text[start] != '{') return false;
        var limit = start + Math.Min(text.Length - start, 8192);
        var cursor = start + 1;
        while (cursor < limit)
        {
            while (cursor < limit && text[cursor] is ' ' or '\t') cursor++;
            if (cursor == limit) return false;
            if (text[cursor] == '}') { end = cursor + 1; return true; }
            var keyAt = cursor;
            while (cursor < limit && (char.IsAsciiLetterOrDigit(text[cursor]) || text[cursor] is '_' or '-')) cursor++;
            if (cursor == keyAt || cursor >= limit || values.Count == 24) return false;
            var key = text[keyAt..cursor];
            while (cursor < limit && text[cursor] is ' ' or '\t') cursor++;
            if (cursor >= limit || text[cursor++] != '=') return false;
            while (cursor < limit && text[cursor] is ' ' or '\t') cursor++;
            if (cursor >= limit || text[cursor] is not ('"' or '\'')) return false;
            var quote = text[cursor++];
            var value = new StringBuilder();
            while (cursor < limit && text[cursor] != quote)
            {
                var ch = text[cursor++];
                if (char.IsControl(ch) || value.Length == 4096) return false;
                if (ch == '\\' && cursor < limit && text[cursor] == quote) ch = text[cursor++];
                value.Append(ch);
            }
            if (cursor >= limit || !values.TryAdd(key, value.ToString())) return false;
            cursor++;
            if (cursor < limit && text[cursor] is not (' ' or '\t' or '}')) return false;
        }
        return false;
    }
}
