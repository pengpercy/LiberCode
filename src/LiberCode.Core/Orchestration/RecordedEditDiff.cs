using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Orchestration;

/// <summary>Only a mounted activity can display these incomplete fragments; they are not a checkout comparison.</summary>
public sealed record RecordedTruncatedEditPreview(string? Patch, string? Before, string? After)
{
    public bool IsTruncated => true;
    public int DisplayCharacters => (Patch?.Length ?? 0) + (Before?.Length ?? 0) + (After?.Length ?? 0);
    public static RecordedTruncatedEditPreview? FromText(string workspace, string path, string? before,
        string? after, bool addedFile = false) =>
        RecordedEditDiff.FromTruncatedText(workspace, path, before, after, addedFile);
}

/// <summary>A display-only provider comparison, never a checkout patch or file capability.</summary>
public sealed class RecordedEditDiff
{
    private RecordedEditDiff(string patch, int added, int removed) => (Patch, Added, Removed) = (patch, added, removed);

    public string Patch { get; }
    public int Added { get; }
    public int Removed { get; }

    public bool IsWholeFile { get; private init; }
    public const int MaximumFileCharacters = 16 * 1024;
    private const int MaximumFileLines = 160;
    private const string TransportSuffix = "\n… output truncated for transport";

    public static bool CanDisplayWholeFile(string content) => SafeText(content, allowInteriorTransportText: false);

