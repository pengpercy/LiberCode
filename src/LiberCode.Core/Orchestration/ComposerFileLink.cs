using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

/// <summary>Lexically serializes a file already selected in the native composer. No file or network access.</summary>
public static partial class ComposerFileLink
{
    public static string Serialize(string path)
    {
        var basename = path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
        var label = new StringBuilder(basename.Length);
        foreach (var character in basename)
            switch (character)
            {
                case '[': label.Append("&#91;"); break;
                case ']': label.Append("&#93;"); break;
                case '\\':
                case '*':
                case '_':
                case '~':
                case '&':
                case '`':
                case '<':
                    label.Append('\\').Append(character);
                    break;
                default: label.Append(character); break;
            }

        var destination = EncodeDestination(path);
        if (NeedsDotSlash(path, destination)) destination = "./" + destination;
        return $"[{label}]({destination})";
    }

    /// <summary>Do not turn a local selection into a different file, scheme, or line-reference token.</summary>
    public static string? SerializeReadableSelection(string path)
    {
        if (path.Length is 0 or > 4096 || path.Any(char.IsControl) || MarkdownFileLinks.IsNetwork(path))
            return null;
        var markdown = Serialize(path);
        if (!TranscriptMarkdown.TryReadInlineLink(markdown, 0, out var link) || link.End != markdown.Length ||
            MarkdownFileLinks.Parse(link.Destination) is not { Line: null } position)
            return null;
        if (position.Path == path || !path.StartsWith("./", StringComparison.Ordinal) && position.Path == "./" + path)
            return markdown;
        return null;
    }

    internal static string ReadEncodedPath(string encoded, string decoded)
    {
        if (!encoded.StartsWith("./", StringComparison.Ordinal) || !decoded.StartsWith("./", StringComparison.Ordinal))
            return decoded;
        var bare = decoded[2..];
        var originalEncoding = EncodeDestination(bare);
        return encoded.AsSpan(2).SequenceEqual(originalEncoding) && NeedsDotSlash(bare, originalEncoding) ? bare : decoded;
    }

    private static bool NeedsDotSlash(string path, string destination) =>
        path.Length > 0 && path[0] is not ('/' or '\\') &&
        !(path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\') &&
        (SchemePrefix().IsMatch(path) || MarkdownFileLinks.Parse(destination) is null);

    private static string EncodeDestination(string path)
    {
        // encodeURI reserves this subset; ()&#? and backslash intentionally
        // remain encoded so they cannot become Markdown or href delimiters.
        var encoded = Uri.EscapeDataString(path);
        foreach (var (hex, character) in new[]
        {
            ("%3B", ";"), ("%2F", "/"), ("%3A", ":"), ("%40", "@"), ("%3D", "="), ("%2B", "+"),
            ("%24", "$"), ("%2C", ","), ("%21", "!"), ("%27", "'"), ("%2A", "*")
        })
            encoded = encoded.Replace(hex, character, StringComparison.Ordinal);
        return encoded;
    }

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*:", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex SchemePrefix();
}
