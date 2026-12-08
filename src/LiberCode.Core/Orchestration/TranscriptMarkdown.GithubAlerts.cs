// Adapted from T3 Code markdownGithubAlerts at 15a3ce8; see docs/test-parity/t3-license.txt.
using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public enum GithubAlertKind { Note, Tip, Important, Warning, Caution }
    public sealed record GithubAlertBlock(string Text, int HeadingLevel = 0, bool Literal = false);
    public sealed record GithubAlert(GithubAlertKind Kind, IReadOnlyList<GithubAlertBlock> Blocks);

    public static bool IsGithubAlertStart(string[] lines, int index) => GithubAlertKindAt(lines, index).HasValue;

    private static GithubAlertKind? GithubAlertKindAt(string[] lines, int index)
    {
        if ((uint)index >= (uint)lines.Length) return null;
        var candidate = lines[index].AsSpan();
        if (ReadQuotePrefixes(ref candidate, maximumDepth: 1) == 0 || !candidate.StartsWith("[!", StringComparison.Ordinal)) return null;
        if (index > 0)
        {
            var prior = lines[index - 1].AsSpan();
            if (ReadQuotePrefixes(ref prior, maximumDepth: 1) != 0) return null;
        }
        candidate = candidate.TrimEnd(" \t");
        if (candidate.Equals("[!NOTE]", StringComparison.OrdinalIgnoreCase)) return GithubAlertKind.Note;
        if (candidate.Equals("[!TIP]", StringComparison.OrdinalIgnoreCase)) return GithubAlertKind.Tip;
        if (candidate.Equals("[!IMPORTANT]", StringComparison.OrdinalIgnoreCase)) return GithubAlertKind.Important;
        if (candidate.Equals("[!WARNING]", StringComparison.OrdinalIgnoreCase)) return GithubAlertKind.Warning;
        if (candidate.Equals("[!CAUTION]", StringComparison.OrdinalIgnoreCase)) return GithubAlertKind.Caution;
        return null;
    }

    public static GithubAlert? ReadGithubAlert(string[] lines, ref int index, CancellationToken cancellation = default)
    {
        if (GithubAlertKindAt(lines, index) is not { } kind) return null;
        cancellation.ThrowIfCancellationRequested();
        var blocks = new List<GithubAlertBlock>();
        var paragraph = new StringBuilder();
        (CodeFence Fence, StringBuilder Text, int Lines)? code = null;
        for (index++; index < lines.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = lines[index].AsSpan();
            if (ReadQuotePrefixes(ref line, maximumDepth: 1) == 0) break;
            if (code is { } inside)
            {
                if (IsClosingFence(line, inside.Fence)) FinishCode();
                else
                {
                    if (inside.Lines > 0) inside.Text.Append('\n');
                    inside.Text.Append(line);
                    code = (inside.Fence, inside.Text, inside.Lines + 1);
                }
                continue;
            }
            if (ReadFence(line) is { } opener)
            {
                FinishParagraph();
                code = (opener, new StringBuilder(), 0);
                continue;
            }
            var text = line.Trim().ToString();
            if (text.Length == 0) { FinishParagraph(); continue; }
            var level = HeadingLevel(text);
            if (level != 0)
            {
                FinishParagraph();
                blocks.Add(new(text[(level + 1)..], level));
                continue;
            }
            if (paragraph.Length > 0) paragraph.Append('\n');
            paragraph.Append(text);
        }
        FinishParagraph();
        FinishCode();
        return new(kind, blocks.ToArray());

        void FinishParagraph()
        {
            if (paragraph.Length == 0) return;
            blocks.Add(new(paragraph.ToString()));
            paragraph.Clear();
        }
        void FinishCode()
        {
            if (code is not { } inside) return;
            blocks.Add(new(inside.Text.ToString(), Literal: true));
            code = null;
        }
    }
}
