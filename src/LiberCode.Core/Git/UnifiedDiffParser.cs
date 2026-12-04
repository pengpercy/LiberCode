namespace LiberCode.Core.Git;

public enum ParsedDiffLineKind { Source, Rename, Binary, EmptyAddition, EmptyRemoval, ModeChange, BinaryAddition, BinaryRemoval }

public sealed record ParsedDiffLine(string LineNumber, string Prefix, string Content,
    ParsedDiffLineKind Kind = ParsedDiffLineKind.Source, string? PreviousPath = null,
    string? PreviousMode = null, string? CurrentMode = null);

public static class UnifiedDiffParser
{
    public static IReadOnlyList<ParsedDiffLine> Parse(string unifiedDiff, int maxLines = 400) =>
        Parse(unifiedDiff, maxLines, null);

    internal static IReadOnlyList<ParsedDiffLine> Parse(string unifiedDiff, int maxLines,
        Action<int, int>? mapReviewSourceRow)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff))
            return [];

        var result = new List<ParsedDiffLine>();
        var oldLine = 0;
        var newLine = 0;
        var inHunk = false;
        string? renameFrom = null;
        string? renameTo = null;
        string? filePaths = null;
        var fileStart = 0;
        ParsedDiffLineKind? filePresenceChange = null;
        string? previousMode = null;
        string? currentMode = null;

        var rawIndex = -1;
        foreach (var raw in unifiedDiff.Split('\n'))
        {
            if (result.Count >= maxLines)
                break;

            rawIndex++;
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                AppendMetadataOnlyChange();
                inHunk = false;
                renameFrom = renameTo = null;
                filePresenceChange = null;
                previousMode = currentMode = null;
                filePaths = line["diff --git ".Length..];
                fileStart = result.Count;
                continue;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                AppendRename();
                ParseHunkHeader(line, out oldLine, out newLine);
                inHunk = true;
                continue;
            }

            if (!inHunk)
            {
                if (ReadMode(line, "new file mode ") is not null)
                    filePresenceChange = ParsedDiffLineKind.EmptyAddition;
                else if (ReadMode(line, "deleted file mode ") is not null)
                    filePresenceChange = ParsedDiffLineKind.EmptyRemoval;
                else if (ReadMode(line, "old mode ") is { } oldMode)
                    previousMode = oldMode;
                else if (ReadMode(line, "new mode ") is { } newMode)
                    currentMode = newMode;
                else if (line.StartsWith("rename from ", StringComparison.Ordinal))
                    renameFrom = DisplayRenamePath(line["rename from ".Length..]);
                else if (renameFrom is not null && line.StartsWith("rename to ", StringComparison.Ordinal))
                    renameTo = DisplayRenamePath(line["rename to ".Length..]);
                else if (line.StartsWith("Binary files ", StringComparison.Ordinal) && line.EndsWith(" differ", StringComparison.Ordinal))
                {
                    AppendBinaryChange(line["Binary files ".Length..^" differ".Length]);
                }
                else if (line == "GIT binary patch")
                {
                    // The encoded binary patch is not source text. Show only its file context.
                    AppendBinaryChange(filePaths ?? "");
                }
                continue;
            }

            // Inside a hunk "--- " and "+++ " are ordinary changed text,
            // not the file headers with those same prefixes.
            if (line.StartsWith('+'))
            {
                mapReviewSourceRow?.Invoke(result.Count, rawIndex);
                result.Add(new ParsedDiffLine(newLine.ToString(), "+", line[1..]));
                newLine++;
            }
            else if (line.StartsWith('-'))
            {
                mapReviewSourceRow?.Invoke(result.Count, rawIndex);
                result.Add(new ParsedDiffLine(oldLine.ToString(), "-", line[1..]));
                oldLine++;
            }
            else if (line.StartsWith(' '))
            {
                mapReviewSourceRow?.Invoke(result.Count, rawIndex);
                result.Add(new ParsedDiffLine(newLine.ToString(), " ", line[1..]));
                oldLine++;
                newLine++;
            }
        }

        AppendMetadataOnlyChange();
        return result;

        void AppendBinaryChange(string context)
        {
            // A changed binary rename is one metadata row; don't spend the row
            // budget on a separate rename before showing its binary nature.
            if (renameFrom is not null && renameTo is not null)
            {
                result.Add(new("", "", renameTo, ParsedDiffLineKind.Binary, renameFrom));
                renameFrom = renameTo = null;
                return;
            }

            // Git uses file mode headers for actual creation/deletion, but not
            // when a tracked binary is merely truncated to a zero-byte file.
            var kind = filePresenceChange switch
            {
                ParsedDiffLineKind.EmptyAddition => ParsedDiffLineKind.BinaryAddition,
                ParsedDiffLineKind.EmptyRemoval => ParsedDiffLineKind.BinaryRemoval,
                _ => ParsedDiffLineKind.Binary
            };
            var path = kind != ParsedDiffLineKind.Binary && filePaths is not null ? SingleFilePath(filePaths) : context;
            result.Add(new("", "", path, kind));
        }

        void AppendRename()
        {
            if (renameFrom is null || renameTo is null || result.Count >= maxLines) return;
            // A byte-identical rename may also change the executable bit.
            // Keep both metadata facts in one row without inventing a hunk.
            var modeChanged = previousMode is not null && currentMode is not null && previousMode != currentMode;
            result.Add(new("", "", renameTo, ParsedDiffLineKind.Rename, renameFrom,
                modeChanged ? previousMode : null, modeChanged ? currentMode : null));
            renameFrom = renameTo = null;
        }

        void AppendMetadataOnlyChange()
        {
            if (filePaths is null || inHunk || result.Count != fileStart || result.Count >= maxLines) return;
            if (renameFrom is not null && renameTo is not null)
                AppendRename();
            else if (filePresenceChange is { } kind)
                result.Add(new("", "", SingleFilePath(filePaths), kind));
            else if (previousMode is not null && currentMode is not null && previousMode != currentMode)
                result.Add(new("", "", SingleFilePath(filePaths), ParsedDiffLineKind.ModeChange,
                    PreviousMode: previousMode, CurrentMode: currentMode));
        }
    }

    private static string? ReadMode(string line, string prefix) =>
        line.Length == prefix.Length + 6 && line.StartsWith(prefix, StringComparison.Ordinal) &&
        line[prefix.Length..].All(ch => ch is >= '0' and <= '7') ? line[prefix.Length..] : null;

    private static string DisplayRenamePath(string path)
    {
        // The diff command disables octal escaping for Unicode, but Git still
        // C-quotes paths with a quote or backslash. Unwrap those printable paths
        // only; leave control-character escapes and unfamiliar input intact.
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"') return path;
        var decoded = new System.Text.StringBuilder(path.Length - 2);
        for (int i = 1; i < path.Length - 1; i++)
        {
            var ch = path[i];
            if (ch == '\\')
            {
                if (++i == path.Length - 1 || path[i] is not ('"' or '\\')) return path;
                ch = path[i];
            }
            else if (ch == '"' || char.IsControl(ch)) return path;
            decoded.Append(ch);
        }
        return decoded.ToString();
    }

    private static string SingleFilePath(string pair)
    {
        // These are non-rename records: Git repeats the same path with only
        // the a/ and b/ side differing. Splitting in the middle preserves real
        // spaces (including " b/") and Git's escapes for control characters.
        int middle = pair.Length / 2;
        if (pair.Length % 2 == 0 || pair[middle] != ' ') return pair;
        var left = pair[..middle];
        var right = pair[(middle + 1)..];
        if (left.StartsWith("a/", StringComparison.Ordinal) && right.StartsWith("b/", StringComparison.Ordinal) &&
            left.AsSpan(2).SequenceEqual(right.AsSpan(2)))
            return right[2..];
        if (left.StartsWith("\"a/", StringComparison.Ordinal) && right.StartsWith("\"b/", StringComparison.Ordinal) &&
            left.AsSpan(3).SequenceEqual(right.AsSpan(3)))
            return "\"" + right[3..];
        return pair;
    }

    private static void ParseHunkHeader(string header, out int oldStart, out int newStart)
    {
        oldStart = 1;
        newStart = 1;
        // Format: @@ -10,5 +12,7 @@
        var parts = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith('-') && part.Length > 1)
            {
                var num = part[1..].Split(',')[0];
                if (int.TryParse(num, out var parsed)) oldStart = parsed;
            }
            else if (part.StartsWith('+') && part.Length > 1)
            {
                var num = part[1..].Split(',')[0];
                if (int.TryParse(num, out var parsed)) newStart = parsed;
            }
        }
    }
}
