using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>Matches names and relative paths already admitted by the native file tree.</summary>
public sealed class ProjectFileNameSearch
{
    private readonly string _literal;
    private readonly Rune[] _query;
    private readonly string[] _extensions = [];
    private readonly string[] _excludedFolders = [];

    public bool HasFilePathFilters => _extensions.Length != 0;

    public ProjectFileNameSearch(string query)
    {
        _literal = query.Trim();
        if (TryReadFilePathFilters(_literal, out var extensions, out var folders))
        {
            _extensions = extensions;
            _excludedFolders = folders;
        }
        _query = _literal.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune))
            .Select(Rune.ToUpperInvariant).ToArray();
    }

    // Only a bounded, unambiguous filter-only expression gains syntax here.
    // Other queries retain the existing literal and subsequence behavior.
    private static bool TryReadFilePathFilters(string value, out string[] extensions, out string[] folders)
    {
        extensions = folders = [];
        if (value.Length is 0 or > 256 || !value.StartsWith("*.", StringComparison.Ordinal)) return false;
        var tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 8) return false;
        var suffixes = new List<string>();
        var excluded = new List<string>();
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
            return false;
        }
        if (suffixes.Count == 0) return false;
        extensions = suffixes.ToArray();
        folders = excluded.ToArray();
        return true;
    }

    private static bool ValidLiteralExtension(string extension) =>
        extension.Length is > 0 and <= 24 && extension.All(char.IsAsciiLetterOrDigit);

    public bool MatchesFilteredRelativeFile(string relative)
    {
        if (!HasFilePathFilters || !_extensions.Any(extension => relative.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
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
