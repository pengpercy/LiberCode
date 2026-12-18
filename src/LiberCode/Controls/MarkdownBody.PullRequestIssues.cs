using Avalonia;
using LiberCode.Core.Integrations;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<PullRequestDetail?> PullRequestDescriptionProperty =
        AvaloniaProperty.Register<MarkdownBody, PullRequestDetail?>(nameof(PullRequestDescription));

    public PullRequestDetail? PullRequestDescription
    {
        get => GetValue(PullRequestDescriptionProperty);
        set => SetValue(PullRequestDescriptionProperty, value);
    }

    private PullRequestDetail? _renderedPullRequestDescription;

    private bool TryReadPullRequestIssue(string text, int start, out int end, out Uri issue)
    {
        end = start;
        issue = null!;
        if (text[start] != '#' || PullRequestDescription?.IssueReferenceRepository is not { } repository ||
            start + 1 >= text.Length || text[start + 1] is < '1' or > '9' ||
            (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not ('(' or '[')))
            return false;

        var index = start + 2;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            if (index - start > 10) return false;
            index++;
        }
        if (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not ('.' or ',' or ')' or ']' or ':' or ';' or '!' or '?'))
            return false;
        if (!Uri.TryCreate(repository, "issues/" + text[(start + 1)..index], out var target)) return false;
        issue = target;
        end = index;
        return true;
    }
}
