using System.Globalization;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

/// <summary>A gap between two unchanged hunk edges, in current-file coordinates.</summary>
public sealed record GitDiffContextGap(int BeforeIndex, int FirstLine, int Count)
{
    // Bound the combined review even with every available interval expanded.
    private const int MaximumRows = 250;

    public static IReadOnlyList<GitDiffContextGap> Find(GitFileDiffEntry entry)
    {
        if (entry.Status != "M" || entry.IsBinary || entry.IsGitLink || entry.PathIsWorkingDirectoryRelative ||
            entry.LineCountsUnavailable || entry.OmitsDisplayedLines || entry.Lines.Count >= MaximumRows) return [];

        var remaining = MaximumRows - entry.Lines.Count;
        var gaps = new List<GitDiffContextGap>();
        var added = 0;
        var removed = 0;
        var lastNew = 0;
        var lastOldRemoval = 0;
        for (var i = 0; i < entry.Lines.Count; i++)
        {
            var row = entry.Lines[i];
            if (!int.TryParse(row.LineNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                number < 1) return [];
            if (row.Marker == "-")
            {
                if (number <= lastOldRemoval) return [];
                lastOldRemoval = number;
                removed++;
                continue;
            }
            if (row.Marker is not ("+" or " ") || number <= lastNew) return [];
            var missing = number - lastNew - 1;
            if (row.Marker == " " && i > 0 && entry.Lines[i - 1].Marker == " " &&
                missing > 0 && missing <= remaining && (added > 0 || removed > 0) &&
                (added < entry.AddedLines || removed < entry.RemovedLines))
            {
                gaps.Add(new(i - 1, lastNew + 1, missing));
                remaining -= missing;
            }
            if (row.Marker == "+") added++;
            lastNew = number;
        }
        return added == entry.AddedLines && removed == entry.RemovedLines ? gaps : [];
    }

    public IReadOnlyList<GitFileDiffLine>? Read(GitFileDiffEntry entry, GitDiffFileVersions versions)
    {
        if (!Find(entry).Contains(this) || !GitDiffFullSourceIdentity.Matches(versions, entry.Lines,
                entry.RemovedLines, entry.AddedLines)) return null;
        var current = PreviewTextDecoder.SplitSourceLines(versions.NewContents);
        var length = current[^1].Length == 0 ? current.Length - 1 : current.Length;
        // Validate the two displayed edges, not just the edited lines. Never infer old coordinates
        // from the current ones: prior hunks may have shifted line numbers.
        if (FirstLine + Count > length || current[FirstLine - 2] != entry.Lines[BeforeIndex].Content ||
            current[FirstLine + Count - 1] != entry.Lines[BeforeIndex + 1].Content) return null;
        var result = new GitFileDiffLine[Count];
        for (var i = 0; i < Count; i++)
            result[i] = new((FirstLine + i).ToString(CultureInfo.InvariantCulture), " ", current[FirstLine + i - 1]);
        return result;
    }
}
