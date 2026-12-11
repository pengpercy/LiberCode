using System.Globalization;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public sealed record MarkdownFilePosition(string Path, int? Line = null, int? Column = null, int? EndLine = null)
{
    public string Format() => Line is not { } line ? Path : Column is { } column
        ? FormattableString.Invariant($"{Path}:{line}:{column}")
        : FormattableString.Invariant($"{Path}:{line}");
}

/// <summary>Bounded lexical Markdown classification. No IO, network or permission inference.</summary>
public static partial class MarkdownFileLinks
{
    private const int MaxLength = 4096;
    private static readonly char[] Separators = ['/', '\\'];
    private static readonly HashSet<string> NamedFiles = new(StringComparer.Ordinal)
    {
        "Makefile", "makefile", "GNUmakefile", "Dockerfile", "Containerfile", "Justfile", "justfile", "Rakefile",
        "Gemfile", "Procfile", "Brewfile", "Caddyfile", "Vagrantfile", "Jenkinsfile", "Podfile", "Fastfile",
        "BUILD", "WORKSPACE", "LICENSE", "LICENCE", "COPYING", "NOTICE", "AUTHORS", "CONTRIBUTORS", "CHANGELOG", "README", "CODEOWNERS"
    };
    private static readonly HashSet<string> HostSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "net", "org", "io", "dev", "app", "ai", "co", "edu", "gov", "mil", "info", "biz", "xyz", "me",
        "tv", "gg", "chat", "cloud", "site", "online", "tech", "store", "link"
    };

    private static readonly HashSet<string> CountryHostSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "uk", "de", "fr", "nl", "se", "no", "fi", "dk", "pl", "ch", "at", "be", "es", "it", "pt", "eu",
        "us", "ca", "au", "nz", "jp", "kr", "cn", "br", "ru", "mx", "ie", "cz", "tr", "sg", "hk", "cc"
    };

    public static MarkdownFilePosition? Parse(string href)
    {
        if (href is not { Length: > 0 and <= MaxLength }) return null;
        var input = href.Trim(' ', '\t', '\r', '\n');
        if (input.Length >= 2 && input[0] == '<' && input[^1] == '>') input = input[1..^1];
        if (input.Length == 0 || input[0] == '#' || input.StartsWith("//", StringComparison.Ordinal)) return null;

        var sandbox = input.StartsWith("sandbox:", StringComparison.OrdinalIgnoreCase);
        var fileUrl = input.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
        if (sandbox) input = input[8..];
        var hashIndex = input.IndexOf('#');
        var hash = hashIndex < 0 ? "" : Decode(input[hashIndex..]);
        var authored = hashIndex < 0 ? input : input[..hashIndex];
        var query = authored.IndexOf('?');
        if (query >= 0) authored = authored[..query];
        string path;
        if (fileUrl)
        {
            if (ParseFileUrlHref(input) is not { } file) return null;
            path = Decode(file.Path);
            hash = Decode(file.Hash);
        }
        else path = Decode(authored);

        if (path.Length >= 4 && path[0] == '/' && IsDrivePath(path[1..])) path = path[1..];
        if (!SafePath(path) || sandbox && (IsNetwork(path) || (!path.StartsWith('/') && !IsDrivePath(path)))) return null;
        // A file URI's path is literal when it carries an explicit source anchor.
        // For example, report.txt:12#L5C3 points at line 5 of the file named report.txt:12.
        var position = SplitFilePathPositionCore(path, hash, anchorFirst: fileUrl);
        path = position.Path;
        if (!SafePath(path)) return null;
        if (fileUrl || sandbox || path.StartsWith('/') || IsDrivePath(path) || IsNetwork(path) ||
            path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith("../", StringComparison.Ordinal) ||
            path.StartsWith("~/", StringComparison.Ordinal)) return position;

        if (path.StartsWith('\\')) return null;
        var relative = path.Replace('\\', '/');
        if (!RelativePath().IsMatch(relative) ||
            !relative.Contains('/') && !NamedFiles.Contains(relative) && !Filename().IsMatch(relative))
            return null;
        return position with { Path = relative };
    }

    public static bool HasFileLabel(string label, string href)
    {
        if (label.Length > MaxLength || Parse(href) is not { } target) return false;
        var source = label.Trim();
        var hash = source.LastIndexOf('#');
        var position = hash < 0 ? SplitFilePathPosition(source, "") : SplitFilePathPosition(source[..hash], source[hash..]);
        if (position.Line.HasValue && position.Line != target.Line ||
            position.Column.HasValue && position.Column != target.Column ||
            position.EndLine.HasValue && position.EndLine != target.EndLine) return false;
        var comparison = IsDrivePath(target.Path) || IsNetwork(target.Path) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        static string Normalize(string value) => value.Replace('\\', '/').TrimEnd('/') is var path &&
            path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
        var author = Normalize(position.Path);
        var destination = Normalize(target.Path);
        return author.Length > 0 && (destination.Equals(author, comparison) || destination.EndsWith("/" + author, comparison));
    }

    public static string? ClassifyInlineCode(string code)
    {
        if (code.Length > MaxLength) return null;
        var value = code.Trim();
        if (!SafePath(value) || value.Contains("://", StringComparison.Ordinal)) return null;
        var position = SplitFilePathPosition(value, "");
        var hash = value.LastIndexOf('#');
        if (hash >= 0 && position.Line is null) position = SplitFilePathPosition(value[..hash], value[hash..]);
        var path = position.Path;
        var absolute = path.StartsWith('/') || IsDrivePath(path) || IsNetwork(path) || path.StartsWith("~/", StringComparison.Ordinal);
        var candidate = IsDrivePath(value) || IsNetwork(value) ? value : value.Replace('\\', '/');
        if (!path.Contains('/') && !path.Contains('\\') && position.Line is null) return null;
        if (path.Any(char.IsWhiteSpace))
        {
            if (!absolute || path.Any(character => char.IsWhiteSpace(character) && character != ' ') ||
                path.Split(Separators).Any(part => part is "bin" or "sbin" || part.Split(' ').Any(word => word.StartsWith('-'))) ||
                path[(path.LastIndexOfAny(Separators) + 1)..].Contains(' ') &&
                path.StartsWith('/') && !path.StartsWith("/Users/", StringComparison.Ordinal) && !path.StartsWith("/home/", StringComparison.Ordinal))
                return null;
        }

        var segments = path.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !SafePath(path)) return null;
        var name = segments[^1];
        if (!absolute && !path.StartsWith("./", StringComparison.Ordinal) && !path.StartsWith("../", StringComparison.Ordinal))
        {
            var first = segments[0];
            var suffix = first[(first.LastIndexOf('.') + 1)..];
            if (first.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                first.Contains('.') && (HostSuffixes.Contains(suffix) || NumericHost().IsMatch(first) ||
                    // A line position disambiguates country-suffix file names such as allocator.cc:217.
                    (position.Line is null && !first.StartsWith('.') && CountryHostSuffixes.Contains(suffix))) ||
                VersionSuffix().IsMatch(name))
                return null;
        }
        return RegexExtension().IsMatch(name) || NamedFiles.Contains(name) ? candidate : null;
    }

    /// <summary>Resolves path spelling without touching a filesystem. A same-share UNC string is not authorization to open it.</summary>
    public static string? ResolveTarget(string href, string? workspaceRoot = null, string? markdownDirectory = null)
    {
        if (Parse(href) is not { } position) return null;
        var path = position.Path;
        if (IsNetwork(path))
        {
            if (workspaceRoot is null || !IsNetwork(workspaceRoot) || !TryNetworkCanonical(path, out var target) ||
                !TryNetworkCanonical(workspaceRoot, out var root) ||
                !target.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            return (position with { Path = target }).Format();
        }
        if (IsDrivePath(path) || path.StartsWith('/')) return position.Format(); // retain absolute '..' across symlinks
        var directory = markdownDirectory ?? workspaceRoot;
        if (string.IsNullOrEmpty(directory)) return position.Format();
        if (IsNetwork(directory))
        {
            if (workspaceRoot is null || !TryNetworkCanonical(workspaceRoot, out var root) ||
                !TryNetworkCanonical(directory + "\\" + path, out var target) ||
                !target.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            return (position with { Path = target }).Format();
        }
        var windows = IsDrivePath(directory);
        if (!windows && !directory.StartsWith('/')) return null;
        var resolved = ResolveMarkdownLinkPath(path, directory);
        // The lexical helper can deliberately retain an above-root/UNC-looking
        // relative spelling. Such a fallback is display data, not a resolution.
        var separators = windows ? Separators : ['/'];
        if (IsNetwork(resolved) || resolved.Split(separators).Any(segment => segment is "." or "..") ||
            !(windows ? IsDrivePath(resolved) : resolved.StartsWith('/')))
            return null;
        return (position with { Path = resolved }).Format();
    }

    internal static bool IsNetwork(string path) => path.Length >= 2 && (path[0] is '/' or '\\') && (path[1] is '/' or '\\');
    private static bool IsDrivePath(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\';
    private static bool SafePath(string path) => path.Length > 0 && !path.Any(ch => char.IsControl(ch) || ch is '<' or '>' or '`') &&
        !path.Split(Separators).Any(segment => segment == "…" || segment.Length >= 3 && segment.All(ch => ch == '.'));
    private static string Decode(string text)
    {
        try { return Uri.UnescapeDataString(text); }
        catch (UriFormatException) { return text; }
    }
    public static MarkdownFilePosition SplitFilePathPosition(string path, string hash = "") =>
        SplitFilePathPositionCore(path, hash, anchorFirst: false);

    private static MarkdownFilePosition SplitFilePathPositionCore(string path, string hash, bool anchorFirst)
    {
        if (path.Length > MaxLength || hash.Length > MaxLength) return new(path);
        static int? EndAfter(int line, int? end) => end > line ? end : null;
        MarkdownFilePosition? ReadAnchor()
        {
            var anchor = LineAnchor().Match(hash);
            return anchor.Success && Positive(anchor.Groups["line"].Value) is { } line
                ? new(path, line, Positive(anchor.Groups["column"].Value), EndAfter(line, Positive(anchor.Groups["end"].Value)))
                : null;
        }
        if (anchorFirst && ReadAnchor() is { } explicitPosition) return explicitPosition;
        var suffix = LineSuffix().Match(path);
        if (suffix.Success && Positive(suffix.Groups["line"].Value) is { } line)
            return new(path[..suffix.Index], line, Positive(suffix.Groups["column"].Value), EndAfter(line, Positive(suffix.Groups["end"].Value)));
        return (anchorFirst ? null : ReadAnchor()) ?? new(path);
    }
    private static int? Positive(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    private static bool TryNetworkCanonical(string path, out string canonical)
    {
        canonical = "";
        if (!IsNetwork(path) || path.Length > MaxLength || !SafePath(path)) return false;
        var raw = path[2..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (raw.Length < 2 || !HostName().IsMatch(raw[0]) || raw[1] is "." or ".." || raw[1].Contains(':')) return false;
        var segments = Collapse(path[2..], protectedSegments: 2);
        if (segments is null) return false;
        canonical = @"\\" + string.Join('\\', segments);
        return true;
    }
    private static List<string>? Collapse(string path, int protectedSegments)
    {
        var segments = new List<string>();
        foreach (var segment in path.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count <= protectedSegments) return null;
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        return segments;
    }

    [GeneratedRegex(@"^(?:[\p{L}\p{M}\p{N}._$+@()\[\]-]+(?: +[\p{L}\p{M}\p{N}._$+@()\[\]-]+)*\/)*(?:[\p{L}\p{M}\p{N}._$+@()\[\]-]+(?: +[\p{L}\p{M}\p{N}._$+@()\[\]-]+)*)?$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex RelativePath();
    [GeneratedRegex(@"^[\p{L}\p{M}\p{N}._$+()\[\] -]+\.[\p{L}\p{M}\p{N}_-]+$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex Filename();
    [GeneratedRegex(@"\.[A-Za-z0-9_-]+$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex RegexExtension();
    [GeneratedRegex(@"\d\.\d[^.]*$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex VersionSuffix();
    [GeneratedRegex(@"^\d+(?:\.\d+)+$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex NumericHost();
    [GeneratedRegex(@"^[A-Za-z0-9.-]+$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex HostName();
    [GeneratedRegex(@":(?<line>[0-9]+)(?::(?<column>[0-9]+)|-(?<end>[0-9]+))?$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex LineSuffix();
    [GeneratedRegex(@"^#L(?<line>[0-9]+)(?:C(?<column>[0-9]+)|-L?(?<end>[0-9]+))?$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LineAnchor();
}
