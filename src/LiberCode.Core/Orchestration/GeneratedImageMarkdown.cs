using System.Net;
using System.Text;
using System.Security.Cryptography;

namespace LiberCode.Core.Orchestration;

/// <summary>Markdown image identity and formatting only. Never opens a path or resolves a URL.</summary>
public static class GeneratedImageMarkdown
{
    public readonly record struct Match(int Start, int End, string Alt, int SavedIndex);
    public sealed record Plan(IReadOnlyList<Match> Matches, IReadOnlyList<int> Missing);
    private const int MaximumText = 512 * 1024;
    private const int MaximumToken = 8192;

    /// <summary>Indexes refer to the caller's array; path comparison never grants access to an image.</summary>
    public static Plan PlanEmbeds(string markdown, IReadOnlyList<string> savedPaths) =>
        PlanEmbedIdentities(markdown, savedPaths.Select(PathIdentity).ToArray());

    public static string? PathIdentity(string path) => ComparisonKey(path) is { } key ? Identity(key) : null;

    public static Plan PlanEmbedIdentities(string markdown, IReadOnlyList<string?> identities, bool nativeInlineFormatting = false)
    {
        var candidates = new Dictionary<string, int>(StringComparer.Ordinal);
        var unique = new List<int>();
        for (var i = 0; i < identities.Count; i++)
            if (identities[i] is { } key && candidates.TryAdd(key, i))
                unique.Add(i);
        if (candidates.Count == 0 || markdown.Length > MaximumText) return new([], unique);

        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var content = new List<(int Offset, string Text)>();
        foreach (var line in ReadLines(markdown))
        {
            if (TryDefinition(line.Text, out var reference, out var destination))
                definitions.TryAdd(reference, destination);
            else
                content.Add(line);
        }

        var shown = new HashSet<int>();
        var matches = new List<Match>();
        foreach (var (offset, text) in content)
        {
            for (var cursor = 0; cursor < text.Length;)
            {
                if (TranscriptMarkdown.TryReadInlineCode(text, cursor, out _, out var codeEnd))
                { cursor = codeEnd; continue; }
                // The native renderer's bold and strike spans are plain inlines,
                // not nested Markdown. Keep a verified card available in those cases.
                if (nativeInlineFormatting && text.AsSpan(cursor).StartsWith("**", StringComparison.Ordinal) &&
                    text.IndexOf("**", cursor + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > cursor + 2)
                { cursor = boldEnd + 2; continue; }
                if (nativeInlineFormatting && TranscriptMarkdown.TryReadStrike(text, cursor, out _, out var strikeEnd))
                { cursor = strikeEnd; continue; }
                if (text[cursor] != '!' || cursor + 1 >= text.Length || text[cursor + 1] != '[' || Escaped(text, cursor) ||
                    !TryLabel(text, cursor + 1, out var alt, out var end))
                { cursor++; continue; }
                var target = "";
                var after = end;
                if (end < text.Length && text[end] == '(' &&
                    TryDestination(text, end + 1, inline: true, out var inline, out var inlineEnd))
                { target = inline; after = inlineEnd; }
                else if (end < text.Length && text[end] == '[' && TryLabel(text, end, out var id, out var refEnd) &&
                    definitions.TryGetValue(ReferenceKey(id.Length == 0 ? alt : id), out var resolved))
                { target = resolved; after = refEnd; }
                else if (definitions.TryGetValue(ReferenceKey(alt), out var shortcut))
                    target = shortcut;

                if (target.Length > 0 && DestinationKey(target) is { } key && candidates.TryGetValue(Identity(key), out var index))
                {
                    shown.Add(index);
                    matches.Add(new(offset + cursor, offset + after, alt, index));
                }
                cursor = Math.Max(cursor + 1, after);
            }
        }
        return new(matches, unique.Where(index => !shown.Contains(index)).ToArray());
    }

    /// <summary>When a portable transcript needs embeds, leave raw reply content unchanged and append only missing items.</summary>
    public static string AppendEmbeds(string markdown, IReadOnlyList<string> savedPaths)
    {
        var plan = PlanEmbeds(markdown, savedPaths);
        if (plan.Missing.Count == 0) return markdown;
        var result = new StringBuilder(markdown);
        foreach (var index in plan.Missing)
        {
            if (result.Length > 0) result.Append("\n\n");
            result.Append("![](<").Append(FormatDestination(savedPaths[index])).Append(">)");
        }
        return result.ToString();
    }

    private static string FormatDestination(string path)
    {
        if (WindowsDrive(path)) path = path.Replace('\\', '/');
        else if (IsUnc(path)) path = "file:" + path.Replace('\\', '/');
        var result = new StringBuilder(path.Length);
        foreach (var character in path)
        {
            if (character is '%' or '?' or '#' or '&' or '\\' or '\r' or '\n')
                result.Append('%').Append(((int)character).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            else
            {
                if (character is '<' or '>') result.Append('\\');
                result.Append(character);
            }
        }
        return result.ToString();
    }

    private static string? DestinationKey(string token)
    {
        var raw = WebUtility.HtmlDecode(token.Replace("\\<", "<", StringComparison.Ordinal)
            .Replace("\\>", ">", StringComparison.Ordinal));
        if (raw.IndexOfAny(['?', '#']) is var stop && stop >= 0) raw = raw[..stop];
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var tail = raw[7..];
            raw = tail.StartsWith('/') ? tail : "//" + tail;
        }
        else if (raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        try { raw = Uri.UnescapeDataString(raw); }
        catch (UriFormatException) { return null; }
        if (raw.StartsWith('/') && WindowsDrive(raw[1..])) raw = raw[1..];
        return ComparisonKey(raw);
    }

    private static string? ComparisonKey(string value)
    {
        if (value.IndexOf('\0') >= 0) return null;
        if (WindowsDrive(value) || IsUnc(value))
            return "windows:" + value.Replace('\\', '/').ToUpperInvariant();
        return value.StartsWith('/') ? "posix:" + value : null;
    }

    private static string Identity(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool WindowsDrive(string value) =>
        value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\';

    private static bool IsUnc(string value) =>
        value.Length > 2 && (value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal));

    private static string ReferenceKey(string label)
    {
        var result = new StringBuilder(label.Length);
        var whitespace = false;
        for (var i = 0; i < label.Length; i++)
        {
            var value = label[i];
            if (value == '\\' && i + 1 < label.Length && char.IsAscii(label[i + 1]) && !char.IsAsciiLetterOrDigit(label[i + 1]) && !char.IsControl(label[i + 1]) && label[i + 1] != ' ') value = label[++i];
            if (char.IsWhiteSpace(value)) { whitespace = result.Length > 0; continue; }
            if (whitespace) { result.Append(' '); whitespace = false; }
            result.Append(value);
        }
        return result.ToString();
    }

    private static bool TryDefinition(string line, out string label, out string target)
    {
        label = target = "";
        var at = 0;
        while (at < line.Length && line[at] == ' ') at++;
        if (at > 3 || !TryLabel(line, at, out var raw, out var end) || raw.StartsWith('^') ||
            end >= line.Length || line[end] != ':' || !TryDestination(line, end + 1, inline: false, out var found, out _))
            return false;
        label = ReferenceKey(raw);
        target = found;
        return label.Length > 0;
    }

    private static bool TryLabel(string text, int start, out string label, out int end)
    {
        label = "";
        end = start;
        if (start >= text.Length || text[start] != '[') return false;
        var depth = 0;
        for (var i = start + 1; i < Math.Min(text.Length, start + MaximumToken); i++)
        {
            var value = text[i];
            if (value == '\\' && i + 1 < text.Length) { i++; continue; }
            if (value == '[' && ++depth > 64) return false;
            if (value != ']' || --depth >= 0) continue;
            label = text[(start + 1)..i];
            end = i + 1;
            return true;
        }
        return false;
    }

    private static bool TryDestination(string text, int start, bool inline, out string destination, out int end)
    {
        destination = "";
        end = start;
        var cursor = start;
        var limit = Math.Min(text.Length, start + MaximumToken);
        while (cursor < limit && text[cursor] is ' ' or '\t') cursor++;
        if (cursor == limit) return false;
        var angled = text[cursor] == '<';
        if (angled) cursor++;
        var begin = cursor;
        var depth = 0;
        for (; cursor < limit; cursor++)
        {
            var value = text[cursor];
            if (value == '\\' && cursor + 1 < limit && text[cursor + 1] is '<' or '>' or '(' or ')')
            { cursor++; continue; }
            if (angled)
            {
                if (value == '>') break;
                if (value == '<') return false;
            }
            else
            {
                if (value is ' ' or '\t') break;
                if (value == '(' && ++depth > 64) return false;
                if (value == ')' && --depth < 0) break;
            }
        }
        if (cursor == begin || depth > 0 || angled && cursor == limit) return false;
        var raw = text[begin..cursor];
        if (angled) cursor++;
        while (cursor < limit && text[cursor] is ' ' or '\t') cursor++;
        if (inline && (cursor >= limit || text[cursor++] != ')')) return false;
        destination = raw;
        end = cursor;
        return true;
    }

    private static IEnumerable<(int Offset, string Text)> ReadLines(string markdown)
    {
        char fence = '\0';
        var fenceLength = 0;
        for (var start = 0; start < markdown.Length;)
        {
            var boundary = markdown.IndexOfAny(['\n', '\r'], start);
            if (boundary < 0) boundary = markdown.Length;
            var line = markdown[start..boundary];
            var trim = line.TrimStart(' ');
            var indent = line.Length - trim.Length;
            if (indent <= 3 && trim.Length >= 3 && trim[0] is '`' or '~')
            {
                var count = 1;
                while (count < trim.Length && trim[count] == trim[0]) count++;
                if (count >= 3 && fence == '\0') { fence = trim[0]; fenceLength = count; }
                else if (count >= fenceLength && trim[0] == fence && trim[count..].Trim().Length == 0) fence = '\0';
                else if (fence == '\0') yield return (start, line);
            }
            else if (fence == '\0' && indent < 4 && !line.StartsWith('\t'))
                yield return (start, line);
            start = boundary;
            if (start < markdown.Length && markdown[start++] == '\r' && start < markdown.Length && markdown[start] == '\n') start++;
        }
    }

    private static bool Escaped(string text, int start)
    {
        var count = 0;
        while (start > 0 && text[--start] == '\\') count++;
        return count % 2 != 0;
    }
}
