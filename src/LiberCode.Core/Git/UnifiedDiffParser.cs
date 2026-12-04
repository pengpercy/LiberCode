namespace LiberCode.Core.Git;

public enum ParsedDiffLineKind { Source, Rename, Binary }

public sealed record ParsedDiffLine(string LineNumber, string Prefix, string Content,
    ParsedDiffLineKind Kind = ParsedDiffLineKind.Source, string? PreviousPath = null);

public static class UnifiedDiffParser
{
    public static IReadOnlyList<ParsedDiffLine> Parse(string unifiedDiff, int maxLines = 400)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff))
            return [];

        var result = new List<ParsedDiffLine>();
        var oldLine = 0;
        var newLine = 0;
        var inHunk = false;
        string? renameFrom = null;
        string? filePaths = null;

        foreach (var raw in unifiedDiff.Split('\n'))
        {
            if (result.Count >= maxLines)
                break;

            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                inHunk = false;
                renameFrom = null;
                filePaths = line["diff --git ".Length..];
                continue;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                ParseHunkHeader(line, out oldLine, out newLine);
                inHunk = true;
                continue;
            }

            if (!inHunk)
            {
                if (line.StartsWith("rename from ", StringComparison.Ordinal))
                    renameFrom = line["rename from ".Length..];
                else if (renameFrom is not null && line.StartsWith("rename to ", StringComparison.Ordinal))
                {
                    result.Add(new("", "", line["rename to ".Length..], ParsedDiffLineKind.Rename, renameFrom));
                    renameFrom = null;
                }
                else if (line.StartsWith("Binary files ", StringComparison.Ordinal) && line.EndsWith(" differ", StringComparison.Ordinal))
                {
                    result.Add(new("", "", line["Binary files ".Length..^" differ".Length], ParsedDiffLineKind.Binary));
                }
                else if (line == "GIT binary patch")
                {
                    // The encoded binary patch is not source text. Show only its file context.
                    result.Add(new("", "", filePaths ?? "", ParsedDiffLineKind.Binary));
                }
                continue;
            }

            // Inside a hunk "--- " and "+++ " are ordinary changed text,
            // not the file headers with those same prefixes.
            if (line.StartsWith('+'))
            {
                result.Add(new ParsedDiffLine(newLine.ToString(), "+", line[1..]));
                newLine++;
            }
            else if (line.StartsWith('-'))
            {
                result.Add(new ParsedDiffLine(oldLine.ToString(), "-", line[1..]));
                oldLine++;
            }
            else if (line.StartsWith(' '))
            {
                result.Add(new ParsedDiffLine(newLine.ToString(), " ", line[1..]));
                oldLine++;
                newLine++;
            }
        }

        return result;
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
