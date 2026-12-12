using System.Globalization;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public static class GitDiffFullSourceIdentity
{
    /// <summary>Verify that removing the exact reviewed edit rows leaves identical unchanged text on both sides.</summary>
    public static bool Matches(GitDiffFileVersions versions, IReadOnlyList<GitFileDiffLine> rows,
        int expectedRemovals, int expectedAdditions)
    {
        var oldLines = PreviewTextDecoder.SplitSourceLines(versions.OldContents);
        var newLines = PreviewTextDecoder.SplitSourceLines(versions.NewContents);
        var oldLength = LogicalLength(oldLines);
        var newLength = LogicalLength(newLines);
        var deletions = new HashSet<int>();
        var additions = new HashSet<int>();
        foreach (var row in rows)
        {
            if (row.Marker is not ("-" or "+")) continue;
            var removed = row.Marker == "-";
            var side = removed ? oldLines : newLines;
            var limit = removed ? oldLength : newLength;
            var edited = removed ? deletions : additions;
            if (!int.TryParse(row.LineNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index < 1 || index > limit || !edited.Add(index - 1))
                return false;
            var expected = row.Content.AsSpan();
            if (index == 1 && !side[0].StartsWith('\uFEFF') && expected.StartsWith("\uFEFF".AsSpan()))
                expected = expected[1..]; // the existing full preview strips a leading UTF-8 BOM
            if (!expected.SequenceEqual(side[index - 1].AsSpan())) return false;
        }
        if (deletions.Count != expectedRemovals || additions.Count != expectedAdditions) return false;

        var a = 0;
        var b = 0;
        while (true)
        {
            while (a < oldLength && deletions.Contains(a)) a++;
            while (b < newLength && additions.Contains(b)) b++;
            if (a == oldLength || b == newLength)
            {
                if (a != oldLength || b != newLength) return false;
                // If the last lines are both unchanged, EOF newline changes
                // cannot be silently accepted just because splitting drops one.
                return deletions.Contains(oldLength - 1) || additions.Contains(newLength - 1) ||
                    (oldLines[^1].Length == 0) == (newLines[^1].Length == 0);
            }
            if (!string.Equals(oldLines[a++], newLines[b++], StringComparison.Ordinal)) return false;
        }

        static int LogicalLength(string[] lines) => lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
    }
}
