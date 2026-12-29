namespace LiberCode.Core.Git;

public enum ParsedDiffLineKind { Source, Rename, Binary, EmptyAddition, EmptyRemoval, ModeChange, BinaryAddition, BinaryRemoval }

public sealed record ParsedDiffLine(string LineNumber, string Prefix, string Content,
    ParsedDiffLineKind Kind = ParsedDiffLineKind.Source, string? PreviousPath = null,
    string? PreviousMode = null, string? CurrentMode = null)
{
    public GitDiffMissingNewline MissingNewline { get; init; }
}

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

        var evidence = new GitDiffEofMarkerEvidence();
        var rawIndex = -1;
        var rawLines = unifiedDiff.Split('\n');
        var complete = true;
        foreach (var raw in rawLines)
        {
            rawIndex++;
            var line = raw.TrimEnd('\r');
            if (result.Count >= maxLines)
            {
                // A marker immediately after the final admitted row does not
                // consume a row. Do not scan any additional source beyond budget.
                if (line == GitDiffEofMarkerEvidence.Marker && (rawIndex == 0 ||
                    rawLines[rawIndex - 1].TrimEnd('\r') != GitDiffEofMarkerEvidence.Marker))
                {
                    evidence.ObserveMarker();
                    continue;
                }
                complete = line.StartsWith("diff --git ", StringComparison.Ordinal) ||
                    line.Length == 0 && rawIndex == rawLines.Length - 1;
                break;
            }
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                evidence.FinishFile(PublishMissingNewline, complete: true);
                evidence = new();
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
                if (filePaths is not null) evidence.StartHunk(line);
                ParseHunkHeader(line, out oldLine, out newLine);
                inHunk = true;
                continue;
            }

            if (!inHunk)
            {
                evidence.ObserveFileHeader(line);
                if (ReadMode(line, "new file mode ") is not null)
                    filePresenceChange = ParsedDiffLineKind.EmptyAddition;
                else if (ReadMode(line, "deleted file mode ") is not null)
                    filePresenceChange = ParsedDiffLineKind.EmptyRemoval;
                else if (ReadMode(line, "old mode ") is { } oldMode)
                    previousMode = oldMode;
                else if (ReadMode(line, "new mode ") is { } newMode)
                    currentMode = newMode;
                else if (line.StartsWith("rename from ", StringComparison.Ordinal))
                    renameFrom = GitPatchPath.ForDisplay(line["rename from ".Length..]);
                else if (renameFrom is not null && line.StartsWith("rename to ", StringComparison.Ordinal))
                    renameTo = GitPatchPath.ForDisplay(line["rename to ".Length..]);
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
                evidence.ObserveSource('+', result.Count);
                result.Add(new ParsedDiffLine(newLine.ToString(), "+", line[1..]));
                newLine++;
            }
            else if (line.StartsWith('-'))
            {
                mapReviewSourceRow?.Invoke(result.Count, rawIndex);
                evidence.ObserveSource('-', result.Count);
                result.Add(new ParsedDiffLine(oldLine.ToString(), "-", line[1..]));
                oldLine++;
            }
            else if (line.StartsWith(' '))
            {
                mapReviewSourceRow?.Invoke(result.Count, rawIndex);
                evidence.ObserveSource(' ', result.Count);
                result.Add(new ParsedDiffLine(newLine.ToString(), " ", line[1..]));
                oldLine++;
                newLine++;
            }
            else if (line == GitDiffEofMarkerEvidence.Marker)
                evidence.ObserveMarker();
            else evidence.ObserveOther(line.Length == 0 && rawIndex == rawLines.Length - 1);
        }

        evidence.FinishFile(PublishMissingNewline, complete);
        AppendMetadataOnlyChange();
        return result;

        void PublishMissingNewline(int row, GitDiffMissingNewline side) =>
            result[row] = result[row] with { MissingNewline = result[row].MissingNewline | side };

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

    private static string SingleFilePath(string pair) => GitPatchPath.TryReadRepeatedPath(pair) ?? pair;

    private static void ParseHunkHeader(string header, out int oldStart, out int newStart)
    {
        oldStart = 1;
        newStart = 1;
        // The payload after the closing @@ is a section title, not more
        // ranges. Sign-prefixed numbers inside it must not move displayed rows.
        var closing = header.IndexOf(" @@", 3, StringComparison.Ordinal);
        if (closing < 0) return;
        var ranges = header.AsSpan(3, closing - 3).Trim();
        var separator = ranges.IndexOf(' ');
        if (separator < 0) return;
        oldStart = ReadStart(ranges[..separator], '-');
        newStart = ReadStart(ranges[(separator + 1)..].TrimStart(), '+');

        static int ReadStart(ReadOnlySpan<char> range, char sign)
        {
            if (range.Length < 2 || range[0] != sign) return 1;
            var digits = range[1..];
            var comma = digits.IndexOf(',');
            if (comma >= 0) digits = digits[..comma];
            return int.TryParse(digits, out var value) ? value : 1;
        }
    }
}
