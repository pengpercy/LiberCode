using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public static partial class MarkdownFileLinks
{
    public readonly record struct FileUrlDestination(string Path, string Hash);
    public readonly record struct LabelPart(int Start, int End);

    /// <summary>Returns encoded path and fragment; even a recognized authority grants no access.</summary>
    public static FileUrlDestination? ParseFileUrlHref(string href, string? localHostname = null)
    {
        if (href is not { Length: > 0 and <= MaxLength }) return null;
        var input = href.Trim();
        if (!input.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var hashAt = input.IndexOf('#');
        var hash = hashAt < 0 ? "" : input[hashAt..];
        var pathAndAuthority = hashAt < 0 ? input[7..] : input[7..hashAt];
        if (pathAndAuthority.IndexOf('?') is var queryAt && queryAt >= 0)
            pathAndAuthority = pathAndAuthority[..queryAt];
        var slash = pathAndAuthority.IndexOf('/');
        if (slash < 0) return null;
        var authority = pathAndAuthority[..slash];
        if (authority.Length > 0 && !HostName().IsMatch(authority)) return null;
        var path = pathAndAuthority[slash..];
        if (authority.Length != 0 && !authority.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !(localHostname is not null && HostName().IsMatch(localHostname) &&
              authority.Equals(localHostname, StringComparison.OrdinalIgnoreCase)))
            path = @"\\" + authority.ToLowerInvariant() + path.Replace('/', '\\');
        if (path.Length >= 4 && path[0] == '/' && IsDrivePath(path[1..])) path = path[1..];
        return new(path, hash);
    }

    /// <summary>Collapse only a Markdown-relative target within its textually supplied root.</summary>
    public static string ResolveMarkdownLinkPath(string path, string baseDirectory)
    {
        if (path.Length > MaxLength || baseDirectory.Length > MaxLength || IsHostSpelling(path)) return path;
        var windows = IsDrivePath(baseDirectory) || IsNetwork(baseDirectory);
        var separator = windows ? '\\' : '/';
        var joined = JoinLexically(baseDirectory, RemoveDotSlash(path), separator);
        var root = LexicalRoot().Match(baseDirectory);
        if (!root.Success) return joined;

        var delimiters = windows ? Separators : ['/'];
        var target = path.Split(delimiters);
        if (!target.Any(segment => segment is "." or "..")) return joined;
        var segments = baseDirectory[root.Length..].Split(delimiters)
            .Where(segment => segment is not ("" or ".")).ToList();
        foreach (var segment in target)
        {
            if (segment is "." or "") continue;
            if (segment != "..") { segments.Add(segment); continue; }
            if (segments.Count == 0 || segments[^1] == "..") return joined;
            segments.RemoveAt(segments.Count - 1);
        }
        var trailing = segments.Count > 0 && target[^1].Length == 0 ? separator.ToString() : "";
        var resolved = root.Value.TrimEnd(Separators) + separator + string.Join(separator, segments) + trailing;
        // Never turn a POSIX literal backslash spelling into a network path.
        return IsNetwork(resolved) == IsNetwork(baseDirectory) ? resolved : joined;
    }

    /// <summary>Terminal link spelling only: preserve "..", absolute paths and unresolved home prefixes.</summary>
    public static string ResolvePathLinkTarget(string rawPath, string cwd)
    {
        if (rawPath.Length > MaxLength || cwd.Length > MaxLength) return rawPath;
        var position = SplitFilePathPosition(rawPath);
        var path = position.Path;
        var windows = IsDrivePath(cwd) || IsNetwork(cwd);
        if (path.StartsWith("~/", StringComparison.Ordinal) || windows && path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = PosixHome().Match(cwd);
            if (!home.Success) home = WindowsHome().Match(cwd);
            if (home.Success)
                path = JoinLexically(home.Value, path[2..], IsDrivePath(home.Value) ? '\\' : '/');
        }
        else if (!IsHostSpelling(path)) path = JoinLexically(cwd, RemoveDotSlash(path), windows ? '\\' : '/');
        return (position with { Path = path }).Format();
    }

    public static IReadOnlyDictionary<string, string> BuildFileLinkParentSuffixByPath(IEnumerable<string> paths)
    {
        var groups = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (path.Length is 0 or > MaxLength) continue;
            var key = FileLinkPathKey(path);
            var name = NormalizeDisplay(FileLinkBasename(key));
            if (name.Length == 0) continue;
            if (!groups.TryGetValue(name, out var group)) groups[name] = group = new(StringComparer.Ordinal);
            group.Add(key);
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pathsWithSameName in groups.Values)
        {
            if (pathsWithSameName.Count < 2) continue;
            var parents = pathsWithSameName.ToDictionary(path => path, path =>
                NormalizeDisplay(path).Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).ToArray(), StringComparer.Ordinal);
            var root = new FolderNode();
            foreach (var folders in parents.Values)
            {
                var node = root;
                for (var at = folders.Length - 1; at >= 0; at--)
                {
                    if (!node.Children.TryGetValue(folders[at], out var child))
                        node.Children[folders[at]] = child = new FolderNode();
                    node = child;
                    node.Count++;
                }
            }
            foreach (var (path, folders) in parents)
            {
                if (folders.Length == 0) continue;
                var node = root;
                var depth = 1;
                for (; depth < folders.Length; depth++)
                {
                    node = node.Children[folders[^depth]];
                    if (node.Count == 1) break;
                }
                result[path] = ParentSuffix(folders, Math.Clamp(depth, Math.Min(folders.Length, 2), folders.Length));
            }
        }
        return result;
    }

    public static string FileLinkLabel(MarkdownFilePosition position, IReadOnlyDictionary<string, string>? parentSuffixByPath = null)
    {
        var filename = FileLinkBasename(position.Path);
        var folder = parentSuffixByPath?.GetValueOrDefault(FileLinkPathKey(position.Path));
        string? line = position.Line is not { } number ? null : position.EndLine is { } end
            ? FormattableString.Invariant($"L{number}–{end}") : position.Column is { } column
            ? FormattableString.Invariant($"L{number}:C{column}") : FormattableString.Invariant($"L{number}");
        return NormalizeDisplay(string.Join(" · ", new[] { filename, folder, line }.Where(value => !string.IsNullOrEmpty(value))));
    }

    public static IReadOnlyList<LabelPart> FileLinkLabelParts(string label)
    {
        var lines = LabelLines().Match(label);
        var headLength = lines.Success ? lines.Index : label.Length;
        var folder = label.AsSpan(0, headLength).IndexOf(" · ", StringComparison.Ordinal);
        var parts = new List<LabelPart> { new(0, folder < 0 ? headLength : folder) };
        if (lines.Success)
            foreach (var group in new[] { lines.Groups[1], lines.Groups[2] })
                if (group.Success) parts.Add(new(group.Index, group.Index + group.Length));
        return parts;
    }

    private static bool IsHostSpelling(string path) => path.StartsWith('/') || IsDrivePath(path) || IsNetwork(path) ||
        path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal);

    private static string RemoveDotSlash(string value)
    {
        var start = 0;
        while (value.AsSpan(start).StartsWith("./", StringComparison.Ordinal)) start += 2;
        return value[start..];
    }

    private static string JoinLexically(string parent, string child, char separator) => separator == '\\'
        ? parent.TrimEnd(Separators) + "\\" + child.Replace('/', '\\')
        : parent.TrimEnd('/') + "/" + child.TrimStart('/');

    private sealed class FolderNode
    {
        public readonly Dictionary<string, FolderNode> Children = new(StringComparer.Ordinal);
        public int Count;
    }

    private static string ParentSuffix(string[] folders, int depth) => string.Join("/", folders, folders.Length - depth, depth);
    private static string FileLinkPathKey(string path) => IsPosixDisplayPath(path) ? path : path.Replace('\\', '/');
    private static bool IsPosixDisplayPath(string path) => path.StartsWith('/') && !IsNetwork(path) && !IsDrivePath(path[1..]);
    private static string FileLinkBasename(string path)
    {
        var posix = IsPosixDisplayPath(path);
        var end = posix ? path.TrimEnd('/') : path.TrimEnd(Separators);
        var at = posix ? end.LastIndexOf('/') : end.LastIndexOfAny(Separators);
        return end.Length == 0 ? path : end[(at + 1)..];
    }
    private static string NormalizeDisplay(string text)
    {
        try { return text.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return text; }
    }

    [GeneratedRegex(@"^(?:[\\/]{2}[^\\/]+[\\/]+[^\\/]+(?:[\\/]+|$)|[A-Za-z]:[\\/]+|/)", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex LexicalRoot();
    [GeneratedRegex(@"^(?:/(?:Users|home)/[^/]+|/root(?:$|/))", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex PosixHome();
    [GeneratedRegex(@"^[A-Za-z]:[\\/]Users[\\/][^\\/]+", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsHome();
    [GeneratedRegex(@" · L([0-9]+)(?:–([0-9]+)|:C[0-9]+)?$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex LabelLines();
}
