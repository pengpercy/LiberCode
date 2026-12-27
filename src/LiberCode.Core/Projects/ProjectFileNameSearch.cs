using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>Matches names and relative paths already admitted by the native file tree.</summary>
public sealed class ProjectFileNameSearch
{
    private const int MaximumScopedQueryLength = 512;
    private readonly string _literal;
    private readonly Rune[] _query;
    private readonly string[] _extensions = [];
    private readonly string[] _excludedExtensions = [];
    private readonly string[] _excludedFolders = [];
    private readonly string[] _excludedRelativeFiles = [];
    private readonly string? _recursiveBasename;
    private readonly string? _scopedDirectory;
    private readonly string? _scopedFilenamePrefix;

    public bool HasFilePathFilters => _extensions.Length != 0 || HasNegativeOnlyExtensionFilter || HasExactRecursiveBasename;
    public bool HasExactRecursiveBasename => _recursiveBasename is not null;
    public bool HasNegativeOnlyExtensionFilter => _excludedExtensions.Length != 0;
    public bool HasExactRelativeFileExclusion => _excludedRelativeFiles.Length != 0;
    public bool HasScopedDirectoryPrefix => _scopedDirectory is not null;
    public bool RejectedScopedDirectoryPrefix { get; }

    public ProjectFileNameSearch(string query)
    {
        _literal = query.Trim();
        if (TryReadFilePathFilters(_literal, out var extensions, out var folders, out var relativeFiles))
        {
            _extensions = extensions;
            _excludedFolders = folders;
            _excludedRelativeFiles = relativeFiles;
        }
        else if (TryReadNegativeExtensionFilter(_literal, out var excludedExtensions))
            _excludedExtensions = excludedExtensions;
        else if (TryReadExactRecursiveBasename(_literal, out var basename))
            _recursiveBasename = basename;
        else if (LooksLikeScopedPath(_literal))
        {
            if (TryReadScopedPrefix(_literal, out var directory, out var prefix))
            {
                _scopedDirectory = directory;
                _scopedFilenamePrefix = prefix;
            }
            else RejectedScopedDirectoryPrefix = true;
        }
        _query = _literal.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune))
            .Select(Rune.ToUpperInvariant).ToArray();
    }

    // A single **/ prefix denotes zero or more directories, followed by
    // one literal complete filename. No generic glob or path resolution.
    private static bool TryReadExactRecursiveBasename(string value, out string basename)
    {
        basename = "";
        if (value.Length is < 4 or > 131 || !value.StartsWith("**/", StringComparison.Ordinal))
            return false;
        var leaf = value[3..];
        if (leaf is "." or ".." || !leaf.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            return false;
        basename = leaf;
        return true;
    }

    private static bool LooksLikeScopedPath(string value) =>
        value.Contains('/') || value.StartsWith('\\') || value == ".." ||
        value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\';

    private static bool TryReadScopedPrefix(string value, out string directory, out string prefix)
    {
        directory = prefix = "";
        if (value.Length is 0 or > MaximumScopedQueryLength || value[0] is '/' or '~' ||
            value.Any(c => char.IsControl(c) || c is '\\' or ':' or '*' or '?')) return false;
        var split = value.LastIndexOf('/');
        if (split <= 0) return false;
        var directories = value[..split].Split('/');
        if (directories.Length > 32 || !directories.All(ValidPart)) return false;
        var tail = value[(split + 1)..];
        if (tail.Length > 0 && !ValidPart(tail)) return false;
        directory = value[..split];
        prefix = tail;
        return true;

        static bool ValidPart(string part) => part.Length is > 0 and <= 128 &&
            part is not ("." or "..") && part.AsSpan().Trim().Length == part.Length;
    }

    // This operates only on relative entries already admitted by the filename
    // scanner. It never resolves the user query as a filesystem path.
    public bool CanScanDirectoryForScopedPrefix(string relative) =>
        _scopedDirectory is not { } directory || directory.Equals(relative, StringComparison.Ordinal) ||
        directory.Length > relative.Length && directory[relative.Length] == '/' &&
        directory.StartsWith(relative, StringComparison.Ordinal);

    public bool MatchesScopedRelativeFile(string relative)
    {
        if (_scopedDirectory is null || _scopedFilenamePrefix is null) return false;
        var split = relative.LastIndexOf('/');
        return split >= 0 && relative.AsSpan(0, split).Equals(_scopedDirectory, StringComparison.Ordinal) &&
            relative.AsSpan(split + 1).StartsWith(_scopedFilenamePrefix, StringComparison.OrdinalIgnoreCase);
    }

    public string? CompleteScopedFilename(IReadOnlyList<string> admittedRelativeFiles)
    {
        if (_scopedDirectory is not { } directory || _scopedFilenamePrefix is not { Length: > 0 } prefix ||
            admittedRelativeFiles.Count is 0 or > 256 || !prefix.All(IsCompletionChar))
            return null;
        string? first = null;
        var common = 0;
        foreach (var relative in admittedRelativeFiles)
        {
            if (!MatchesScopedRelativeFile(relative)) return null;
            var leaf = relative[(relative.LastIndexOf('/') + 1)..];
            if (leaf.Length > 128 || !leaf.All(IsCompletionChar)) return null;
            if (first is null) { first = leaf; common = leaf.Length; }
            else
            {
                common = Math.Min(common, leaf.Length);
                var i = 0;
                while (i < common && first[i] == leaf[i]) i++;
                common = i;
            }
            // A casing-only change is not completion and leaves ordinary Tab alone.
            if (common <= prefix.Length) return null;
        }
        return directory.Length + 1 + common <= MaximumScopedQueryLength
            ? directory + "/" + first![..common] : null;

        static bool IsCompletionChar(char ch) => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-';
    }

    // Only a bounded, unambiguous filter-only expression gains syntax here.
    // Other queries retain the existing literal and subsequence behavior.
    private static bool TryReadFilePathFilters(string value, out string[] extensions, out string[] folders,
        out string[] relativeFiles)
    {
        extensions = folders = relativeFiles = [];
        if (value.Length is 0 or > 256 || !value.StartsWith("*.", StringComparison.Ordinal)) return false;
        var tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 8) return false;
        var suffixes = new List<string>();
        var excluded = new List<string>();
        var excludedFiles = new List<string>();
        foreach (var token in tokens)
        {
            if (token.StartsWith("*.", StringComparison.Ordinal) && ValidLiteralExtension(token[2..]))
            {
                suffixes.Add(token[1..]);
                continue;
            }
            if (token.StartsWith("*.{", StringComparison.Ordinal) && token.EndsWith('}'))
            {
                // Ordinary extension alternatives only, not a file path
                // pattern, recursive brace expansion, or a regex.
                var options = token[3..^1].Split(',');
                if (options.Length is 0 or > 8 || !options.All(ValidLiteralExtension)) return false;
                foreach (var option in options) suffixes.Add("." + option);
                continue;
            }
            if (token.StartsWith("!/", StringComparison.Ordinal) && token.EndsWith('/') && token.Length is > 3 and <= 66)
            {
                var name = token[2..^1];
                if (name is not ("." or "..") && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
                {
                    excluded.Add(name);
                    continue;
                }
            }
            if (token.StartsWith('!') && IsExactRelativeFile(token[1..]))
            {
                excludedFiles.Add(token[1..]);
                continue;
            }
            return false;
        }
        if (suffixes.Count == 0) return false;
        extensions = suffixes.ToArray();
        folders = excluded.ToArray();
        relativeFiles = excludedFiles.ToArray();
        return true;
    }

    // Exact lexical path only: at least one directory plus a filename,
    // no normalization, glob, alias resolution, whitespace or traversal.
    private static bool IsExactRelativeFile(string value)
    {
        var parts = value.Split('/');
        return parts.Length is >= 2 and <= 32 && parts.All(part =>
            part.Length is > 0 and <= 128 && part is not ("." or "..") &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'));
    }

    // A single negative-only extension or brace group. Do not interpret a
    // short bang word, mixed expression, path, nested braces or arbitrary
    // glob. This only filters ordinary entries already enumerated by Files.
    private static bool TryReadNegativeExtensionFilter(string value, out string[] extensions)
    {
        extensions = [];
        if (value.Length is < 4 or > 256 || !value.StartsWith("!*.", StringComparison.Ordinal))
            return false;
        var suffix = value[3..];
        string[] options = suffix.StartsWith('{') && suffix.EndsWith('}')
            ? suffix[1..^1].Split(',') : [suffix];
        if (options.Length is 0 or > 8 || !options.All(ValidLiteralExtension)) return false;
        extensions = options.Select(option => "." + option).ToArray();
        return true;
    }

    private static bool ValidLiteralExtension(string extension) =>
        extension.Length is > 0 and <= 24 && extension.All(char.IsAsciiLetterOrDigit);

    public bool MatchesFilteredRelativeFile(string relative)
    {
        if (!HasFilePathFilters ||
            _recursiveBasename is { } basename &&
                !relative.AsSpan(relative.LastIndexOf('/') + 1).Equals(basename, StringComparison.Ordinal) ||
            _extensions.Length != 0 && !_extensions.Any(extension => relative.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) ||
            _excludedExtensions.Any(extension => relative.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) ||
            _excludedRelativeFiles.Contains(relative, StringComparer.Ordinal))
            return false;
        var cursor = 0;
        for (var slash = relative.IndexOf('/'); slash >= 0; slash = relative.IndexOf('/', cursor))
        {
            var folder = relative.AsSpan(cursor, slash - cursor);
            foreach (var excluded in _excludedFolders)
                if (folder.Equals(excluded, StringComparison.OrdinalIgnoreCase)) return false;
            cursor = slash + 1;
        }
        return true;
    }

    // Preserve previous contiguous hits; the subsequence fallback does not
    // supply a new order or make any decisions about file access.
    public bool Matches(string value) => value.Contains(_literal, StringComparison.OrdinalIgnoreCase) ||
        TryMatch(value, null);

    public int[]? FindMatchIndices(string value)
    {
        if (HasFilePathFilters) return null;
        var indices = new List<int>();
        return TryMatch(value, indices) ? indices.ToArray() : null;
    }

    private bool TryMatch(string value, List<int>? indices)
    {
        if (_query.Length == 0) return true;
        var offset = 0;
        var matched = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var end = offset + rune.Utf16SequenceLength;
            if (Rune.ToUpperInvariant(rune) == _query[matched])
            {
                if (indices is not null)
                    for (var index = offset; index < end; index++) indices.Add(index);
                if (++matched == _query.Length) return true;
            }
            offset = end;
        }
        return false;
    }
}
