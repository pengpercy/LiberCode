using System.Globalization;
using System.Text;

namespace LiberCode.Core.Git;

public sealed record GitStageHunk(int Id, string Header, string Text);

/// <summary>Immutable, one-file text hunk selection from a byte-faithful Git patch.</summary>
internal sealed class GitStagePatch
{
    private sealed record Chunk(GitStageHunk Hunk, int NewRangeOffset, int NewRangeLength, int NewStart, int Delta);
    private readonly string _prefix;
    private readonly Chunk[] _chunks;

    private GitStagePatch(string prefix, Chunk[] chunks)
    {
        _prefix = prefix;
        _chunks = chunks;
        Hunks = Array.AsReadOnly(chunks.Select(chunk => chunk.Hunk).ToArray());
    }

    public IReadOnlyList<GitStageHunk> Hunks { get; }

    internal static GitStagePatch? Parse(string patch)
    {
        if (patch.Length > 256 * 1024) return null;
        var split = patch.Split('\n');
        if (split.Length > 2_000) return null;
        var first = Array.FindIndex(split, line => line.StartsWith("@@ ", StringComparison.Ordinal));
        // A selected text hunk must not implicitly stage a mode or path change.
        if (first != 4 || split.Length < 6 || split[^1].Length != 0 ||
            !split[0].StartsWith("diff --git ", StringComparison.Ordinal) ||
            !split[1].StartsWith("index ", StringComparison.Ordinal) ||
            !split[2].StartsWith("--- ", StringComparison.Ordinal) ||
            !split[3].StartsWith("+++ ", StringComparison.Ordinal)) return null;

        var chunks = new List<Chunk>();
        for (var i = first; i < split.Length - 1;)
        {
            if (chunks.Count >= 128) return null;
            var header = split[i++];
            if (!header.StartsWith("@@ -", StringComparison.Ordinal)) return null;
            var space = header.IndexOf(' ', 4);
            if (space < 0 || space + 1 >= header.Length || header[space + 1] != '+') return null;
            var next = header.IndexOf(" @@", space + 2, StringComparison.Ordinal);
            if (next < 0 || !Range(header.AsSpan(4, space - 4), out _, out var oldCount) ||
                !Range(header.AsSpan(space + 2, next - space - 2), out var newStart, out var newCount)) return null;
            var comma = header.IndexOf(',', space + 2, next - space - 2);
            var newRangeLength = (comma < 0 ? next : comma) - space - 2;
            var start = i;
            int removed = 0, added = 0, context = 0;
            for (; i < split.Length - 1 && !split[i].StartsWith("@@ ", StringComparison.Ordinal); i++)
            {
                var line = split[i];
                if (line.Length == 0) return null;
                switch (line[0])
                {
                    case '-': removed++; break;
                    case '+': added++; break;
                    case ' ': context++; break;
                    case '\\' when line == "\\ No newline at end of file": break;
                    default: return null;
                }
            }
            if (oldCount != removed + context || newCount != added + context || added + removed == 0) return null;
            // Keep the preview bounded without staging any text not shown to the user.
            if (i - start > 240) return null;
            var body = string.Join('\n', split.AsSpan(start, i - start).ToArray()) + "\n";
            if (body.Length > 64 * 1024) return null;
            chunks.Add(new(new(chunks.Count, header, body), space + 2, newRangeLength, newStart, newCount - oldCount));
        }
        return chunks.Count == 0 ? null : new(string.Join('\n', split.AsSpan(0, first).ToArray()) + "\n", chunks.ToArray());

        static bool Range(ReadOnlySpan<char> text, out int start, out int count)
        {
            var comma = text.IndexOf(',');
            count = 1;
            return int.TryParse(comma < 0 ? text : text[..comma], NumberStyles.None, CultureInfo.InvariantCulture, out start) &&
                (comma < 0 || int.TryParse(text[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out count));
        }
    }

    internal string? Select(IReadOnlyCollection<int> selected)
    {
        var ids = selected.ToHashSet();
        if (ids.Count == 0 || ids.Count != selected.Count || ids.Any(id => id < 0 || id >= _chunks.Length)) return null;
        var output = new StringBuilder(_prefix);
        var omittedDelta = 0;
        foreach (var chunk in _chunks)
        {
            if (!ids.Contains(chunk.Hunk.Id)) { omittedDelta += chunk.Delta; continue; }
            var relocated = chunk.NewStart - omittedDelta;
            if (relocated < 0) return null;
            var header = chunk.Hunk.Header;
            output.Append(header.AsSpan(0, chunk.NewRangeOffset)).Append(relocated.ToString(CultureInfo.InvariantCulture))
                .Append(header.AsSpan(chunk.NewRangeOffset + chunk.NewRangeLength)).Append('\n').Append(chunk.Hunk.Text);
        }
        return output.ToString();
    }
}
