namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    // Only a literal divider between separated, already-authored paragraphs.
    // A possible Setext underline, frontmatter, or list line is not a divider.
    public static bool IsPlainThematicDivider(string[] lines, int index) =>
        index > 0 && index < lines.Length - 1 && lines[index] == "---" &&
        string.IsNullOrWhiteSpace(lines[index - 1]) && string.IsNullOrWhiteSpace(lines[index + 1]);
}
