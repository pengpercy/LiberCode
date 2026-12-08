using System.Globalization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ComposerPullRequestSnapshot(string ProjectId, string Checkout, IReadOnlyList<PullRequestDetail> Items);
    private ComposerPullRequestSnapshot? _composerPullRequestSnapshot;

    // Consumes only results from the already-open PR inspector. A trigger must
    // never perform a network call, guess repository scope, or open a link.
    private void RememberComposerPullRequests(string checkout, IReadOnlyList<PullRequestDetail> items)
    {
        _composerPullRequestSnapshot = CurrentProject is { IsArchived: false, IsRemote: false } project &&
            Path.IsPathFullyQualified(checkout) && ProjectWorkspace.PathComparer.Equals(checkout, InspectorWorkingDirectory)
            ? new(project.Id, checkout, items.ToArray()) : null;
        if (_composerTrigger is { Prefix: '#' } trigger && _suggestionText == ComposerText)
            ShowComposerPullRequestSuggestions(trigger);
    }

    private ComposerPullRequestSnapshot? CurrentComposerPullRequests() =>
        CurrentProject is { IsArchived: false, IsRemote: false } project &&
        _composerPullRequestSnapshot is { } snapshot && snapshot.ProjectId == project.Id &&
        ProjectWorkspace.PathComparer.Equals(snapshot.Checkout, InspectorWorkingDirectory) ? snapshot : null;

    private void ShowComposerPullRequestSuggestions(ComposerTrigger trigger)
    {
        if (CurrentComposerPullRequests() is not { } snapshot)
        {
            ChangeSuggestions([]);
            IsComposerMenuOpen = false;
            return;
        }
        var suggestions = snapshot.Items.Where(item => item.Number > 0 && ComposerPullRequestLink(item) is not null)
            .Where(item => trigger.Query.All(char.IsAsciiDigit)
                ? item.Number.ToString(CultureInfo.InvariantCulture).StartsWith(trigger.Query, StringComparison.Ordinal)
                : item.Title.Contains(trigger.Query, StringComparison.OrdinalIgnoreCase) ||
                    item.HeadRefName.Contains(trigger.Query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.Number.ToString(CultureInfo.InvariantCulture) == trigger.Query)
            .DistinctBy(item => item.Number)
            .Take(25)
            .Select(item => new ComposerSuggestion("#" + item.Number.ToString(CultureInfo.InvariantCulture), item.Title,
                ComposerPullRequestLink(item)!, "GitPullRequestIcon"))
            .ToArray();
        ChangeSuggestions(suggestions);
        IsComposerMenuOpen = suggestions.Length > 0;
    }

    private int ApplyComposerPullRequestSuggestion(ComposerSuggestion item, ComposerTrigger trigger)
    {
        if (!ComposerSuggestions.Any(candidate => ReferenceEquals(candidate, item)) ||
            CurrentComposerPullRequests() is not { } snapshot ||
            !snapshot.Items.Any(candidate => ComposerPullRequestLink(candidate) == item.InsertText))
        {
            DismissComposerSuggestions();
            return _composerCaret;
        }
        var prefix = ComposerText[..trigger.Start];
        var suffix = ComposerText[trigger.End..];
        if (suffix.StartsWith(' ')) suffix = suffix[1..];
        DismissComposerSuggestions();
        ComposerText = prefix + item.InsertText + " " + suffix;
        return prefix.Length + item.InsertText.Length + 1;
    }

    private static string? ComposerPullRequestLink(PullRequestDetail item)
    {
        if (!ChatWebUrls.TryCreate(item.Url, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length > 0 || !url.IsDefaultPort || url.Fragment.Length > 0 || url.Query.Length > 0)
            return null;
        var number = item.Number.ToString(CultureInfo.InvariantCulture);
        var path = url.AbsolutePath.Trim('/').Split('/');
        if (path is not [var owner, var repository, "pull", var leaf] || leaf != number ||
            !string.Equals(owner + "/" + repository, item.Repository, StringComparison.OrdinalIgnoreCase) ||
            (owner + repository).Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')) ||
            item.Url.IndexOfAny(['(', ')']) >= 0) return null;
        return $"[#{number}]({url.AbsoluteUri})";
    }

    // Preserve a user-sized side draft and never call its Send command here.
    private bool TryPrepareSideChatComposer(string originalText)
    {
        if (!ComposerTriggerDetection.TryParseSideChat(originalText, out var prompt)) return false;
        if (!IsSideReplyAvailable)
        {
            AttachmentFeedback = UiText.T("没有可写的侧聊。草稿已保留。");
            return true;
        }
        if (Attachments.Count != 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("侧聊不接收此草稿中的附件或引用。草稿已保留。");
            return true;
        }
        SelectInspectorTab("Side Thread");
        if (SideReply.Length > 0)
        {
            AttachmentFeedback = UiText.T("侧聊已有草稿。两份草稿均已保留。");
            return true;
        }
        SideReply = prompt;
        AttachmentFeedback = "";
        ComposerText = "";
        DismissComposerSuggestions();
        return true;
    }
}
