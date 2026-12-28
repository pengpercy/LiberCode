using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using static LiberCode.Core.Orchestration.ComposerPullRequestMatches;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // An in-process grant, not a PR URL or backend authorization. The actual
    // mounted source window owns the sole receipt; replacing the loaded list,
    // selecting another route, or retiring the drag revokes it.
    internal sealed record PullRequestComposerDrag(string Token, object Window, PullRequestItemViewModel Row,
        InspectorReviewDraftSource Source, string Context, long Visit, long ViewEpoch, object Snapshot, Candidate Candidate);
    private PullRequestComposerDrag? _pullRequestComposerDrag;
    private bool _pullRequestComposerDropReceived;

    internal PullRequestComposerDrag? BeginPullRequestComposerDrag(PullRequestItemViewModel row,
        InspectorReviewDraftSource source, object window, long visit)
    {
        if (_pullRequestComposerDrag is not null || visit != ComposerDraftVisit ||
            ComposerContextId is not { } context ||
            !TryOwnLoadedPullRequestDrag(row, source, out var snapshot, out var candidate)) return null;
        var grant = new PullRequestComposerDrag(Guid.NewGuid().ToString("N"), window, row, source,
            context, visit, _pullRequestNumberViewEpoch, snapshot, candidate);
        _pullRequestComposerDrag = grant;
        _pullRequestComposerDropReceived = false;
        return grant;
    }

    private bool TryOwnLoadedPullRequestDrag(PullRequestItemViewModel row, InspectorReviewDraftSource source,
        out ComposerPullRequestSnapshot snapshot, out Candidate candidate)
    {
        snapshot = null!;
        candidate = null!;
        if (IsStaticPreview || IsImportedPreview || IsOrchestrationClosing || IsScheduledWorker ||
            _showingOfflinePullRequestList || !CanWriteMainConversation ||
            IsOverlayOpen || IsSettingsOpen || IsModelPickerOpen || IsComposerMenuOpen ||
            IsCitationCommentOpen || HasProviderQuestion || HasPendingPreviewAction || IsThreadFindOpen ||
            IsEditingQueuedPrompt || IsBrowsingComposerHistory || IsAttachmentImporting || IsViewingNativeAgent ||
            IsRightPanelMaximized || !IsPullRequestListVisible ||
            LocalThreadVisit(ActiveThread) is not { } route || route.ProjectId != source.ProjectId ||
            !ProjectWorkspace.PathComparer.Equals(route.Location, source.Directory) ||
            !ReferenceEquals(row.ReviewDraftSource, source) || !OwnsLoadedInspectorPullRequest(row, source) ||
            !VisibleInspectorPullRequests.Any(item => ReferenceEquals(item, row)) ||
            CurrentComposerPullRequests() is not { } loaded ||
            FromRepositorySnapshot(loaded.Scope.Repo, row.Model) is not { } parsed)
            return false;

        // Ambiguous projected identities are not authority. Count all rows
        // and all admitted snapshot instances before choosing a candidate.
        if (InspectorRecentPullRequests.Where(item => item.Number == row.Number)
                .Take(2).ToArray() is not [var unique] || !ReferenceEquals(unique, row) ||
            loaded.Items.Where(item => item.Key == parsed.Key).Take(2).ToArray() is not [var only] ||
            only != parsed) return false;
        snapshot = loaded;
        candidate = only;
        return true;
    }

    internal bool OwnsPullRequestComposerDrag(PullRequestComposerDrag grant, object window) =>
        ReferenceEquals(_pullRequestComposerDrag, grant) && ReferenceEquals(grant.Window, window) &&
        ComposerDraftVisit == grant.Visit && ComposerContextId == grant.Context &&
        _pullRequestNumberViewEpoch == grant.ViewEpoch &&
        TryOwnLoadedPullRequestDrag(grant.Row, grant.Source, out var snapshot, out var candidate) &&
        ReferenceEquals(snapshot, grant.Snapshot) && ReferenceEquals(candidate, grant.Candidate);

    internal PullRequestComposerDrag? MatchPullRequestComposerDrag(string? token, object window) =>
        _pullRequestComposerDrag is { } grant && !_pullRequestComposerDropReceived &&
        token == grant.Token && OwnsPullRequestComposerDrag(grant, window) ? grant : null;

    internal bool TryReceivePullRequestComposerDrag(PullRequestComposerDrag grant, object window)
    {
        if (_pullRequestComposerDropReceived || !OwnsPullRequestComposerDrag(grant, window)) return false;
        _pullRequestComposerDropReceived = true;
        return true;
    }

    internal void CompletePullRequestComposerDrag(PullRequestComposerDrag grant, object window, string expected)
    {
        if (!_pullRequestComposerDropReceived || !OwnsPullRequestComposerDrag(grant, window) ||
            ComposerText != expected || !expected.Contains(grant.Candidate.Markdown, StringComparison.Ordinal) ||
            grant.Snapshot is not ComposerPullRequestSnapshot snapshot) return;
        // Use the same ephemeral, trusted local reference history as an
        // explicit # autocomplete selection. Nothing is fetched or dispatched.
        var linked = CurrentLinkedComposerPullRequests(snapshot.Scope) ??
            new ComposerDraftPullRequests(grant.Context, grant.Visit, snapshot.Scope, []);
        if (linked.Linked.Count < 25 && !linked.Linked.Any(item => item.Key == grant.Candidate.Key))
            linked.Linked.Add(grant.Candidate);
        _composerDraftPullRequests = linked;
    }

    internal void EndPullRequestComposerDrag(PullRequestComposerDrag grant)
    {
        if (!ReferenceEquals(_pullRequestComposerDrag, grant)) return;
        _pullRequestComposerDrag = null;
        _pullRequestComposerDropReceived = false;
    }
}
