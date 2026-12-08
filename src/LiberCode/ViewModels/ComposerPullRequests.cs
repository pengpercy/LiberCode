using System.Globalization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using static LiberCode.Core.Orchestration.ComposerPullRequestMatches;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ComposerPullRequestScope(string ProjectId, string Checkout, Repository Repo);
    private sealed record ComposerPullRequestSnapshot(ComposerPullRequestScope Scope, IReadOnlyList<Candidate> Items);
    private sealed record ComposerDraftPullRequests(string Context, long Visit, ComposerPullRequestScope Scope, List<Candidate> Linked);
    private ComposerPullRequestSnapshot? _composerPullRequestSnapshot;
    private ComposerDraftPullRequests? _composerDraftPullRequests;

    // Receives only the already-open inspector's approved read-only route.
    // Neither provider text nor a pasted link can add a repository or grant access.
    private void RememberComposerPullRequests(string checkout, string? verifiedRepository, IReadOnlyList<PullRequestDetail> items)
    {
        _composerPullRequestSnapshot = CurrentProject is { IsArchived: false, IsRemote: false } project &&
            Path.IsPathFullyQualified(checkout) && ProjectWorkspace.PathComparer.Equals(checkout, InspectorWorkingDirectory) &&
            Repository.FromVerifiedRoute(verifiedRepository) is { } repo
            ? new(new(project.Id, checkout, repo), items.Select(item => FromRepositorySnapshot(repo, item)).OfType<Candidate>().ToArray())
            : null;
        if (_composerTrigger is { Prefix: '#' } trigger && _suggestionText == ComposerText)
            ShowComposerPullRequestSuggestions(trigger);
    }

    private ComposerPullRequestSnapshot? CurrentComposerPullRequests() =>
        CurrentProject is { IsArchived: false, IsRemote: false } project &&
        _composerPullRequestSnapshot is { } snapshot && snapshot.Scope.ProjectId == project.Id &&
        ProjectWorkspace.PathComparer.Equals(snapshot.Scope.Checkout, InspectorWorkingDirectory) ? snapshot : null;

    private ComposerDraftPullRequests? CurrentLinkedComposerPullRequests(ComposerPullRequestScope scope)
    {
        if (_composerDraftPullRequests is not { } draft || draft.Context != ComposerContextId ||
            draft.Visit != _composerDraftVisit || draft.Scope.ProjectId != scope.ProjectId ||
            !ProjectWorkspace.PathComparer.Equals(draft.Scope.Checkout, scope.Checkout) || draft.Scope.Repo != scope.Repo)
        {
            _composerDraftPullRequests = null;
            return null;
        }
        return draft;
    }

    private void PruneComposerDraftPullRequests(string text)
    {
        if (_composerDraftPullRequests is not { } draft) return;
        if (draft.Context != ComposerContextId || draft.Visit != _composerDraftVisit)
        {
            _composerDraftPullRequests = null;
            return;
        }
        draft.Linked.RemoveAll(candidate => !text.Contains(candidate.Markdown, StringComparison.Ordinal));
    }

    private void ShowComposerPullRequestSuggestions(ComposerTrigger trigger)
    {
        if (CurrentComposerPullRequests() is not { } snapshot)
        {
            ChangeSuggestions([]);
            IsComposerMenuOpen = false;
            return;
        }
        var linked = CurrentLinkedComposerPullRequests(snapshot.Scope)?.Linked;
        var suggestions = Rank(snapshot.Scope.Repo, snapshot.Items, linked is null ? [] : linked, trigger.Query)
            .Select(item => new ComposerSuggestion("#" + item.Key.Number.ToString(CultureInfo.InvariantCulture),
                item.Title, item.Markdown, "GitPullRequestIcon")).ToArray();
        ChangeSuggestions(suggestions);
        IsComposerMenuOpen = suggestions.Length > 0;
    }

    private int ApplyComposerPullRequestSuggestion(ComposerSuggestion item, ComposerTrigger trigger)
    {
        if (!ComposerSuggestions.Any(candidate => ReferenceEquals(candidate, item)) ||
            CurrentComposerPullRequests() is not { } snapshot)
        {
            DismissComposerSuggestions();
            return _composerCaret;
        }
        var linked = CurrentLinkedComposerPullRequests(snapshot.Scope);
        var selected = Rank(snapshot.Scope.Repo, snapshot.Items, linked is null ? [] : linked.Linked, trigger.Query)
            .FirstOrDefault(candidate => candidate.Markdown == item.InsertText);
        if (selected is null)
        {
            DismissComposerSuggestions();
            return _composerCaret;
        }
        var prefix = ComposerText[..trigger.Start];
        var suffix = ComposerText[trigger.End..];
        var separator = suffix.StartsWith(' ') || suffix.StartsWith('\t') ? "" : " ";
        DismissComposerSuggestions();
        ComposerText = prefix + selected.Markdown + separator + suffix;
        if (ComposerContextId is { } context)
        {
            var draft = linked ?? new(context, _composerDraftVisit, snapshot.Scope, []);
            if (draft.Linked.Count < 25 && !draft.Linked.Any(candidate => candidate.Key == selected.Key))
                draft.Linked.Add(selected);
            _composerDraftPullRequests = draft;
        }
        return prefix.Length + selected.Markdown.Length + 1;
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
