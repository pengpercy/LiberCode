namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    private const int MaximumWebReferenceSourceCharacters = 120_000;
    private const int MaximumWebReferenceLabelCharacters = 128;
    private const int MaximumWebReferenceDefinitions = 128;

    public sealed record WebReferenceDefinition(string Id, string Destination, int Line, Range Source);

    /// <summary>Bounded declarations and original source positions; does not open or fetch links.</summary>
    public sealed class WebReferenceLinks
    {
        internal static readonly WebReferenceLinks Empty = new([], []);
        private readonly Dictionary<string, string> _byId;
        private readonly HashSet<int> _definitionLines;
        public IReadOnlyList<WebReferenceDefinition> Definitions { get; }

        internal WebReferenceLinks(WebReferenceDefinition[] definitions, HashSet<int> lines)
        {
            Definitions = Array.AsReadOnly(definitions);
            _byId = definitions.ToDictionary(item => item.Id, item => item.Destination, StringComparer.OrdinalIgnoreCase);
            _definitionLines = lines;
        }

        public bool IsDefinitionLine(int line) => _definitionLines.Contains(line);
        internal IEnumerable<int> DefinitionLines => _definitionLines;

        public bool TryReadLink(string text, int start, out InlineLink link)
        {
            link = default;
            if (_byId.Count == 0 || (uint)start >= (uint)text.Length || text[start] != '[' ||
                start > 0 && text[start - 1] is '!' or '[' or ']' || IsEscaped(text, start) ||
                !ReadWebReferenceBracket(text.AsSpan(), start, out var labelEnd) || labelEnd == start + 1)
                return false;

            var label = text.AsSpan(start + 1, labelEnd - start - 1);
            var id = label;
            var end = labelEnd + 1;
            if (end < text.Length)
            {
                if (text[end] is '(' or ':') return false;
                if (text[end] == '[')
                {
                    // An unrecognized explicit reference does not fall back
                    // to the shortcut form of its first bracketed label.
                    if (!ReadWebReferenceBracket(text.AsSpan(), end, out var referenceEnd)) return false;
                    if (referenceEnd > end + 1) id = text.AsSpan(end + 1, referenceEnd - end - 1);
                    end = referenceEnd + 1;
                }
            }
            if (NormalizeWebReferenceId(id) is not { } key || !_byId.TryGetValue(key, out var destination)) return false;
            link = new(label.ToString(), destination, end);
            return true;
        }
    }

    public static WebReferenceLinks ReadWebReferenceLinks(string source, CancellationToken cancellation = default) =>
        ReadReferenceLinks(source, cancellation, passive: false);

    // Exact local Files Markdown preview only. Rooted lexical labels are
    // neither filesystem paths to open nor URL/route authority.
    public static WebReferenceLinks ReadPassiveReferenceLinks(string source, CancellationToken cancellation = default) =>
        ReadReferenceLinks(source, cancellation, passive: true);

    private static WebReferenceLinks ReadReferenceLinks(string source, CancellationToken cancellation, bool passive)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length is 0 or > MaximumWebReferenceSourceCharacters ||
            !source.Contains("]:", StringComparison.Ordinal)) return WebReferenceLinks.Empty;

        var masked = MaskMarkdownFrontmatter(source, cancellation);
        var definitions = new List<WebReferenceDefinition>();
        var lines = new HashSet<int>();
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var passiveDeclarations = 0;
        CodeFence? fence = null;
        var blockStart = true;
        var inDisplayMath = false;
        var inComment = false;
        var inContainer = false;
        for (int start = 0, number = 0; start < masked.Length; number++)
        {
            cancellation.ThrowIfCancellationRequested();
            var breakAt = masked.AsSpan(start).IndexOfAny('\r', '\n');
            var end = breakAt < 0 ? masked.Length : start + breakAt;
            var line = masked.AsSpan(start, end - start);
            var lineRange = new Range(start, end);
            start = end < masked.Length ? AfterFrontmatterBreak(masked, end) : end;
            if (number == 0 && !line.IsEmpty && line[0] == '\uFEFF') line = line[1..];

            if (fence is { } active)
            {
                if (IsClosingFence(line, active)) { fence = null; blockStart = true; }
                continue;
            }
            if (line.Trim(" \t").SequenceEqual("$$"))
            {
                inDisplayMath = !inDisplayMath;
                blockStart = true;
                continue;
            }
            if (inDisplayMath) continue;
            if (ReadFence(line) is { } opening) { fence = opening; blockStart = false; continue; }
            var trimmed = line.Trim(" \t");
            if (inComment || trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                inComment = !trimmed.Contains("-->", StringComparison.Ordinal);
                blockStart = !inComment;
                continue;
            }
            if (trimmed.IsEmpty) { blockStart = true; continue; }
            // This narrow grammar does not interpret raw HTML containers.
            // Don't let text in one define ambient URLs for other blocks or
            // disagree with nested disclosure rendering and find boundaries.
            if (StartsWebReferenceRawHtml(trimmed)) return WebReferenceLinks.Empty;

            var unpadded = line.TrimStart(' ');
            var indent = line.Length - unpadded.Length;
            var startsContainer = unpadded[0] == '>' ||
                (unpadded[0] is '-' or '*' or '+' || char.IsAsciiDigit(unpadded[0])) && ListMarker(line.ToString()) is not null;
            if (blockStart && indent == 0 && !startsContainer)
                inContainer = false;
            else if (indent <= 3 && startsContainer)
                inContainer = true;
            // Only top-level starts: no container continuation or indented
            // code can contribute an ambient URL to another block.
            if (blockStart && !inContainer && indent <= 3 && unpadded[0] == '[')
            {
                if (passive && TryReadWebReferenceDefinitionId(unpadded, out var declared, out _))
                {
                    // A first syntactically recognized but unsupported target
                    // reserves its ID; never make a later safe URL look like
                    // the first definition. Keep unsupported lines literal;
                    // following ambiguous lines remain one ordinary paragraph
                    // until a new block begins.
                    if (++passiveDeclarations > MaximumWebReferenceDefinitions) return WebReferenceLinks.Empty;
                    var first = observed.Add(declared);
                    if (TryReadWebReferenceDefinition(unpadded, out var id, out var destination, passive: true) &&
                        (first || definitions.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
                    {
                        lines.Add(number);
                        if (first) definitions.Add(new(id, destination, number, lineRange));
                        continue;
                    }
                }
                else if (!passive && TryReadWebReferenceDefinition(unpadded, out var webId, out var webDestination))
                {
                    if (lines.Count == MaximumWebReferenceDefinitions) break;
                    lines.Add(number);
                    if (observed.Add(webId)) definitions.Add(new(webId, webDestination, number, lineRange));
                    continue;
                }
            }
            blockStart = !inContainer && indent <= 3 && unpadded[0] == '#' && HeadingLevel(unpadded.ToString()) > 0;
        }
        return definitions.Count == 0 ? WebReferenceLinks.Empty : new(definitions.ToArray(), lines);
    }

    private static bool StartsWebReferenceRawHtml(ReadOnlySpan<char> line)
    {
        if (line.Length < 2 || line[0] != '<') return false;
        var first = line[1] == '/' ? 2 : 1;
        if (first >= line.Length) return false;
        if (line[first] is '!' or '?') return true;
        if (!char.IsAsciiLetter(line[first])) return false;
        var end = first + 1;
        while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '-')) end++;
        // Autolinks such as <https://example.com> continue with a colon.
        return end == line.Length || line[end] is ' ' or '\t' or '>' or '/';
    }

    private static bool TryReadWebReferenceDefinitionId(ReadOnlySpan<char> line, out string id, out int labelEnd)
    {
        id = "";
        if (!ReadWebReferenceBracket(line, 0, out labelEnd) || labelEnd + 1 >= line.Length ||
            line[labelEnd + 1] != ':' || NormalizeWebReferenceId(line[1..labelEnd]) is not { } key)
            return false;
        id = key;
        return true;
    }

    private static bool TryReadWebReferenceDefinition(ReadOnlySpan<char> line, out string id, out string destination,
        bool passive = false)
    {
        id = destination = "";
        if (!TryReadWebReferenceDefinitionId(line, out var key, out var labelEnd)) return false;
        var target = line[(labelEnd + 2)..].Trim(" \t");
        if (target.Length is 0 or > AppLinkClassifier.MaximumUrlLength + 2) return false;
        if (target[0] == '<')
        {
            if (target.Length < 3 || target[^1] != '>') return false;
            target = target[1..^1];
        }
        if (target.IndexOfAny('<', '>') >= 0) return false;
        var url = target.ToString();
        if (!(passive && IsPassiveRootedReference(url)) &&
            (!ChatWebUrls.TryCreate(url, out var uri) || uri.UserInfo.Length != 0)) return false;
        id = key;
        destination = url;
        return true;
    }

    private static bool IsPassiveRootedReference(string value) =>
        value.Length is > 1 and <= 4096 && value[0] == '/' &&
        value[1..].Split('/').All(segment => segment.Length is > 0 and <= 128 &&
            segment is not ("." or "..") && segment.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'));

    private static bool ReadWebReferenceBracket(ReadOnlySpan<char> text, int start, out int end)
    {
        end = start;
        var limit = start + Math.Min(text.Length - start, MaximumWebReferenceLabelCharacters + 2);
        for (var index = start + 1; index < limit; index++)
        {
            var value = text[index];
            if (value == ']') { end = index; return true; }
            if (value is '[' or '\\' or '`' or '<' or '>' || char.IsControl(value) && value != '\t') return false;
        }
        return false;
    }

    private static string? NormalizeWebReferenceId(ReadOnlySpan<char> id)
    {
        id = id.Trim(" \t");
        if (id.IsEmpty) return null;
        Span<char> result = stackalloc char[MaximumWebReferenceLabelCharacters];
        var length = 0;
        var space = false;
        foreach (var value in id)
        {
            if (value is ' ' or '\t') { space = true; continue; }
            if (!char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-' or '.')) return null;
            if (space) result[length++] = ' ';
            result[length++] = value;
            space = false;
        }
        return result[..length].ToString();
    }
}
