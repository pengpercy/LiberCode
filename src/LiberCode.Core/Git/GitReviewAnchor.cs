using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace LiberCode.Core.Git;

public enum GitReviewSide { Old, New }

/// <summary>Local, refresh-sensitive review coordinates. Never a path to open or write.</summary>
public sealed record GitReviewAnchor(
    string WorktreeIdentity, string PatchFingerprint, int DisplayRow, GitReviewSide Side, int Line,
    string OldFileHeader, string NewFileHeader);

/// <summary>
/// A rendered diff and its local review coordinates. The supplied scope must identify the
/// verified checkout and comparison route. Refresh invalidates anchors if any patch byte
/// changes, even if a similar row still appears at the same coordinates.
/// </summary>
public sealed class GitReviewSnapshot
{
    private readonly string _scope;
    private readonly string _fingerprint;
    private readonly Dictionary<int, SourceLocation> _locations = [];

    private GitReviewSnapshot(string scope, string patch, int maxDisplayedRows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(patch);
        _scope = scope;
        _fingerprint = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(patch.AsSpan())));
        var rawToDisplay = new Dictionary<int, int>();
        Rows = Array.AsReadOnly(UnifiedDiffParser.Parse(patch, maxDisplayedRows,
            (display, raw) => rawToDisplay.Add(raw, display)).ToArray());
        if (rawToDisplay.Count > 0) MapValidatedHunks(patch, rawToDisplay);
    }

    public IReadOnlyList<ParsedDiffLine> Rows { get; }

    public static GitReviewSnapshot Capture(string worktreeIdentity, string unifiedDiff, int maxDisplayedRows = 400) =>
        new(worktreeIdentity, unifiedDiff, maxDisplayedRows);

    public GitReviewAnchor? CaptureRow(int displayRow, GitReviewSide side)
    {
        if (!_locations.TryGetValue(displayRow, out var location)) return null;
        int? line = side switch
        {
            GitReviewSide.Old => location.OldLine,
            GitReviewSide.New => location.NewLine,
            _ => null
        };
        return line is int value ? new(_scope, _fingerprint, displayRow, side, value,
            location.OldFileHeader, location.NewFileHeader) : null;
    }

    public ParsedDiffLine? Resolve(GitReviewAnchor anchor) =>
        anchor == CaptureRow(anchor.DisplayRow, anchor.Side) ? Rows[anchor.DisplayRow] : null;

    private void MapValidatedHunks(string patch, Dictionary<int, int> rawToDisplay)
    {
        var raw = patch.Split('\n');
        string? oldFile = null, newFile = null;
        bool gitFile = false, hasHunk = false;

        for (int index = 0; index < raw.Length; index++)
        {
            var line = raw[index].TrimEnd('\r');
            if (line.StartsWith("diff ", StringComparison.Ordinal))
            {
                gitFile = line.StartsWith("diff --git ", StringComparison.Ordinal);
                hasHunk = false;
                oldFile = newFile = null;
                continue;
            }
            if (!gitFile) continue;
            if (!hasHunk && line.StartsWith("--- ", StringComparison.Ordinal))
            {
                oldFile = ReadFileHeader(line[4..], 'a');
                newFile = null;
                continue;
            }
            if (!hasHunk && line.StartsWith("+++ ", StringComparison.Ordinal) && oldFile is not null)
            {
                newFile = ReadFileHeader(line[4..], 'b');
                continue;
            }
            if (!line.StartsWith("@@ ", StringComparison.Ordinal)) continue;
            hasHunk = true;
            if (oldFile is null || newFile is null || !TryReadHunk(line, out var old, out var @new) ||
                (oldFile == "/dev/null" && old.Count != 0) || (newFile == "/dev/null" && @new.Count != 0)) continue;

            var locations = new Dictionary<int, SourceLocation>();
            int oldUsed = 0, newUsed = 0;
            bool valid = true;
            while (++index < raw.Length)
            {
                line = raw[index].TrimEnd('\r');
                if (line.StartsWith("@@ ", StringComparison.Ordinal) || line.StartsWith("diff ", StringComparison.Ordinal))
                {
                    index--;
                    break;
                }
                if (line == "\\ No newline at end of file" || (line.Length == 0 && index == raw.Length - 1)) continue;
                char marker = line.Length == 0 ? '\0' : line[0];
                if (marker is not (' ' or '+' or '-')) { valid = false; continue; }
                if (!valid || (marker != '+' && oldUsed >= old.Count) || (marker != '-' && newUsed >= @new.Count))
                {
                    valid = false;
                    continue;
                }
                int? oldLine = marker != '+' ? old.Start + oldUsed++ : null;
                int? newLine = marker != '-' ? @new.Start + newUsed++ : null;
                if (rawToDisplay.TryGetValue(index, out int display))
                    locations.Add(display, new(oldLine, newLine, oldFile, newFile));
            }
            if (valid && oldUsed == old.Count && newUsed == @new.Count)
                foreach (var (display, location) in locations) _locations.Add(display, location);
        }
    }

    // This is opaque Git header identity, not a filename to split on spaces or open.
    private static string? ReadFileHeader(string value, char side)
    {
        if (value == "/dev/null") return value;
        return (value.Length > 2 && value[0] == side && value[1] == '/') ||
            (value.Length > 4 && value[0] == '"' && value[1] == side && value[2] == '/')
            ? value
            : null;
    }

    internal static bool TryReadHunk(string line, out LineRange old, out LineRange @new)
    {
        old = @new = default;
        if (!line.StartsWith("@@ ", StringComparison.Ordinal)) return false;
        var body = line.AsSpan(3);
        int space = body.IndexOf(' ');
        if (space < 0 || !TryReadRange(body[..space], '-', out old)) return false;
        body = body[(space + 1)..];
        space = body.IndexOf(' ');
        return space >= 0 && body[(space + 1)..].StartsWith("@@", StringComparison.Ordinal) &&
            (body.Length == space + 3 || body[space + 3] == ' ') &&
            TryReadRange(body[..space], '+', out @new) && (old.Count > 0 || @new.Count > 0);
    }

    private static bool TryReadRange(ReadOnlySpan<char> text, char marker, out LineRange range)
    {
        range = default;
        if (text.IsEmpty || text[0] != marker) return false;
        var numbers = text[1..];
        int comma = numbers.IndexOf(',');
        var startText = comma < 0 ? numbers : numbers[..comma];
        int count = 1;
        if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ||
            (comma >= 0 && !int.TryParse(numbers[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out count)) ||
            (count > 0 && (start == 0 || (long)start + count - 1 > int.MaxValue))) return false;
        range = new(start, count);
        return true;
    }

    internal readonly record struct LineRange(int Start, int Count);
    private sealed record SourceLocation(int? OldLine, int? NewLine, string OldFileHeader, string NewFileHeader);
}
