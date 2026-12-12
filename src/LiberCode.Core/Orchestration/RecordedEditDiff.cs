using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Orchestration;

/// <summary>A display-only comparison of two complete snippets, never a checkout patch or file capability.</summary>
public sealed class RecordedEditDiff
{
    private RecordedEditDiff(string patch, int added, int removed) => (Patch, Added, Removed) = (patch, added, removed);

    public string Patch { get; }
    public int Added { get; }
    public int Removed { get; }

    public static RecordedEditDiff? FromSnippets(string workspace, string path, string? before, string? after)
    {
        if (before is not { Length: > 0 and <= 16384 } || after is not { Length: > 0 and <= 16384 } ||
            before == after || Incomplete(before) || Incomplete(after) ||
            path.Length is 0 or > TimelineToolOutput.MaximumPathCharacters ||
            path.Split('/', '\\').Contains("..") || path.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') ||
            WorkspaceFilePreviewRoute.Resolve(path, workspace, [workspace]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } full }) return null;
        // Pure lexical display normalization: do not probe, open or create either path.
        var label = Path.GetRelativePath(workspace, full).Replace(Path.DirectorySeparatorChar, '/');
        if (label.Length > TimelineToolOutput.MaximumPathCharacters) return null;
        var left = Lines(before);
        var right = Lines(after);
        if (left.Length is 0 or > 160 || right.Length is 0 or > 160 || left.SequenceEqual(right)) return null;

        // Limit the LCS to 25,600 cells. Keep duplicate lines and genuinely
        // unchanged context rather than treating two snippets as a full rewrite.
        var common = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; --i)
        for (var j = right.Length - 1; j >= 0; --j)
            common[i, j] = left[i] == right[j] ? 1 + common[i + 1, j + 1] :
                Math.Max(common[i + 1, j], common[i, j + 1]);

        var text = new StringBuilder().Append("--- a/").Append(label).Append("\n+++ b/").Append(label)
            .Append(FormattableString.Invariant($"\n@@ -1,{left.Length} +1,{right.Length} @@\n"));
        var a = 0;
        var b = 0;
        while (a < left.Length || b < right.Length)
        {
            if (a < left.Length && b < right.Length && left[a] == right[b])
            {
                text.Append(' ').Append(left[a++]);
                b++;
            }
            else if (b == right.Length || a < left.Length && common[a + 1, b] >= common[a, b + 1])
                text.Append('-').Append(left[a++]);
            else
                text.Append('+').Append(right[b++]);
            text.Append('\n');
        }
        return new(text.ToString(), right.Length - common[0, 0], left.Length - common[0, 0]);
    }

    private static bool Incomplete(string value) => value.Contains('\0') ||
        value.StartsWith(TimelineToolOutput.TruncationMarker, StringComparison.Ordinal) ||
        value.Contains("… output truncated for transport", StringComparison.Ordinal);

    private static string[] Lines(string value)
    {
        var lines = TranscriptMarkdown.SplitLines(value);
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }
}
