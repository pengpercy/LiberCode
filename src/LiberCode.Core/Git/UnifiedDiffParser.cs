namespace LiberCode.Core.Git;

public sealed record ParsedDiffLine(string LineNumber, string Prefix, string Content);

public static class UnifiedDiffParser
{
    public static IReadOnlyList<ParsedDiffLine> Parse(string unifiedDiff, int maxLines = 400)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff))
            return [];

        var result = new List<ParsedDiffLine>();
        var oldLine = 0;
        var newLine = 0;

        foreach (var raw in unifiedDiff.Split('\n'))
        {
            if (result.Count >= maxLines)
                break;

            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git", StringComparison.Ordinal) ||
                line.StartsWith("index ", StringComparison.Ordinal) ||
                line.StartsWith("--- ", StringComparison.Ordinal) ||
                line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                ParseHunkHeader(line, out oldLine, out newLine);
                continue;
            }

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
