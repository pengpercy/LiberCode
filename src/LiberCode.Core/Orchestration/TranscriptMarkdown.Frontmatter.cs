// Native equivalent of T3 markdownFrontmatter at 15a3ce8; see docs/test-parity/t3-license.txt.
namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public static string MaskMarkdownFrontmatter(string source, CancellationToken cancellation = default) =>
        MaskMarkdownFrontmatter(source, out _, cancellation);

    public static string MaskMarkdownFrontmatter(string source, out int maskedEnd, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        maskedEnd = 0;
        var start = source.Length > 0 && source[0] == '\uFEFF' ? 1 : 0;
        // Ordinary messages do not need their first line scanned.
        if (!source.AsSpan(start).StartsWith("---", StringComparison.Ordinal)) return source;
        var first = source.AsSpan(start).IndexOfAny('\r', '\n');
        if (first < 0 || !source.AsSpan(start, first).TrimEnd(" \t").SequenceEqual("---")) return source;
        var row = AfterFrontmatterBreak(source, start + first);
        while (row < source.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var next = source.AsSpan(row).IndexOfAny('\r', '\n');
            var end = next < 0 ? source.Length : row + next;
            var line = source.AsSpan(row, end - row).TrimEnd(" \t");
            if (line.SequenceEqual("---") || line.SequenceEqual("..."))
            {
                maskedEnd = end;
                return string.Create(source.Length, (Source: source, MaskEnd: end), static (destination, state) =>
                {
                    var raw = state.Source.AsSpan();
                    raw.CopyTo(destination);
                    for (var index = 0; index < state.MaskEnd; index++)
                        if (raw[index] is not ('\r' or '\n')) destination[index] = ' ';
                });
            }
            if (next < 0) break;
            row = AfterFrontmatterBreak(source, end);
        }
        return source;
    }

    private static int AfterFrontmatterBreak(string source, int at) =>
        source[at] == '\r' && at + 1 < source.Length && source[at + 1] == '\n' ? at + 2 : at + 1;
}