    private static bool SafeText(string content, bool allowInteriorTransportText)
    {
        if (content.Length > MaximumFileCharacters || content.Contains('\0') ||
            content.StartsWith(TimelineToolOutput.TruncationMarker, StringComparison.Ordinal) ||
            !allowInteriorTransportText && Incomplete(content)) return false;
        var lines = content.Length == 0 || content.EndsWith('\n') ? 0 : 1;
        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (c == '\n')
            {
                if (++lines > MaximumFileLines) return false;
            }
            else if (c == '\r')
            {
                if (i + 1 == content.Length || content[i + 1] != '\n') return false;
            }
            else if (char.IsSurrogate(c))
            {
                if (!char.IsSurrogatePair(content, i)) return false;
                i++;
            }
            else if (char.IsControl(c) && c != '\t') return false;
        }
        return true;
    }

    // Codex add/delete diff fields contain raw file text, even when that text
    // is itself a patch. Only the typed operation decides which side is absent.
    public static RecordedEditDiff? FromWholeFile(string workspace, string path, string content, bool added) =>
        CanDisplayWholeFile(content) && DisplayPath(workspace, path) is { } label
            ? BuildWholeFilePatch(label, content, added) : null;

    private static RecordedEditDiff BuildWholeFilePatch(string label, string content, bool added)
    {
        var oldName = Quoted("a/" + label);
        var newName = Quoted("b/" + label);
        var patch = new StringBuilder().Append("diff --git ").Append(oldName).Append(' ').Append(newName)
            .Append("\n--- ").Append(added ? "/dev/null" : oldName)
            .Append("\n+++ ").Append(added ? newName : "/dev/null").Append('\n');

        // Empty files have headers only: no synthetic blank line or invented mode.
        var count = 0;
        if (content.Length > 0)
        {
            var lines = content.Split('\n');
            var terminated = content.EndsWith('\n');
            count = lines.Length - (terminated ? 1 : 0);
            var range = FormattableString.Invariant($"1,{count}");
            patch.Append("@@ -").Append(added ? "0,0" : range).Append(" +").Append(added ? range : "0,0").Append(" @@\n");
            for (var i = 0; i < count; i++) patch.Append(added ? '+' : '-').Append(lines[i]).Append('\n');
            if (!terminated) patch.Append("\\ No newline at end of file\n");
        }
        return new(patch.ToString(), added ? count : 0, added ? 0 : count) { IsWholeFile = true };
    }

    public static bool CanDisplayTruncatedAdd(string content) =>
        content.Length <= MaximumFileCharacters && StripTransportSuffix(content) is { Length: > 0 } prefix &&
        SafeText(prefix, allowInteriorTransportText: true);

    internal static RecordedTruncatedEditPreview? FromTruncatedText(string workspace, string path, string? before,
        string? after, bool addedFile)
    {
        if (DisplayPath(workspace, path) is not { } label ||
            before?.Length > MaximumFileCharacters || after?.Length > MaximumFileCharacters) return null;
        var beforePrefix = StripTransportSuffix(before);
        var afterPrefix = StripTransportSuffix(after);
        if (beforePrefix is null && afterPrefix is null) return null;
        var left = beforePrefix ?? before;
        var right = afterPrefix ?? after;
        if (left is not null && !SafeText(left, allowInteriorTransportText: true) ||
            right is not null && !SafeText(right, allowInteriorTransportText: true)) return null;
        if (addedFile)
        {
            // Only a typed addition can show a patch, and its preview is not
            // a complete file, even if the visible prefix is a valid patch body.
            return before is null && afterPrefix is { Length: > 0 }
                ? new(BuildWholeFilePatch(label, afterPrefix, added: true).Patch, null, null) : null;
        }
        return new(null, left, right);
    }

    private static string? StripTransportSuffix(string? text) =>
        text is not null && text.EndsWith(TransportSuffix, StringComparison.Ordinal)
            ? text[..^TransportSuffix.Length] : null;

    private static string Quoted(string side)
    {
        var token = GitPatchPath.Quote(side);
        return token.StartsWith('"') ? token : '"' + token + '"';
    }

    // A completed Codex update supplies just the recorded hunk(s). Never
    // infer another filename from their payload or count an incomplete hunk.
    public static RecordedEditDiff? FromHunks(string workspace, string path, string? movedTo, string hunks)
    {
        if (!CanDisplayWholeFile(hunks) || DisplayPath(workspace, path) is not { } source ||
            DisplayPath(workspace, movedTo ?? path) is not { } destination) return null;
        var lines = hunks.Split('\n');
        var end = lines.Length - (hunks.EndsWith('\n') ? 1 : 0);
        int added = 0, removed = 0, oldEnd = 0, newEnd = 0;
        for (var i = 0; i < end;)
        {
            if (!GitReviewSnapshot.TryReadHunk(lines[i++].TrimEnd('\r'), out var left, out var right)) return null;
            // A zero-length side names the line preceding the insertion.
            var oldOffset = left.Count == 0 ? left.Start : left.Start - 1;
            var newOffset = right.Count == 0 ? right.Start : right.Start - 1;
            if (oldOffset < oldEnd || newOffset < newEnd || oldOffset - oldEnd != newOffset - newEnd) return null;
            oldEnd = oldOffset + left.Count;
            newEnd = newOffset + right.Count;
            int before = left.Count, after = right.Count, previous = added + removed;
            var sawEnd = false;
            while (before > 0 || after > 0)
            {
                if (i >= end || lines[i].Length == 0) return null;
                var marker = lines[i++][0];
                if (marker is not (' ' or '+' or '-')) return null;
                if (marker != '+') before--;
                if (marker != '-') after--;
                if (before < 0 || after < 0) return null;
                if (marker == '+') added++;
                if (marker == '-') removed++;
                if (i < end && lines[i].TrimEnd('\r') == "\\ No newline at end of file")
                {
                    if (marker != '+' && before > 0 || marker != '-' && after > 0) return null;
                    sawEnd = true;
                    i++;
                }
            }
            if (added + removed == previous || sawEnd && i != end) return null;
        }
        if (added + removed == 0) return null;
        var oldName = Quoted("a/" + source);
        var newName = Quoted("b/" + destination);
        return new($"diff --git {oldName} {newName}\n--- {oldName}\n+++ {newName}\n{hunks}", added, removed);
    }

    private static string? DisplayPath(string workspace, string path)
    {
        if (path.Length is 0 or > TimelineToolOutput.MaximumPathCharacters ||
            path.Split('/', '\\').Contains("..") || path.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') ||
            WorkspaceFilePreviewRoute.Resolve(path, workspace, [workspace]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } full }) return null;
        // Pure lexical display normalization: do not probe, open or create either path.
        var label = Path.GetRelativePath(workspace, full).Replace(Path.DirectorySeparatorChar, '/');
        return label.Length <= TimelineToolOutput.MaximumPathCharacters ? label : null;
    }

    public static RecordedEditDiff? FromSnippets(string workspace, string path, string? before, string? after)
    {
        if (before is not { Length: > 0 and <= 16384 } || after is not { Length: > 0 and <= 16384 } ||
            before == after || Incomplete(before) || Incomplete(after) ||
            DisplayPath(workspace, path) is not { } label) return null;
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
