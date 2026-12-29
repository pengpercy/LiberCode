namespace LiberCode.Core.Git;

/// <summary>Proves counts beyond rendered rows only for a bounded, complete ordinary tracked patch already captured by Git.</summary>
internal static class GitCapturedPatchCounts
{
    internal static bool CoversClippedPreview(string raw, IReadOnlyList<GitFileDiffEntry> entries)
    {
        // The production display parser normalizes line endings. Refuse any
        // alternate record separator, damaged decoding, binary or non-ordinary
        // patch; never reinterpret one of those as a complete count receipt.
        if (raw.Length is 0 or > 2 * 1024 * 1024 || raw[^1] != '\n' ||
            raw.IndexOfAny(['\r', '\f', '\u0085', '\u2028', '\u2029', '\uFFFD', '\0']) >= 0 ||
            entries.Count == 0 || !entries.Any(entry => entry.OmitsDisplayedLines))
            return false;

        var lines = raw.Split('\n');
        var cursor = 0;
        var end = lines.Length - 1;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var path = entry.RelativePath;
            if (entry.Status != "M" || entry.PathIsWorkingDirectoryRelative || entry.IsBinary ||
                entry.IsGitLink || entry.LineCountsUnavailable || entry.PreviousPath is not null ||
                entry.IsNowExecutable is not null || !unique.Add(path) || !IsOrdinaryPath(path) ||
                cursor > end - 4 ||
                lines[cursor++] != $"diff --git a/{path} b/{path}" ||
                !IsOrdinaryIndex(lines[cursor++]) ||
                lines[cursor++] != $"--- a/{path}" ||
                lines[cursor++] != $"+++ b/{path}")
                return false;

            var added = 0;
            var removed = 0;
            var rows = 0;
            var sawHunk = false;
            while (cursor < end && lines[cursor].StartsWith("@@ ", StringComparison.Ordinal))
            {
                sawHunk = true;
                if (!GitDiffReviewHunk.TryReadHeader(lines[cursor++], out var oldRemaining, out var newRemaining) ||
                    oldRemaining == 0 && newRemaining == 0) return false;
                while (oldRemaining > 0 || newRemaining > 0)
                {
                    if (cursor >= end || lines[cursor].Length == 0) return false;
                    switch (lines[cursor++][0])
                    {
                        case '+':
                            if (newRemaining-- <= 0) return false;
                            added++;
                            break;
                        case '-':
                            if (oldRemaining-- <= 0) return false;
                            removed++;
                            break;
                        case ' ':
                            if (oldRemaining-- <= 0 || newRemaining-- <= 0) return false;
                            break;
                        default: return false;
                    }
                    rows++;
                }
                // EOF markers and other exceptional frames are not part of
                // this narrow receipt; no existing display behavior is changed.
            }
            if (!sawHunk || added + removed == 0 || added != entry.AddedLines || removed != entry.RemovedLines ||
                entry.Lines.Count != Math.Min(rows, 250) || (rows > 250) != entry.OmitsDisplayedLines)
                return false;
        }
        return cursor == end;

        static bool IsOrdinaryPath(string path) =>
            path.Length is > 0 and <= 1024 &&
            path.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/') &&
            path.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));

        static bool IsOrdinaryIndex(string line)
        {
            if (!line.StartsWith("index ", StringComparison.Ordinal)) return false;
            var pieces = line.Split(' ');
            if (pieces.Length != 3 || pieces[2] is not ("100644" or "100755")) return false;
            var objects = pieces[1].Split("..", StringSplitOptions.None);
            return objects.Length == 2 && objects.All(id => id.Length is >= 4 and <= 64 &&
                id.All(char.IsAsciiHexDigit) && id.Any(c => c != '0'));
        }
    }
}
