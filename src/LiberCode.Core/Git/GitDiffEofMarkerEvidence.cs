namespace LiberCode.Core.Git;

[Flags]
public enum GitDiffMissingNewline { None = 0, Old = 1, New = 2, Both = Old | New }

// Observe only the literal marker following an admitted source row. A hunk
// must be complete and its side exhausted; no subsequent same-side content
// in the same file may contradict a reported EOF. No added display rows.
internal sealed class GitDiffEofMarkerEvidence
{
    internal const string Marker = "\\ No newline at end of file";
    private bool _hasHunk;
    private string? _oldHeader, _newHeader;
    private bool _valid = true;
    private int _oldRemaining, _newRemaining;
    private GitDiffMissingNewline _last;
    private int _lastRow = -1, _oldRow = -1, _newRow = -1;
    private bool _oldReported, _newReported;

    internal void ObserveFileHeader(string line)
    {
        // Merely opaque patch header identities; do not resolve or open a path.
        if (line.StartsWith("--- ", StringComparison.Ordinal))
        {
            if (_oldHeader is not null || _newHeader is not null) _valid = false;
            _oldHeader = ReadHeader(line[4..], 'a');
            if (_oldHeader is null) _valid = false;
        }
        else if (line.StartsWith("+++ ", StringComparison.Ordinal))
        {
            if (_oldHeader is null || _newHeader is not null) _valid = false;
            _newHeader = ReadHeader(line[4..], 'b');
            if (_newHeader is null) _valid = false;
        }
        else if (line == Marker || line == "GIT binary patch" ||
            line.StartsWith("Binary files ", StringComparison.Ordinal))
            _valid = false;
    }

    private static string? ReadHeader(string value, char side)
    {
        // Git can terminate an unquoted header containing spaces with one
        // literal tab. It is a header delimiter, not part of a path capability.
        if (value.EndsWith('\t') && value.Contains(' ') && !value.StartsWith('"')) value = value[..^1];
        return !value.Any(char.IsControl) &&
            (value == "/dev/null" ||
             (value.Length > 2 && value[0] == side && value[1] == '/') ||
             (value.Length > 4 && value[0] == '"' && value[1] == side && value[2] == '/' && value[^1] == '"'))
                ? value : null;
    }

    internal void StartHunk(string header)
    {
        FinishHunk();
        if (!GitDiffReviewHunk.TryReadHeader(header, out _oldRemaining, out _newRemaining) ||
            _oldRemaining == 0 && _newRemaining == 0 || _oldHeader is null || _newHeader is null ||
            _oldHeader == "/dev/null" && _oldRemaining != 0 || _newHeader == "/dev/null" && _newRemaining != 0)
            _valid = false;
        _hasHunk = true;
    }

    internal void ObserveSource(char marker, int displayedRow)
    {
        var old = marker is '-' or ' ';
        var next = marker is '+' or ' ';
        if (!_hasHunk || !old && !next || old && (_oldReported || _oldRemaining <= 0) ||
            next && (_newReported || _newRemaining <= 0))
            _valid = false;
        if (old) _oldRemaining--;
        if (next) _newRemaining--;
        _last = (old ? GitDiffMissingNewline.Old : GitDiffMissingNewline.None) |
            (next ? GitDiffMissingNewline.New : GitDiffMissingNewline.None);
        _lastRow = displayedRow;
    }

    internal void ObserveMarker()
    {
        if (!_hasHunk || _last == GitDiffMissingNewline.None ||
            (_last.HasFlag(GitDiffMissingNewline.Old) && (_oldRemaining != 0 || _oldReported)) ||
            (_last.HasFlag(GitDiffMissingNewline.New) && (_newRemaining != 0 || _newReported)))
            _valid = false;
        else
        {
            if (_last.HasFlag(GitDiffMissingNewline.Old)) (_oldReported, _oldRow) = (true, _lastRow);
            if (_last.HasFlag(GitDiffMissingNewline.New)) (_newReported, _newRow) = (true, _lastRow);
        }
        _last = GitDiffMissingNewline.None;
    }

    internal void ObserveOther(bool finalEmpty)
    {
        if (_hasHunk && !finalEmpty) _valid = false;
        _last = GitDiffMissingNewline.None;
    }

    private void FinishHunk()
    {
        if (_hasHunk && (_oldRemaining != 0 || _newRemaining != 0)) _valid = false;
        _last = GitDiffMissingNewline.None;
    }

    internal void FinishFile(Action<int, GitDiffMissingNewline> publish, bool complete)
    {
        FinishHunk();
        if (!complete || !_valid) return;
        if (_oldRow >= 0) publish(_oldRow, GitDiffMissingNewline.Old);
        if (_newRow >= 0) publish(_newRow, GitDiffMissingNewline.New);
    }
}
