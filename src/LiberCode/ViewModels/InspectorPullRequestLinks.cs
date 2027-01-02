using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool OwnsInspectorPullRequest(PullRequestItemViewModel row, InspectorReviewDraftSource source) =>
        ReferenceEquals(SelectedPullRequest, row) && OwnsLoadedInspectorPullRequest(row, source);

    private bool OwnsLoadedInspectorPullRequest(PullRequestItemViewModel row, InspectorReviewDraftSource source) =>
        InspectorRecentPullRequests.Contains(row) &&
        source.Request == _workspaceRequest && IsRightPanelOpen && IsPullRequestTab && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == source.ProjectId &&
        ActiveThread is { } thread && thread.ThreadId == source.ThreadId && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId) &&
        ProjectWorkspace.PathComparer.Equals(source.Directory, InspectorWorkingDirectory) &&
        PullRequestDraftContext.CanonicalOpenPullRequestUrl(row.Model, source.Repository) == source.Url;

    // Filtering and lookup are independent: changing the query never selects or links a PR.
    private sealed record PullRequestNumberLookupOwner(int Request, long Visit, long ViewEpoch, string ProjectId,
        string ThreadId, string Checkout);
    private PullRequestNumberLookupOwner? _pullRequestNumberLookupOwner;
    private long _pullRequestNumberViewEpoch;
    private (PullRequestNumberLookupOwner Owner, string Route)? _pullRequestNumberRepository;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrNumberLookupPreview))]
    private string _prNumberLookupPreview = "";
    public bool HasPrNumberLookupPreview => PrNumberLookupPreview.Length > 0;

    partial void OnPullRequestQueryChanged(string value)
    {
        // A user editing the temporarily visible list supersedes a waiting
        // exact reopen, even if they later put the original query back.
        RetireReopeningPullRequest();
        PrNumberLookupPreview = "";
        _pullRequestNumberLookupOwner = IsPullRequestListVisible && !_showingOfflinePullRequestList
            ? CurrentPullRequestNumberLookupOwner() : null;
        FindLoadedPrNumberCommand.NotifyCanExecuteChanged();
    }

    private PullRequestNumberLookupOwner? CurrentPullRequestNumberLookupOwner() =>
        IsRightPanelOpen && IsPullRequestTab &&
        !IsOrchestrationClosing && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { } thread && thread.ProjectId == project.Id && !_archivedThreads.Contains(thread.ThreadId)
            ? new(_workspaceRequest, ComposerDraftVisit, _pullRequestNumberViewEpoch, project.Id, thread.ThreadId, InspectorWorkingDirectory)
            : null;

    private void InvalidatePullRequestNumberLookup()
    {
        ++_pullRequestNumberViewEpoch;
        _pullRequestNumberRepository = null;
        ClearPullRequestNumberIntent();
        ClearPrLinkedThreadSummaries();
        OnPropertyChanged(nameof(CanUseInspectorPullRequestSavedViews));
    }

    private void ClearPullRequestNumberIntent()
    {
        _pullRequestNumberLookupOwner = null;
        PrNumberLookupPreview = "";
        FindLoadedPrNumberCommand.NotifyCanExecuteChanged();
    }

    private void BindPullRequestNumberRepository(PullRequestNumberLookupOwner? before, string? verifiedRoute)
    {
        _pullRequestNumberRepository = before is { } owner && owner == CurrentPullRequestNumberLookupOwner() &&
            verifiedRoute is not null ? (owner, verifiedRoute) : null;
        FindLoadedPrNumberCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanUseInspectorPullRequestSavedViews));
    }

    private PullRequestItemViewModel? ResolveLoadedPrNumber()
    {
        if (_pullRequestNumberLookupOwner is not { } owner ||
            owner != CurrentPullRequestNumberLookupOwner() || !IsPullRequestListVisible ||
            _showingOfflinePullRequestList || PullRequestQuery.Length > 160) return null;
        var matching = VisibleInspectorPullRequests.Where(row =>
            row.ReviewDraftSource is { } source && OwnsLoadedInspectorPullRequest(row, source) &&
            LocalPullRequestNumberResolution.Resolve(source.Repository, PullRequestQuery) is { } reference &&
            reference.Number == row.Model.Number &&
            source.Url.Equals(reference.Url, StringComparison.OrdinalIgnoreCase));
        return matching.Take(2).ToArray() is [var only] ? only : null;
    }

    private LocalPullRequestNumberResolution.Reference? ResolveUnloadedPrNumber() =>
        _pullRequestNumberLookupOwner is { } owner &&
        owner == CurrentPullRequestNumberLookupOwner() && IsPullRequestListVisible && !_showingOfflinePullRequestList &&
        _pullRequestNumberRepository is { } repository && owner == repository.Owner
            ? LocalPullRequestNumberResolution.Resolve(repository.Route, PullRequestQuery) : null;

    private bool CanFindLoadedPrNumber() => ResolveLoadedPrNumber() is not null || ResolveUnloadedPrNumber() is not null;

    [RelayCommand(CanExecute = nameof(CanFindLoadedPrNumber))]
    private void FindLoadedPrNumber()
    {
        if (ResolveLoadedPrNumber() is { } row) SelectPullRequest(row);
        else if (ResolveUnloadedPrNumber() is { } reference) PrNumberLookupPreview = reference.Url;
    }

    internal sealed record PullRequestIssueCommentScope(PullRequestItemViewModel Row,
        InspectorReviewDraftSource Source, long Visit, long ViewEpoch, string Anchor);

    internal PullRequestIssueCommentScope? CaptureMissingIssueCommentScope(Uri uri)
    {
        if (IsStaticPreview || IsImportedPreview || _showingOfflinePullRequestList ||
            SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            !OwnsInspectorPullRequest(row, source)) return null;
        var anchor = uri.OriginalString;
        var prefix = source.Url + "#issuecomment-";
        if (!anchor.StartsWith(prefix, StringComparison.Ordinal) || anchor.Length <= prefix.Length ||
            anchor.Length - prefix.Length > 20) return null;
        var digits = anchor.AsSpan(prefix.Length);
        if (digits[0] == '0' || digits.IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !ulong.TryParse(digits, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _) ||
            row.Comments.Any(comment => comment.IssueCommentUrl == anchor)) return null;
        return new(row, source, ComposerDraftVisit, _pullRequestNumberViewEpoch, anchor);
    }

    internal bool OwnsIssueCommentScope(PullRequestIssueCommentScope scope) =>
        !_showingOfflinePullRequestList && ComposerDraftVisit == scope.Visit &&
        _pullRequestNumberViewEpoch == scope.ViewEpoch && ReferenceEquals(scope.Row.ReviewDraftSource, scope.Source) &&
        OwnsInspectorPullRequest(scope.Row, scope.Source);

    internal bool PublishOwnedIssueComment(PullRequestIssueCommentScope scope, PullRequestCommentItem comment)
    {
        if (!IsConversationWindowForeground || !OwnsIssueCommentScope(scope) ||
            comment.IssueCommentUrl != scope.Anchor || !scope.Row.AttachIssueCommentForReveal(comment)) return false;

        // The two mounted tabs bind to workspace projections, not directly to
        // the selected row's Comments. Preserve the current subtab and sort.
        OnPropertyChanged(nameof(VisiblePrComments));
        RefreshPrActivityCommentGroup();
        return true;
    }

    internal async Task<PullRequestCommentItem?> FetchIssueCommentForRevealAsync(
        PullRequestIssueCommentScope scope, CancellationToken token)
    {
        if (!IsConversationWindowForeground || !OwnsIssueCommentScope(scope)) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _hostLifetime.Token);
        return await _inspectorGitHub.ReadBoundPullRequestIssueCommentAsync(scope.Source.Directory, scope.Source.Repository,
            scope.Row.Number, scope.Source.Url, scope.Anchor, lifetime.Token);
    }

    internal PullRequestCommentItem? LoadedIssueComment(Uri uri)
    {
        if (SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            !OwnsInspectorPullRequest(row, source) ||
            !uri.OriginalString.StartsWith(source.Url + "#issuecomment-", StringComparison.Ordinal)) return null;

        // The same text may appear in different replies. A repeated provider URL is ambiguous.
        return row.Comments.Where(comment => comment.IssueCommentUrl == uri.OriginalString)
            .Take(2).ToArray() is [var only] ? only : null;
    }

    private void RefreshSelectedPullRequestLink(PullRequestItemViewModel? row)
    {
        RefreshPrLinkedThreadSummaries(row);
        if (row is null) return;
        row.ThreadLinkAction = "";
        if (row.ReviewDraftSource is not { ThreadId: { } id } source ||
            !OwnsInspectorPullRequest(row, source) || PersistentEngine is not { } store) return;
        try
        {
            row.IsLocallyLinked = store.FindLocalPullRequestThreadIds(source.Url, source.ProjectId).Contains(id);
            row.ThreadLinkAction = UiText.T(row.IsLocallyLinked ? "取消当前会话关联" : "关联当前会话");
        }
        catch (DbException) { InspectorGitHubStatus = UiText.T("暂时无法读取本机关联。"); }
    }

    [RelayCommand]
    private void TogglePrThreadLink(PullRequestItemViewModel? row)
    {
        if (row is not { ReviewDraftSource: { ThreadId: { } id } source, ThreadLinkAction.Length: > 0 } ||
            !OwnsInspectorPullRequest(row, source) || PersistentEngine is not { } store) return;
        try
        {
            // Repeat the explicitly presented action, never invert another window's change.
            var linked = !row.IsLocallyLinked;
            if (store.SetLocalPullRequestLink(source.ProjectId, id, source.Url, linked))
            {
                InspectorGitHubStatus = UiText.T(linked ? "已保存本机关联。" : "已移除本机关联。");
                PalettePullRequestLinksChanged?.Invoke();
            }
            RefreshBranchPullRequestDismissal(source.ProjectId, id, source.Url);
            RefreshSelectedPullRequestLink(row);
        }
        catch (DbException) { InspectorGitHubStatus = UiText.T("暂时无法保存本机关联。"); }
    }

    internal event Action? PalettePullRequestLinksChanged;

    internal IReadOnlySet<string>? PalettePullRequestThreads(string query)
    {
        if (!query.StartsWith('#') && !query.StartsWith("https://github.com/", StringComparison.Ordinal)) return null;
        try { return PersistentEngine?.FindLocalPullRequestThreadIds(PalettePullRequestSearchReference(query), CurrentProject?.Id); }
        catch (DbException) { return null; }
    }
}
