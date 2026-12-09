using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>Matches names and relative paths already admitted by the native file tree.</summary>
public sealed class ProjectFileNameSearch
{
    private readonly string _literal;
    private readonly Rune[] _query;

    public ProjectFileNameSearch(string query)
    {
        _literal = query.Trim();
        _query = _literal.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune))
            .Select(Rune.ToUpperInvariant).ToArray();
    }

    // Preserve previous contiguous hits; the subsequence fallback does not
    // supply a new order or make any decisions about file access.
    public bool Matches(string value) => value.Contains(_literal, StringComparison.OrdinalIgnoreCase) ||
        TryMatch(value, null);

    public int[]? FindMatchIndices(string value)
    {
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
