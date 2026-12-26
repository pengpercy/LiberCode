using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>
/// Only root-declared submodule paths affect automatic discovery. Parse the
/// fixed local metadata as text; never resolve URLs, includes or run Git.
/// </summary>
internal static class ProjectGitmodules
{
    private const int MaximumSections = 1024;

    internal static IReadOnlySet<string> ReadExcludedPaths(string root)
    {
        if (!OperatingSystem.IsLinux()) return new HashSet<string>(StringComparer.Ordinal);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var (status, bytes) = ProjectContentSearch.ReadProjectGitmodulesAsync(root, timeout.Token)
                .GetAwaiter().GetResult();
            if (status != ProjectContentSearch.ProjectConfigStatus.Read || bytes is null)
                return new HashSet<string>(StringComparer.Ordinal);
            var text = new UTF8Encoding(false, true).GetString(bytes);
            return ParsePaths(text.StartsWith('\uFEFF') ? text[1..] : text);
        }
        catch (Exception error) when (error is DecoderFallbackException or OperationCanceledException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private static IReadOnlySet<string> ParsePaths(string text)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = text.Split('\n');
        string? section = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var rest = lines[index].TrimEnd('\r').TrimStart();
            // Git permits a key (or another header) on the same line.
            while (rest.StartsWith('['))
            {
                if (!TryReadSection(rest, out var contents, out var consumed))
                {
                    section = null;
                    rest = "";
                    break;
                }
                section = ReadSubmoduleName(contents);
                rest = rest[consumed..].TrimStart();
            }
            if (rest.Length == 0 || !char.IsAsciiLetter(rest[0])) continue;
            var keyEnd = 1;
            while (keyEnd < rest.Length && (char.IsAsciiLetterOrDigit(rest[keyEnd]) || rest[keyEnd] == '-'))
                keyEnd++;
            var valueStart = keyEnd;
            while (valueStart < rest.Length && char.IsWhiteSpace(rest[valueStart])) valueStart++;
            if (valueStart >= rest.Length || rest[valueStart] != '=') continue;

            // Consume continued values even for non-path keys, outside
            // submodule sections too: a continued URL cannot become a
            // separate synthetic path on the next line.
            var value = ReadValue(lines, ref index, rest[(valueStart + 1)..]);
            if (section is null || !rest.AsSpan(0, keyEnd).Equals("path", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!paths.ContainsKey(section) && paths.Count == MaximumSections)
                return new HashSet<string>(StringComparer.Ordinal);
            // Last value for the same section wins, including a later empty
            // or malformed value; never retain an earlier stale exclusion.
            paths[section] = value?.TrimEnd('/') ?? "";
        }
        return paths.Values.Where(IsOrdinaryRelativePath).ToHashSet(StringComparer.Ordinal);
    }

    private static bool TryReadSection(string rest, out string section, out int consumed)
    {
        section = "";
        consumed = 0;
        var quoted = false;
        for (var i = 1; i < rest.Length; i++)
        {
            var c = rest[i];
            if (quoted && c == '\\')
            {
                if (++i >= rest.Length) return false;
            }
            else if (c == '"') quoted = !quoted;
            else if (c == ']' && !quoted)
            {
                section = rest[1..i];
                consumed = i + 1;
                return true;
            }
        }
        return false;
    }

    private static string? ReadSubmoduleName(string section)
    {
        const string prefix = "submodule";
        if (!section.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = section[prefix.Length..];
        string? dotted = null;
        if (rest.StartsWith('.'))
        {
            var length = 1;
            while (length < rest.Length && (char.IsAsciiLetterOrDigit(rest[length]) || rest[length] is '.' or '-'))
                length++;
            if (length == 1) return null;
            dotted = rest[1..length].ToLowerInvariant();
            rest = rest[length..];
        }
        if (rest.Length == 0) return dotted;
        if (!char.IsWhiteSpace(rest[0])) return null;
        rest = rest.TrimStart();
        if (!rest.StartsWith('"')) return null;
        var name = new StringBuilder();
        for (var i = 1; i < rest.Length; i++)
        {
            var c = rest[i];
            if (c == '"')
            {
                if (!string.IsNullOrWhiteSpace(rest[(i + 1)..])) return null;
                return dotted is null ? name.ToString() : dotted + "." + name;
            }
            if (c == '\\')
            {
                if (++i >= rest.Length) return null;
                c = rest[i];
            }
            name.Append(c);
        }
        return null;
    }

    private static string? ReadValue(string[] lines, ref int lineIndex, string raw)
    {
        var value = new StringBuilder();
        var spaces = new StringBuilder();
        var quoted = false;
        while (true)
        {
            var continued = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (!quoted && (c is ' ' or '\t' or '\r'))
                {
                    if (value.Length != 0) spaces.Append(c);
                    continue;
                }
                if (!quoted && (c is '#' or ';')) return value.ToString();
                value.Append(spaces);
                spaces.Clear();
                if (c == '"')
                {
                    quoted = !quoted;
                    continue;
                }
                if (c != '\\')
                {
                    value.Append(c);
                    continue;
                }
                if (i == raw.Length - 1)
                {
                    // Preserve quoted state across the continuation; the
                    // next physical line is part of this value, never a key.
                    if (lineIndex + 1 >= lines.Length) return quoted ? null : value.ToString();
                    raw = lines[++lineIndex].TrimEnd('\r');
                    continued = true;
                    break;
                }
                c = raw[++i];
                value.Append(c switch { 'n' => '\n', 't' => '\t', 'b' => '\b', _ => c });
            }
            if (!continued) return quoted ? null : value.ToString();
        }
    }

    private static bool IsOrdinaryRelativePath(string path) =>
        path is { Length: > 0 and <= 4095 } && !path.StartsWith('/') &&
        !path.Any(c => char.IsControl(c) || c == '\\') &&
        path.Split('/').All(part => part is not ("" or "." or "..") &&
            !string.Equals(part, ".git", StringComparison.OrdinalIgnoreCase));
}
