using System.Text;

namespace LiberCode.Core.Projects;

// Bounded positive-only subset of securely captured root .ignore bytes.
// Any unsupported rule disables the entire subset; no further file reads or
// path traversal are performed here. See frozen T3 IgnorePatterns.ts.
internal sealed class ProjectContentRootIgnore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly HashSet<string> _directories;
    private readonly BareWildcard[] _wildcards;
    private readonly string[] _anchoredEntries;
    private readonly string[] _anchoredDirectories;

    private ProjectContentRootIgnore(HashSet<string> directories, BareWildcard[] wildcards,
        string[] anchoredEntries, string[] anchoredDirectories) =>
        (_directories, _wildcards, _anchoredEntries, _anchoredDirectories) =
            (directories, wildcards, anchoredEntries, anchoredDirectories);

    internal static ProjectContentRootIgnore? Parse(byte[] snapshot)
    {
        try
        {
            var lines = StrictUtf8.GetString(snapshot).Split('\n');
            if (lines.Length > 256) return null;
            var directories = new HashSet<string>(StringComparer.Ordinal);
            var wildcardNames = new HashSet<string>(StringComparer.Ordinal);
            var anchoredEntries = new HashSet<string>(StringComparer.Ordinal);
            var anchoredDirectories = new HashSet<string>(StringComparer.Ordinal);
            var patternCharacters = 0;
            foreach (var raw in lines)
            {
                // Frozen parser splits LF only and strips at most one terminal CR.
                // A bare CR inside a comment remains a comment, not a new rule.
                var line = raw.EndsWith('\r') ? raw[..^1] : raw;
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var folderOnly = line.EndsWith('/');
                var body = folderOnly ? line[..^1] : line;
                if (body.Contains('/'))
                {
                    // Positive anchored literal paths only. A slash inside
                    // the pattern (including a leading slash) anchors it at
                    // the captured root. No path normalization or I/O.
                    var path = body.StartsWith('/') ? body[1..] : body;
                    if (path.Length is < 1 or > 128) return null;
                    var segments = path.Split('/');
                    if (segments.Length > 32 || segments.Any(segment =>
                            segment.Length == 0 || segment is "." or ".." || !segment.All(AsciiLiteral)))
                        return null;
                    var target = folderOnly ? anchoredDirectories : anchoredEntries;
                    if (target.Add(path))
                    {
                        patternCharacters += line.Length;
                        if (TooManyPatterns()) return null;
                    }
                    continue;
                }
                if (folderOnly)
                {
                    if (line.Length is < 2 or > 129) return null;
                    var name = line[..^1];
                    if (name is "." or ".." || !name.All(AsciiLiteral)) return null;
                    directories.Add(name);
                    continue;
                }

                // Bare ASCII wildcard names only. No negation, escaped or
                // path wildcards, globstars, classes, question marks or spaces.
                // Keep previously unsupported bare literal rules unsupported.
                if (line.Length is < 1 or > 128 || !line.Contains('*') ||
                    line.Contains("**", StringComparison.Ordinal) ||
                    !line.All(c => c == '*' || AsciiLiteral(c))) return null;
                if (wildcardNames.Add(line))
                {
                    patternCharacters += line.Length;
                    if (TooManyPatterns()) return null;
                }
            }
            return new(directories, wildcardNames.Select(name => new BareWildcard(name)).ToArray(),
                anchoredEntries.ToArray(), anchoredDirectories.ToArray());

            bool TooManyPatterns() => wildcardNames.Count + anchoredEntries.Count + anchoredDirectories.Count > 32 ||
                patternCharacters > 2048;
        }
        catch (DecoderFallbackException) { return null; }
    }

    internal bool Ignores(string relative, CancellationToken token)
    {
        // The frozen content filter checks each path prefix as a folder,
        // then the complete file path. Exact anchored paths match only that
        // root-relative prefix, never a similar basename or deeper alias.
        foreach (var entry in _anchoredEntries)
        {
            token.ThrowIfCancellationRequested();
            if (relative.Equals(entry, StringComparison.Ordinal) || Below(relative, entry)) return true;
        }
        foreach (var directory in _anchoredDirectories)
        {
            token.ThrowIfCancellationRequested();
            if (Below(relative, directory)) return true;
        }

        // Each bare pattern can match a file or ancestor directory name. The
        // literal trailing-slash rules remain directory-only. These are already
        // captured regular-file paths; filtering doesn't reclaim scan budgets.
        for (var start = 0; start < relative.Length;)
        {
            token.ThrowIfCancellationRequested();
            var slash = relative.IndexOf('/', start);
            var end = slash < 0 ? relative.Length : slash;
            var name = relative.AsSpan(start, end - start);
            if (slash >= 0 && _directories.Count != 0 && _directories.Contains(name.ToString())) return true;
            foreach (var wildcard in _wildcards)
                if (wildcard.Matches(name)) return true;
            if (slash < 0) break;
            start = slash + 1;
        }
        return false;
    }

    private static bool Below(string relative, string prefix) =>
        relative.Length > prefix.Length && relative[prefix.Length] == '/' &&
        relative.StartsWith(prefix, StringComparison.Ordinal);

    private static bool AsciiLiteral(char value) => char.IsAsciiLetterOrDigit(value) || value is '-' or '_' or '.';

    // A name consists exclusively of ASCII literal runs separated by single
    // stars. Anchor the outer runs; match the middle runs in order, consuming
    // disjoint input spans. KMP makes each run linear in searched input, with
    // no backtracking or regular expressions. Stars alone may consume any
    // number of UTF-8 bytes: ASCII literal boundaries are equivalent on .NET's
    // decoded Unicode strings, with no single-byte wildcard in this subset.
    private sealed class BareWildcard
    {
        private readonly string _prefix, _suffix;
        private readonly LiteralRun[] _middle;

        internal BareWildcard(string pattern)
        {
            var parts = pattern.Split('*');
            _prefix = parts[0];
            _suffix = parts[^1];
            _middle = parts.Skip(1).Take(parts.Length - 2).Select(part => new LiteralRun(part)).ToArray();
        }

        internal bool Matches(ReadOnlySpan<char> name)
        {
            if (name.Length < _prefix.Length + _suffix.Length ||
                !name.StartsWith(_prefix, StringComparison.Ordinal) ||
                !name.EndsWith(_suffix, StringComparison.Ordinal)) return false;
            var rest = name.Slice(_prefix.Length, name.Length - _prefix.Length - _suffix.Length);
            foreach (var run in _middle)
            {
                var end = run.FindEnd(rest);
                if (end < 0) return false;
                rest = rest[end..];
            }
            return true;
        }
    }

    private sealed class LiteralRun
    {
        private readonly string _literal;
        private readonly int[] _failure;

        internal LiteralRun(string literal)
        {
            _literal = literal;
            _failure = new int[literal.Length];
            for (int index = 1, matched = 0; index < literal.Length; index++)
            {
                while (matched > 0 && literal[index] != literal[matched]) matched = _failure[matched - 1];
                if (literal[index] == literal[matched]) matched++;
                _failure[index] = matched;
            }
        }

        internal int FindEnd(ReadOnlySpan<char> text)
        {
            for (int index = 0, matched = 0; index < text.Length; index++)
            {
                while (matched > 0 && text[index] != _literal[matched]) matched = _failure[matched - 1];
                if (text[index] == _literal[matched]) matched++;
                if (matched == _literal.Length) return index + 1;
            }
            return -1;
        }
    }
}
