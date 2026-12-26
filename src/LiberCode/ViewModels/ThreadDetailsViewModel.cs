using LiberCode.Core.Orchestration;
using LiberCode.Contracts;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Data.Common;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _detailsRefreshVersion;
    private readonly GitDetailsRefreshQueue _detailsRefreshQueue = new();
    private sealed record DetailsRefreshOwner(string? ProjectId, string? ThreadId, long Visit, string Checkout);
    private string? _detailsGitFeedbackCheckout;
    private readonly HashSet<string> _detailsPullCheckouts = new(ProjectWorkspace.PathComparer);
    private readonly HashSet<string> _detailsSwitchCheckouts = new(ProjectWorkspace.PathComparer);
    private int _detailsBranchPickerVersion;
    [ObservableProperty] private string _detailsRecordedBranchTotals = "";

    // Git rejects ASCII whitespace in refs. Search the dashed spelling that
    // creation suggests, without trimming valid ref characters such as NBSP
    // or changing the original names used for deduplication and checkout.
    private static readonly char[] BranchQueryWhitespace = [' ', '\t', '\r', '\n', '\f', '\v'];

    private static string BranchPickerQuery(string text) => text.IndexOfAny(BranchQueryWhitespace) < 0
        ? text
        : string.Join('-', text.Split(BranchQueryWhitespace, StringSplitOptions.RemoveEmptyEntries));

    public ObservableCollection<string> DetailsBranches { get; } = [];
    public IReadOnlyList<string> VisibleDetailsBranches
    {
        get
        {
            var query = BranchPickerQuery(DetailsBranchSearch);
            return DetailsBranches.Where(branch => branch.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
    }

    private IReadOnlyList<GitRemoteBranchChoice> _detailsRemoteBranches = [];
    private string? _detailsRemoteBranchesCheckout;
    public IReadOnlyList<GitRemoteBranchChoice> VisibleDetailsRemoteBranches
    {
        get
        {
            if (_detailsRemoteBranches.Count == 0) return [];
            var localNames = DetailsBranches.ToHashSet(StringComparer.Ordinal);
            var query = BranchPickerQuery(DetailsBranchSearch);
            return _detailsRemoteBranches.Where(choice =>
                // Only the exact origin counterpart is redundant. Git refs are
                // case-sensitive and another remote remains a different choice.
                (choice.Remote != "origin" || !localNames.Contains(choice.Branch)) &&
                choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
    }
    public bool HasVisibleDetailsRemoteBranches => VisibleDetailsRemoteBranches.Count != 0;

    private void SetDetailsRemoteBranches(string? checkout, IReadOnlyList<GitRemoteBranchChoice> choices)
    {
        _detailsRemoteBranchesCheckout = checkout;
        _detailsRemoteBranches = choices;
        OnPropertyChanged(nameof(VisibleDetailsRemoteBranches));
        OnPropertyChanged(nameof(HasVisibleDetailsRemoteBranches));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleDetailsBranches), nameof(VisibleDetailsRemoteBranches), nameof(HasVisibleDetailsRemoteBranches))]
    private string _detailsBranchSearch = "";
    partial void OnDetailsBranchSearchChanged(string value) => NotifyDetailsBranchCreation();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayedDetailsBranchPullRequest),
        nameof(HasDisplayedDetailsBranchPullRequest), nameof(DetailsPrimaryPublicationLabel))]
    private PullRequestItemViewModel? _currentDetailsBranchPullRequest;

    // The raw result still feeds publication and merged-tip evidence. This
    // automatic navigation card only represents an open PR on the current branch;
    // explicit thread associations and repository history have their own views.
    public PullRequestItemViewModel? DisplayedDetailsBranchPullRequest =>
        CurrentDetailsBranchPullRequest is { } pr && string.Equals(pr.HeadRefName, DetailsBranchName, StringComparison.Ordinal)
            && string.Equals(pr.State, "OPEN", StringComparison.OrdinalIgnoreCase) &&
            !IsDisplayedBranchPullRequestDismissed(pr) ? pr : null;
    public bool HasDisplayedDetailsBranchPullRequest => DisplayedDetailsBranchPullRequest is not null;
    private sealed record BranchPullRequestHint(PullRequestItemViewModel Row, DetailsRefreshOwner Owner, string Url);
    private BranchPullRequestHint? _branchPullRequestHint;
    private bool _branchPullRequestDismissed;

    private DetailsRefreshOwner? CurrentBranchPullRequestHintOwner() =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { } thread && thread.ProjectId == project.Id && !_archivedThreads.Contains(thread.ThreadId)
            ? new(project.Id, thread.ThreadId, ComposerDraftVisit, InspectorWorkingDirectory)
            : null;

    private bool IsDisplayedBranchPullRequestDismissed(PullRequestItemViewModel row) =>
        _branchPullRequestDismissed && _branchPullRequestHint is { } hint &&
        ReferenceEquals(hint.Row, row) && hint.Owner == CurrentBranchPullRequestHintOwner();

    internal void PublishDetailsBranchPullRequest(PullRequestItemViewModel? row, string? repository)
    {
        _branchPullRequestHint = row is { } candidate && repository is not null &&
            string.Equals(candidate.HeadRefName, DetailsBranchName, StringComparison.Ordinal) &&
            CurrentBranchPullRequestHintOwner() is { } owner &&
            PullRequestDraftContext.CanonicalOpenPullRequestUrl(candidate.Model, repository) is { } url
                ? new(candidate, owner, url) : null;
        _branchPullRequestDismissed = _branchPullRequestHint is { } hint && ReadBranchPullRequestDismissal(hint);
        if (ReferenceEquals(CurrentDetailsBranchPullRequest, row)) NotifyBranchPullRequestDismissal();
        else CurrentDetailsBranchPullRequest = row;
    }

    private bool ReadBranchPullRequestDismissal(BranchPullRequestHint hint)
    {
        try
        {
            return hint.Owner is { ProjectId: { } projectId, ThreadId: { } threadId } &&
                PersistentEngine?.IsLocalPullRequestDismissed(projectId, threadId, hint.Url) == true;
        }
        catch (DbException) { return false; }
    }

    private void RefreshBranchPullRequestDismissal(string projectId, string threadId, string url)
    {
        if (_branchPullRequestHint is not { } hint || hint.Owner != CurrentBranchPullRequestHintOwner() ||
            !ReferenceEquals(hint.Row, CurrentDetailsBranchPullRequest) ||
            hint.Owner.ProjectId != projectId || hint.Owner.ThreadId != threadId ||
            !string.Equals(hint.Url, url, StringComparison.OrdinalIgnoreCase)) return;
        _branchPullRequestDismissed = ReadBranchPullRequestDismissal(hint);
        NotifyBranchPullRequestDismissal();
    }

    private void NotifyBranchPullRequestDismissal()
    {
        OnPropertyChanged(nameof(DisplayedDetailsBranchPullRequest));
        OnPropertyChanged(nameof(HasDisplayedDetailsBranchPullRequest));
    }

    public ObservableCollection<PullRequestItemViewModel> VisibleDetailsPullRequests { get; } = [];
    private List<PullRequestItemViewModel> _allDetailsPullRequests = [];
    private DetailsChecksDraftScope? _detailsChecksDraftScope;
    private sealed record DetailsChecksDraftScope(string ThreadId, long Visit, int Version, string Directory, string Repository);

    public string DetailsHostName =>
        ActiveThread?.DeviceLabel is { Length: > 0 } label && !string.Equals(label, "local", StringComparison.OrdinalIgnoreCase)
            ? label
            : Environment.MachineName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsBranchDisplay), nameof(DetailsLocalBranchMismatch), nameof(HasDetailsLocalBranchMismatch),
        nameof(DetailsPrimaryPublicationLabel), nameof(DetailsCanInvokePrimaryPublication), nameof(DisplayedDetailsBranchPullRequest), nameof(HasDisplayedDetailsBranchPullRequest))]
    private string _detailsBranchName = "main";
    partial void OnDetailsBranchNameChanged(string value) => NotifyDetailsBranchCreation();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsBranchDisplay))]
    private string? _detailsDetachedCommit;

    public string DetailsBranchDisplay => DetailsBranchName == "HEAD" && DetailsDetachedCommit is { Length: >= 12 } commit
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
            GitPublicationText("游离 HEAD · {0}", "Detached HEAD · {0}"), commit[..12])
        : DetailsBranchName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsLocalBranchMismatch), nameof(HasDetailsLocalBranchMismatch),
        nameof(DetailsSavedBranchPendingLabel), nameof(HasDetailsSavedBranchPending), nameof(ShowsDetailsGitSection))]
    private bool _isDetailsGitAvailable;
    partial void OnIsDetailsGitAvailableChanged(bool value) => NotifyDetailsBranchCreation();

    [ObservableProperty]
    private string _detailsCompareRefLabel = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsTrackingStatus))]
    private string _detailsTrackingStatusLabel = "";

    public bool HasDetailsTrackingStatus => DetailsTrackingStatusLabel.Length != 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsCanPush), nameof(DetailsPushDisabledReason), nameof(DetailsCanInvokePrimaryPublication),
        nameof(DetailsPrimaryPublicationLabel))]
    private bool _detailsBranchBehindUpstream;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsPrimaryPublicationLabel), nameof(DetailsCanInvokePrimaryPublication))]
    private bool _detailsOfferLocalCommit;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DetailsPrimaryPublicationLabel))]
    private bool _detailsCleanAhead;

    internal bool DetailsOfferPushOnly => DetailsOfferTrackedDefaultPush || DetailsCleanAhead &&
        CurrentDetailsBranchPullRequest is { } pr && pr.HeadRefName == DetailsBranchName &&
        string.Equals(pr.State, "OPEN", StringComparison.OrdinalIgnoreCase);

    private sealed record SyncedDraftScope(string Checkout, string Repository, GitShippingBranchSnapshot Snapshot, bool Clean);
    private SyncedDraftScope? _syncedDraft;

    private void SetSyncedDraft(SyncedDraftScope? value)
    {
        if (_syncedDraft == value) return;
        _syncedDraft = value;
        OnPropertyChanged(nameof(DetailsPrimaryPublicationLabel));
        OnPropertyChanged(nameof(DetailsCanPush));
        OnPropertyChanged(nameof(DetailsPushDisabledReason));
        OnPropertyChanged(nameof(DetailsCanInvokePrimaryPublication));
    }

    partial void OnCurrentDetailsBranchPullRequestChanged(PullRequestItemViewModel? value)
    {
        if (value is not null) SetSyncedDraft(null);
        if (_branchPullRequestHint is { } hint && !ReferenceEquals(hint.Row, value))
        {
            _branchPullRequestHint = null;
            _branchPullRequestDismissed = false;
        }
    }

    internal bool DetailsOfferDraftPreview => _syncedDraft is { Clean: true } draft &&
        draft.Snapshot.Branch == DetailsBranchName && CurrentDetailsBranchPullRequest is null;
    public bool DetailsCanPush => DetailsPublicationReady && !DetailsBranchBehindUpstream && _syncedDraft is null;
    private GitDefaultPublication? _defaultPublication;
    private sealed record TrackedDefaultPushOwner(ProjectOption Project, string? ThreadId, long Visit, string Checkout);
    private TrackedDefaultPushOwner? _trackedDefaultPushOwner;

    private bool OwnsTrackedDefaultPush(GitDefaultPublication? receipt) =>
        receipt is { PushExisting: true } && ReferenceEquals(receipt, _defaultPublication) &&
        _trackedDefaultPushOwner is { } owner && !IsOrchestrationClosing && !IsStaticPreview && !IsImportedPreview &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && ReferenceEquals(owner.Project, project) &&
        ActiveThread?.ThreadId == owner.ThreadId && ComposerDraftVisit == owner.Visit &&
        ProjectWorkspace.PathComparer.Equals(owner.Checkout, InspectorWorkingDirectory) &&
        DetailsBranchName == receipt.Snapshot.Branch;

    private bool DetailsOfferTrackedDefaultPush => DetailsCanPush && OwnsTrackedDefaultPush(_defaultPublication);

    public bool DetailsCanInvokePrimaryPublication => DetailsPublicationReady && (DetailsOfferLocalCommit ||
        !DetailsBranchBehindUpstream && (_defaultPublication is null || _defaultPublication.HasChanges == true ||
            DetailsOfferTrackedDefaultPush));
    public string? DetailsPushDisabledReason => DetailsCanPush ? null : !DetailsPublicationReady ?
        GitPublicationText("请先重新打开分支列表，确认当前分支。", "Reopen the branch picker to verify the current branch.") :
        DetailsBranchBehindUpstream ? GitPublicationText(
        "分支落后于上游。推送前请先拉取或变基。", "Branch is behind upstream. Pull or rebase before pushing.") :
        GitPublicationText("没有可推送的本地提交。", "No local commits to push.");
    public string DetailsPrimaryPublicationLabel => DetailsOfferDraftPreview ? UiText.T("预览拉取请求草稿") :
        DetailsOfferLocalCommit ? GitPublicationText("提交", "Commit") :
        DetailsOfferTrackedDefaultPush ? GitPublicationText("推送", "Push") :
        _defaultPublication is { HasChanges: not true } ? GitPublicationText("提交", "Commit") :
        DetailsOfferPushOnly ? GitPublicationText("推送", "Push") : UiText.T("提交并推送");

    private void ApplyDetailsPublicationActions(GitTrackingBranchStatus? tracking, bool hasLocalChanges, bool cleanAhead,
        GitDefaultPublication? defaultPublication = null)
    {
        var pushOwner = defaultPublication is { PushExisting: true } &&
            CurrentProject is { IsRemote: false, IsArchived: false } project
            ? new TrackedDefaultPushOwner(project, ActiveThread?.ThreadId, ComposerDraftVisit, InspectorWorkingDirectory)
            : null;
        if (_defaultPublication != defaultPublication || _trackedDefaultPushOwner != pushOwner)
        {
            _defaultPublication = defaultPublication;
            _trackedDefaultPushOwner = pushOwner;
            OnPropertyChanged(nameof(DetailsPrimaryPublicationLabel));
            OnPropertyChanged(nameof(DetailsCanInvokePrimaryPublication));
        }
        DetailsBranchBehindUpstream = tracking?.Behind > 0;
        DetailsOfferLocalCommit = DetailsBranchBehindUpstream && hasLocalChanges;
        DetailsCleanAhead = cleanAhead;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsRepositoryDefaultStatus))]
    private string _detailsRepositoryDefaultStatusLabel = "";

    public bool HasDetailsRepositoryDefaultStatus => DetailsRepositoryDefaultStatusLabel.Length != 0;

    [ObservableProperty]
    private string _detailsAddedLabel = "+0";

    [ObservableProperty]
    private string _detailsRemovedLabel = "-0";

    [ObservableProperty]
    private bool _isDetailsPullRequestsExpanded;

    [ObservableProperty]
    private string _detailsGitFeedback = "";

    public bool HasDetailsPullRequests => _allDetailsPullRequests.Count > 0;
    public bool HasMoreDetailsPullRequests => _allDetailsPullRequests.Count > 1;
    public string DetailsMorePullRequestsLabel => IsDetailsPullRequestsExpanded
        ? UiText.T("收起")
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("再显示 {0} 个"), Math.Max(0, _allDetailsPullRequests.Count - 1));

    internal async Task<GitPullRequestDraftInputs?> ReadDetailsPullRequestDraftPreviewAsync(Func<bool> viewIsCurrent,
        bool requireSyncedOffer = false)
    {
        if (IsStaticPreview || CurrentProject is not { IsRemote: false, Location.Length: > 0 } project || !viewIsCurrent())
            return null;
        var checkout = InspectorWorkingDirectory;
        var threadId = ActiveThread?.ThreadId;
        var visit = _composerDraftVisit;
        var offer = requireSyncedOffer ? _syncedDraft : null;
        if (requireSyncedOffer && (offer is null || !DetailsOfferDraftPreview)) return null;
        bool StillOwns() => viewIsCurrent() && ReferenceEquals(CurrentProject, project) &&
            (offer is null || ReferenceEquals(_syncedDraft, offer) && DetailsOfferDraftPreview) &&
            ActiveThread?.ThreadId == threadId && _composerDraftVisit == visit &&
            ProjectWorkspace.PathComparer.Equals(checkout, InspectorWorkingDirectory);
        try
        {
            if (await _gitWorkspace.GetRepositoryRootAsync(checkout, _hostLifetime.Token) is not { } root || !StillOwns())
                return null;
            var draft = await _gitWorkspace.ReadConfiguredPullRequestDraftInputsAsync(root, offer?.Snapshot.Tip, _hostLifetime.Token);
            if (!StillOwns()) return null;
            if (offer is not null)
            {
                var observed = offer.Snapshot;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
                budget.CancelAfter(TimeSpan.FromSeconds(5));
                if (!ProjectWorkspace.PathComparer.Equals(checkout, offer.Checkout) || draft is null || draft.BaseReference != observed.DefaultRef ||
                    draft.BaseCommit != observed.DefaultTip || draft.HeadCommit != observed.Tip ||
                    await _gitWorkspace.ObserveShippingBranchAsync(checkout, observed.Branch, budget.Token) != observed ||
                    !await _inspectorGitHub.MatchesBranchFetchRepositoryAsync(checkout, observed.Remote, offer.Repository, budget.Token))
                {
                    if (StillOwns()) SetSyncedDraft(null);
                    return null;
                }
                if (!StillOwns()) return null;
            }
            DetailsGitFeedback = draft is null ? UiText.T("无法从已配置的远端基准生成本地草稿。未发送任何内容。") : "";
            return draft;
        }
        catch (OperationCanceledException)
        {
            if (offer is not null && StillOwns()) SetSyncedDraft(null);
            return null;
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (StillOwns())
            {
                if (offer is not null) SetSyncedDraft(null);
                DetailsGitFeedback = UiText.T("无法从已配置的远端基准生成本地草稿。未发送任何内容。");
            }
            return null;
        }
    }

    private void RefreshDetailsGitFeedbackScope(bool reloadIfOpen = true)
    {
        var checkout = IsStaticPreview || CurrentProject is not { IsRemote: false }
            ? null : InspectorWorkingDirectory;
        if (ProjectWorkspace.PathComparer.Equals(_detailsGitFeedbackCheckout, checkout)) return;
        _detailsGitFeedbackCheckout = checkout;
        _detailsRefreshQueue.Invalidate();
        if (_pendingRenameCheckouts.Count != 0) NotifyRenameReadiness();
        // Never show branch actions or PRs from the previous repository while
        // a different checkout is loading, even before its refresh is queued.
        _detailsRefreshVersion++;
        _detailsBranchPickerVersion++;
        DetailsGitFeedback = "";
        ClearDetailsGitProjection();
        if (reloadIfOpen && checkout is not null && DetailsInlineRequested) RefreshThreadDetails();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsPrimaryRepositoryName), nameof(DetailsPrimaryRepositoryAddress),
        nameof(DetailsForkOriginName), nameof(DetailsForkOriginAddress),
        nameof(HasDetailsPrimaryRepository), nameof(HasDetailsForkOrigin))]
    private GitLocalForkIdentity? _detailsLocalForkIdentity;

    public bool HasDetailsPrimaryRepository => DetailsLocalForkIdentity is not null;
    public bool HasDetailsForkOrigin => DetailsLocalForkIdentity?.Origin is not null;
    public string DetailsPrimaryRepositoryName => DetailsLocalForkIdentity?.Primary.DisplayName ?? "";
    public string DetailsPrimaryRepositoryAddress => DetailsLocalForkIdentity?.Primary.DisplayRemote ?? "";
    public string DetailsForkOriginName => DetailsLocalForkIdentity?.Origin?.DisplayName ?? "";
    public string DetailsForkOriginAddress => DetailsLocalForkIdentity?.Origin?.DisplayRemote ?? "";

    partial void OnIsThreadDetailsOpenChanged(bool value)
    {
        if (value) RefreshThreadDetails();
        else
        {
            ClearDetailsSavedBranchPending();
            DetailsLocalForkIdentity = null;
        }
    }

    private bool DetailsInlineRequested => IsThreadDetailsOpen || ShowInlineThreadDetails;

    public void RefreshThreadDetails() => _ = RequestThreadDetailsRefreshAsync();

    internal Task RequestThreadDetailsRefreshAsync()
    {
        SetSyncedDraft(null);
        RefreshDetailsGitFeedbackScope(reloadIfOpen: false);
        // A conversation visit can change even when its checkout is shared.
        // The previous owner's default push offer must no longer be actionable.
        if (_defaultPublication is { PushExisting: true })
        {
            OnPropertyChanged(nameof(DetailsPrimaryPublicationLabel));
            OnPropertyChanged(nameof(DetailsCanInvokePrimaryPublication));
        }
        var version = ++_detailsRefreshVersion;
        DetailsRecordedBranchTotals = "";
        ClearDetailsOccupancyOnCheckoutChange();
        OnPropertyChanged(nameof(DetailsHostName));
        if (IsStaticPreview || CurrentProject?.IsRemote == true)
        {
            _detailsRefreshQueue.Invalidate();
            TryPublishThreadDetailsGitAvailability(version, false);
            return Task.CompletedTask;
        }

        var root = InspectorWorkingDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _detailsRefreshQueue.Invalidate();
            TryPublishThreadDetailsGitAvailability(version, false);
            return Task.CompletedTask;
        }

        _renameRecovery = CaptureRenameRecovery(root) is { } recover ? new(version, recover) : null;
        var worktreeBranches = CaptureDetailsWorktreeBranches(root);
        var owner = new DetailsRefreshOwner(CurrentProject?.Id, ActiveThread?.ThreadId, ComposerDraftVisit, root);
        var pickerVersion = _detailsBranchPickerVersion;
        var showRepositoryIdentity = DetailsInlineRequested;
        BeginDetailsSavedBranchPending(owner, version);
        return _detailsRefreshQueue.RequestAsync(owner, () =>
        {
            var localFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => LoadThreadDetailsGitAndPrCoreAsync(root, version, worktreeBranches, pickerVersion, localFinished, owner, showRepositoryIdentity));
            return localFinished.Task;
        });
    }

    private bool TryPublishThreadDetailsGitAvailability(int version, bool available)
    {
        if (version != _detailsRefreshVersion) return false;
        if (available)
        {
            IsDetailsGitAvailable = true;
            FinishDetailsSavedBranchPending(version);
        }
        else ClearDetailsGitProjection();
        return true;
    }

    private void ClearDetailsGitProjection()
    {
        ClearDetailsSavedBranchPending();
        SetSyncedDraft(null);
        IsDetailsGitAvailable = false;
        DetailsLocalForkIdentity = null;
        DetailsBranchName = "";
        DetailsDetachedCommit = null;
        DetailsBranchSearch = "";
        DetailsBranches.Clear();
        OnPropertyChanged(nameof(VisibleDetailsBranches));
        SetDetailsRemoteBranches(null, []);
        DetailsTrackingStatusLabel = "";
        DetailsRecordedBranchTotals = "";
        ApplyDetailsPublicationActions(null, false, false);
        DetailsRepositoryDefaultStatusLabel = "";
        DetailsCompareRefLabel = "";
        DetailsAddedLabel = "+0";
        DetailsRemovedLabel = "-0";
        IsDetailsPullRequestsExpanded = false;
        CurrentDetailsBranchPullRequest = null;
        _detailsChecksDraftScope = null;
        _allDetailsPullRequests.Clear();
        RebuildVisibleDetailsPullRequests();
    }

    private Task LoadThreadDetailsGitAndPrAsync(string root, int version,
        IReadOnlyList<KeyValuePair<string, ThreadUiState>> worktreeBranches) =>
        LoadThreadDetailsGitAndPrCoreAsync(root, version, worktreeBranches,
            Volatile.Read(ref _detailsBranchPickerVersion), null, null);

    private async Task LoadThreadDetailsGitAndPrCoreAsync(string root, int version,
        IReadOnlyList<KeyValuePair<string, ThreadUiState>> worktreeBranches, int pickerVersion,
        TaskCompletionSource? localFinished, DetailsRefreshOwner? owner, bool showRepositoryIdentity = false)
    {
        bool StillOwnsProjection() => version == _detailsRefreshVersion &&
            (owner is null || (!IsStaticPreview && CurrentProject?.IsRemote != true &&
                owner.ProjectId == CurrentProject?.Id && owner.ThreadId == ActiveThread?.ThreadId &&
                owner.Visit == ComposerDraftVisit &&
                ProjectWorkspace.PathComparer.Equals(owner.Checkout, InspectorWorkingDirectory)));

        async Task ProjectLocalAsync(Action project)
        {
            if (localFinished is null) Dispatcher.UIThread.Post(project);
            else await Dispatcher.UIThread.InvokeAsync(project);
        }

        var recoverRename = _renameRecovery is { } held && held.Version == version ? held.Release : null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            Task<T> Read<T>(Func<CancellationToken, Task<T>> start) => GitDetailsReadLane.Background.RunAsync(start, timeout.Token);

            var branch = await Read(ct => _gitWorkspace.GetCurrentBranchAsync(root, ct));
            if (string.IsNullOrWhiteSpace(branch))
            {
                await ProjectLocalAsync(() =>
                {
                    if (StillOwnsProjection()) TryPublishThreadDetailsGitAvailability(version, false);
                });
                return;
            }

            var branches = await Read(ct => _gitWorkspace.ListLocalBranchesAsync(root, ct));
            var summary = await Read(ct => _gitWorkspace.ReadWorkspaceChangeSummaryAsync(root, ct));
            var detached = branch == "HEAD";
            // Do not scan the entire ref inventory on ordinary branch refresh.
            // Only detached presentation needs the exact checkout observation.
            var observed = detached ? await Read(ct => _gitWorkspace.ReadRefStatusPollAsync(root, ct)) : null;
            if (detached && observed?.Snapshot.HeadRef is not null) return;
            var trackingBranch = detached ? null : await Read(ct => _gitWorkspace.GetTrackingBranchStatusAsync(root, branch, ct));
            var defaultDelta = !detached && trackingBranch is null
                ? await Read(ct => _gitWorkspace.GetNoUpstreamDefaultDeltaAsync(root, branch, ct)) : null;
            var repositoryDefault = trackingBranch is { Ahead: not null, Behind: not null }
                ? await Read(ct => _gitWorkspace.GetRepositoryDefaultDeltaAsync(root, branch, ct)) : null;
            var cleanAhead = summary.IsAvailable && summary.FileCount == 0 && !summary.CountsIncomplete &&
                await Read(ct => _gitWorkspace.IsCleanAheadForPushAsync(root, branch, trackingBranch, ct));
            // Reuse the branch observation needed by the PR lookup, without
            // waiting for a hosting request before exposing the local action.
            var synced = trackingBranch is { Ahead: 0, Behind: 0 };
            // The divergence label only avoids an extra read for feature branches.
            // ObserveShippingBranchAsync must still prove the actual remote HEAD.
            var possibleDefaultAhead = cleanAhead && trackingBranch?.Label == repositoryDefault?.Label;
            var shipping = synced || possibleDefaultAhead
                ? await Read(ct => _gitWorkspace.ObserveShippingBranchAsync(root, branch, ct)) : null;
            var defaultPublication = await Read(ct => GitQuickPublication.ObserveDefaultPublicationAsync(root, shipping, trackingBranch, ct));
            var missingCounts = !summary.IsAvailable || summary.CountsIncomplete;
            if (recoverRename is not null && await Read(ct => _gitWorkspace.GetCurrentBranchAsync(root, ct)) != branch) return;
            var canUpdateWorktree = !detached && await Read(ct => IsCurrentWorktreeBranchObservationAsync(root, branch, worktreeBranches, ct));

            var repositoryIdentity = showRepositoryIdentity
                ? await Read(ct => _gitWorkspace.ReadLocalForkIdentityAsync(root, ct)) : null;

            await ProjectLocalAsync(() =>
            {
                if (!StillOwnsProjection() || !TryPublishThreadDetailsGitAvailability(version, true)) return;
                if (showRepositoryIdentity && DetailsInlineRequested) DetailsLocalForkIdentity = repositoryIdentity;
                if (pickerVersion == _detailsBranchPickerVersion)
                {
                    CurrentDetailsBranchPullRequest = null;
                    if (canUpdateWorktree) ApplyDetailsWorktreeBranches(worktreeBranches, branch);
                    ApplyDetailsBranchSnapshot(branch, branches, trackingBranch, defaultDelta, repositoryDefault);
                    ApplyDetailsPublicationActions(trackingBranch, summary.HasChanges, cleanAhead,
                        defaultPublication is { PushExisting: true } && owner is null ? null : defaultPublication);
                    DetailsDetachedCommit = detached ? observed?.Snapshot.HeadObjectId : null;
                    recoverRename?.Invoke(branch);
                }
                DetailsAddedLabel = missingCounts ? UiText.T("统计不全") : $"+{summary.AddedLines:N0}";
                DetailsRemovedLabel = missingCounts ? "" : $"-{summary.RemovedLines:N0}";
            });

            // Hosted PR enrichment must not hold the local refresh queue open.
            localFinished?.TrySetResult();
            if (detached) return;
            if (!synced && shipping is null) shipping = await Read(ct => _gitWorkspace.ObserveShippingBranchAsync(root, branch, ct));
            if (shipping is not { CanLookUpBranchPullRequest: true })
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (StillOwnsProjection() && pickerVersion == _detailsBranchPickerVersion)
                        CurrentDetailsBranchPullRequest = null;
                });
                return;
            }
            var (prs, repository) = await _inspectorGitHub.GetCurrentBranchPullRequestsAsync(root, shipping.Remote,
                branch, branch == shipping.DefaultBranch, timeout.Token);
            string? shippingLabel = null;
            var isExactMergedTip = false;
            if (shipping is not null && repository is not null &&
                await _inspectorGitHub.FindMergedShippingTipAsync(root, shipping.Remote, repository, branch,
                    shipping.DefaultBranch, prs, timeout.Token) is { } mergedTip)
            {
                var exactTip = string.Equals(mergedTip, shipping.Tip, StringComparison.OrdinalIgnoreCase);
                if (exactTip || await Read(ct => _gitWorkspace.IsPastShippingTipAsync(root, mergedTip, shipping.Tip, ct)))
                {
                    // The provider response was asynchronous. Never use it for another
                    // branch, default, or upstream snapshot after the observed refs changed.
                    if (shipping == await Read(ct => _gitWorkspace.ObserveShippingBranchAsync(root, branch, ct)))
                    {
                        shippingLabel = DescribeShipping(shipping, exactTip);
                        isExactMergedTip = exactTip;
                    }
                }
            }
            SyncedDraftScope? offer = null;
            if (repository is not null && prs.Count == 0 && shipping is not null && shipping.Tracking == trackingBranch &&
                await Read(ct => _gitWorkspace.ObserveSyncedDraftAsync(root, shipping, ct)) is { } clean &&
                await _inspectorGitHub.MatchesBranchFetchRepositoryAsync(root, shipping.Remote, repository, timeout.Token))
                offer = new(root, repository, shipping, clean);
            if (shipping != await Read(ct => _gitWorkspace.ObserveShippingBranchAsync(root, branch, ct))) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!StillOwnsProjection() || pickerVersion != _detailsBranchPickerVersion || DetailsBranchName != branch)
                    return;
                if (shippingLabel is not null)
                {
                    // Where both numeric comparisons are available, keep each
                    // on its own row. A proven merged exact tip is a separate state.
                    if (isExactMergedTip || !HasDetailsRepositoryDefaultStatus) DetailsTrackingStatusLabel = shippingLabel;
                    if (isExactMergedTip) DetailsRepositoryDefaultStatusLabel = "";
                }
                PublishDetailsBranchPullRequest(prs.FirstOrDefault() is { } item ? new PullRequestItemViewModel(item) : null, repository);
                if (ProjectWorkspace.PathComparer.Equals(root, InspectorWorkingDirectory)) SetSyncedDraft(offer);
            });
        }
        catch { }
        finally
        {
            // Errors/early returns bypass normal local publication. Clear
            // only this pending presentation on the UI thread, never its successor.
            if (owner is not null)
                Dispatcher.UIThread.Post(() => FinishDetailsSavedBranchPending(version, owner));
            localFinished?.TrySetResult();
        }
    }

    internal Task RefreshDetailsBranchPickerAsync() => LoadDetailsBranchPickerAsync(null, default);

    internal async Task LoadDetailsBranchPickerAsync(Func<bool>? stillOpen, CancellationToken dismissed)
    {
        DetailsRecordedBranchTotals = "";
        var visit = ComposerDraftVisit;
        if (IsStaticPreview || CurrentProject is not { IsRemote: false } project) return;
        var root = InspectorWorkingDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        var version = ++_detailsBranchPickerVersion;
        SetSyncedDraft(null);
        ShowDetailsLocalBranchOccupancy();
        SetDetailsRemoteBranches(null, []);
        var detailsVersion = _detailsRefreshVersion;
        var recoverRename = CaptureRenameRecovery(root);
        var worktreeBranches = CaptureDetailsWorktreeBranches(root);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            Task<T> Read<T>(Func<CancellationToken, Task<T>> start) => GitDetailsReadLane.Picker.RunAsync(start, timeout.Token);

            var branch = await Read(ct => _gitWorkspace.GetCurrentBranchAsync(root, ct));
            if (string.IsNullOrWhiteSpace(branch)) return;
            var branches = await Read(ct => _gitWorkspace.ListLocalBranchesAsync(root, ct));
            var remoteBranches = await Read(ct => _gitWorkspace.ListRemoteSwitchBranchesAsync(root, ct));
            var occupancy = await Read(ct => ReadDetailsLocalBranchOccupancyAsync(root, branch, ct));
            var upstream = await Read(ct => _gitWorkspace.GetTrackingBranchStatusAsync(root, branch, ct));
            var defaultDelta = upstream is null
                ? await Read(ct => _gitWorkspace.GetNoUpstreamDefaultDeltaAsync(root, branch, ct)) : null;
            var repositoryDefault = upstream is { Ahead: not null, Behind: not null }
                ? await Read(ct => _gitWorkspace.GetRepositoryDefaultDeltaAsync(root, branch, ct)) : null;
            var behindWithLocalChanges = upstream?.Behind > 0 &&
                (await Read(ct => _gitWorkspace.ReadWorkspaceChangeSummaryAsync(root, ct))).HasChanges;
            var cleanAhead = await Read(ct => _gitWorkspace.IsCleanAheadForPushAsync(root, branch, upstream, ct));
            var possibleDefaultAhead = cleanAhead && upstream?.Label == repositoryDefault?.Label;
            var shipping = upstream is { Ahead: 0, Behind: 0 } || possibleDefaultAhead
                ? await Read(ct => _gitWorkspace.ObserveShippingBranchAsync(root, branch, ct)) : null;
            var defaultPublication = await Read(ct => GitQuickPublication.ObserveDefaultPublicationAsync(root, shipping, upstream, ct));
            if (recoverRename is not null && await Read(ct => _gitWorkspace.GetCurrentBranchAsync(root, ct)) != branch) return;
            var canUpdateWorktree = await Read(ct => IsCurrentWorktreeBranchObservationAsync(root, branch, worktreeBranches, ct));
            if (version == _detailsBranchPickerVersion && detailsVersion == _detailsRefreshVersion &&
                ReferenceEquals(CurrentProject, project) && ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory))
            {
                if (canUpdateWorktree) ApplyDetailsWorktreeBranches(worktreeBranches, branch);
                ApplyDetailsBranchSnapshot(branch, branches, upstream, defaultDelta, repositoryDefault);
                ApplyDetailsPublicationActions(upstream, behindWithLocalChanges, cleanAhead,
                    defaultPublication is { PushExisting: true } && visit != ComposerDraftVisit ? null : defaultPublication);
                recoverRename?.Invoke(branch);
                SetDetailsRemoteBranches(root, remoteBranches);
                ShowDetailsLocalBranchOccupancy(root, occupancy);

                // Do not delay the existing choices or run this comparison on
                // passive refreshes, after fetch, or after branch creation.
                bool OwnsPicker() => stillOpen?.Invoke() == true && visit == ComposerDraftVisit &&
                    version == _detailsBranchPickerVersion && detailsVersion == _detailsRefreshVersion &&
                    DetailsBranchName == branch && ReferenceEquals(CurrentProject, project) &&
                    ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory);
                if (defaultDelta is not { AheadOfDefaultCount: > 0 } || !OwnsPicker()) return;
                using var read = CancellationTokenSource.CreateLinkedTokenSource(dismissed, _hostLifetime.Token);
                if (await GitDetailsReadLane.Picker.RunAsync(ct =>
                    _gitWorkspace.GetRecordedBranchTotalsAsync(root, branch, defaultDelta, ct), read.Token) is { } totals &&
                    !read.IsCancellationRequested && OwnsPicker())
                    DetailsRecordedBranchTotals = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                        GitPublicationText("已提交 · 对比 {0} · +{1:N0} -{2:N0}", "Committed vs {0} · +{1:N0} -{2:N0}"),
                        totals.BaseLabel, totals.Insertions, totals.Deletions);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
        {
            // Keep the last observed choices if the checkout is temporarily unavailable.
        }
    }

    private sealed class ObservedBranchRows(Func<bool> ownsVisit, string projectId, string owner, string checkout,
        GitWorkspaceService.BranchLabelAliases? aliases)
        : List<KeyValuePair<string, ThreadUiState>>
    {
        public string ProjectId => projectId;
        public GitWorkspaceService.BranchLabelAliases? Aliases => aliases;
        public (string Project, string Owner, string Checkout, Func<bool> StillBound)? Binding(string path) =>
            aliases is { } evidence && evidence.Contains(path)
                ? (ProjectId, owner, checkout, () => evidence.StillMatches(path)) : null;
        public bool OwnsVisit() => ownsVisit();
        public bool StillMatches(string path) =>
            aliases is null || !aliases.Contains(path) || aliases.StillMatches(path);
    }

    private IReadOnlyList<KeyValuePair<string, ThreadUiState>> CaptureDetailsWorktreeBranches(string root)
    {
        // Root checkout threads have no owned worktree path. Never copy the
        // current branch into them or into an unrelated registered checkout.
        if (ActiveThread is not { } active || CurrentProject is not { IsRemote: false } project ||
            !File.Exists(Path.Combine(root, ".git")) ||
            _threadUiStates.GetValueOrDefault(active.ThreadId)?.WorktreePath is not { } activePath ||
            !ProjectMachine.Local.SamePath(activePath, root))
            return [];

        var visit = _composerDraftVisit;
        bool OwnsVisit() => !IsOrchestrationClosing && ReferenceEquals(CurrentProject, project) && !project.IsRemote &&
            !project.IsArchived && ActiveThread?.ThreadId == active.ThreadId && visit == _composerDraftVisit &&
            _threadUiStates.GetValueOrDefault(active.ThreadId)?.WorktreePath == activePath &&
            InspectorWorkingDirectory == root;

        var peers = Threads.Where(thread => thread.ProjectId == active.ProjectId)
            .Select(thread => KeyValuePair.Create(thread.ThreadId, _threadUiStates.GetValueOrDefault(thread.ThreadId)))
            .Where(item => item.Value?.WorktreePath is { Length: > 0 } path && Path.IsPathFullyQualified(path))
            .Select(item => KeyValuePair.Create(item.Key, item.Value!)).ToArray();
        var aliases = activePath == root && !project.IsArchived && PersistentEngine is not null &&
            active.ImportedConversation is null && _delegations.FindByChild(active.ThreadId) is null
            ? GitWorkspaceService.BranchLabelAliases.Capture(root, project.Location,
                peers.Select(row => row.Value.WorktreePath!).Where(path => path != root).Distinct(StringComparer.Ordinal),
                _hostLifetime.Token)
            : null;
        var rows = new ObservedBranchRows(OwnsVisit, active.ProjectId, active.ThreadId, root, aliases);
        var aliasBudget = 64;
        foreach (var item in peers)
        {
            var path = item.Value.WorktreePath!;
            if (ProjectMachine.Local.SamePath(path, root)) rows.Add(item);
            else if (aliasBudget > 0 && aliases?.Contains(path) == true)
            {
                rows.Add(item);
                aliasBudget--;
            }
        }
        return rows;
    }

    private async Task<bool> IsCurrentWorktreeBranchObservationAsync(string root, string branch,
        IReadOnlyList<KeyValuePair<string, ThreadUiState>> captured, CancellationToken token)
    {
        if (branch == "HEAD" || !captured.Any(row => row.Value.Branch != branch)) return false;
        if (captured is ObservedBranchRows { Aliases: { } aliases } &&
            captured.Any(row => row.Value.Branch != branch && aliases.Contains(row.Value.WorktreePath!)))
            await aliases.ConfirmAsync(_gitWorkspace, branch, token);
        // Read again after the slower diff/ref queries. SQLite's compare-and-set
        // covers metadata races, not Git changes since the first branch read.
        // This narrows the window; it does not lock the Git worktree.
        return await _gitWorkspace.GetCurrentBranchAsync(root, token) == branch;
    }

    private void ApplyDetailsWorktreeBranches(IReadOnlyList<KeyValuePair<string, ThreadUiState>> captured, string branch)
    {
        if (branch == "HEAD" || captured is not ObservedBranchRows rows || !rows.OwnsVisit()) return;
        var existing = Threads.Where(t => t.ProjectId == rows.ProjectId).Select(t => t.ThreadId).ToHashSet(StringComparer.Ordinal);
        var changed = false;
        foreach (var (id, expected) in rows)
        {
            if (expected.WorktreePath is not { } worktree || !_threadUiStates.TryGetValue(id, out var current) ||
                current.WorktreePath != worktree || current.Branch != expected.Branch || current.Branch == branch ||
                !existing.Contains(id) || !rows.StillMatches(worktree))
                continue;

            try
            {
                // A stale observation cannot move a thread which changed
                // worktree or branch in the meantime, nor reset any preference.
                if (PersistentEngine is { } engine &&
                    !engine.TryUpdateObservedWorktreeBranch(id, worktree, expected.Branch, branch, rows.Binding(worktree)))
                    continue;
            }
            catch (System.Data.Common.DbException error)
            {
                LiberCode.Helpers.AppDiagnostics.Event("worktree.observed_branch_write_failed", error);
                continue;
            }
            _threadUiStates[id] = current with { Branch = branch };
            changed = true;
        }
        if (changed) UpdateThreadRows();
    }

    private void ApplyDetailsBranchSnapshot(string branch, IReadOnlyList<string> branches, GitTrackingBranchStatus? tracking,
        GitDefaultBranchDelta? defaultDelta, GitRepositoryDefaultDelta? repositoryDefault)
    {
        if (!string.Equals(DetailsBranchName, branch, StringComparison.Ordinal))
            CurrentDetailsBranchPullRequest = null;
        DetailsBranchName = branch;
        if (branch != "HEAD") DetailsDetachedCommit = null;
        // Worktree line changes and tracking commit counts are different comparisons.
        DetailsCompareRefLabel = tracking is null ? UiText.T("仅工作树") :
            string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("工作树 · 上游 {0}"), tracking.Label);
        DetailsRepositoryDefaultStatusLabel = repositoryDefault is { Ahead: > 0 } distinct &&
            distinct.Label != tracking?.Label
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                GitPublicationText("比 {0} 多 {1:N0} 个提交", "{1:N0} ahead of {0}"), distinct.Label, distinct.Ahead)
            : "";
        DetailsTrackingStatusLabel = tracking is { Ahead: int ahead, Behind: int behind } &&
            (ahead != 0 || behind != 0 || HasDetailsRepositoryDefaultStatus)
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                GitPublicationText("本地上游记录：↑{0:N0} ↓{1:N0}", "Local tracking info: ↑{0:N0} ↓{1:N0}"), ahead, behind)
            : defaultDelta is { AheadOfDefaultCount: > 0 } comparison
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    GitPublicationText("未配置上游，比 {0} 多 {1:N0} 个提交", "No upstream · {1:N0} ahead of {0}"),
                    comparison.BaseLabel, comparison.AheadOfDefaultCount)
                : "";
        if (DetailsBranches.SequenceEqual(branches)) return;
        DetailsBranches.Clear();
        foreach (var candidate in branches) DetailsBranches.Add(candidate);
        OnPropertyChanged(nameof(VisibleDetailsBranches));
        OnPropertyChanged(nameof(VisibleDetailsRemoteBranches));
        OnPropertyChanged(nameof(HasVisibleDetailsRemoteBranches));
        NotifyDetailsBranchCreation();
    }

    private static string? DescribeShipping(GitShippingBranchSnapshot snapshot, bool exactMergedTip)
    {
        if (exactMergedTip && (snapshot.HasUpstream == false || snapshot.Tracking is { Ahead: 0, Behind: 0 }))
            return GitPublicationText("已合并 · 无待发布提交", "No commits to ship · merged");

        if (!exactMergedTip && snapshot.HasUpstream == false && snapshot.AheadOfDefault > 0)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture,
                GitPublicationText("未配置上游，比 {0} 多 {1:N0} 个提交", "No upstream · {1:N0} ahead of {0}"),
                $"{snapshot.Remote}/{snapshot.DefaultBranch}", snapshot.AheadOfDefault);

        if (snapshot.Tracking is not { Ahead: int ahead, Behind: int behind }) return null;
        if (exactMergedTip) return null; // Preserve any real upstream delta.
        return string.Format(System.Globalization.CultureInfo.CurrentCulture,
            GitPublicationText("本地上游记录：↑{0:N0} ↓{1:N0} · 比 {2} 多 {3:N0} 个提交",
                "Local tracking info: ↑{0:N0} ↓{1:N0} · {3:N0} ahead of {2}"),
            ahead, behind, $"{snapshot.Remote}/{snapshot.DefaultBranch}", snapshot.AheadOfDefault);
    }

    [RelayCommand]
    private async Task LoadDetailsRecentPullRequestsAsync()
    {
        var root = InspectorWorkingDirectory;
        if (!IsDetailsGitAvailable || string.IsNullOrWhiteSpace(root) || CurrentProject?.IsRemote == true) return;
        var version = _detailsRefreshVersion;
        var owner = ActiveThread?.ThreadId;
        var visit = _composerDraftVisit;
        _detailsChecksDraftScope = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var (items, error, repository) = await _inspectorGitHub.GetRecentPullRequestSnapshotAsync(root, timeout.Token,
                includeLocalCheckoutEvidence: owner is not null);
            if (version != _detailsRefreshVersion || !ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, root)) return;
            if (error is not null) { DetailsGitFeedback = error; return; }
            if (owner is not null && owner == ActiveThread?.ThreadId && visit == _composerDraftVisit && repository is not null)
                _detailsChecksDraftScope = new(owner, visit, version, root, repository);
            _allDetailsPullRequests = items.Select(item => new PullRequestItemViewModel(item)
            {
                OffersDetailsChecksDraft = _detailsChecksDraftScope is { } scope &&
                    _inspectorGitHub.HasBoundLocalPullRequestBranch(item) &&
                    PullRequestDraftContext.CanonicalFailedChecksUrl(item, scope.Repository) is not null
            }).ToList();
            RebuildVisibleDetailsPullRequests();
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private async Task AddDetailsFailedChecksToDraftAsync(PullRequestItemViewModel? row)
    {
        if (_detailsChecksDraftScope is not { } scope || row is not { OffersDetailsChecksDraft: true } ||
            PersistentEngine is not { } store || !MatchesView() ||
            PullRequestDraftContext.CanonicalFailedChecksUrl(row.Model, scope.Repository) is not { } url)
            return;

        bool MatchesView() => ReferenceEquals(_detailsChecksDraftScope, scope) &&
            scope.Version == _detailsRefreshVersion && scope.Visit == _composerDraftVisit &&
            ActiveThread?.ThreadId == scope.ThreadId && CanWriteMainConversation && !IsOrchestrationClosing &&
            !_archivedThreads.Contains(scope.ThreadId) && !IsBrowsingComposerHistory && !IsEditingQueuedPrompt &&
            !IsSavingCurrentComposerQueue && !ComposerImportInProgress() &&
            ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
            VisibleDetailsPullRequests.Any(item => ReferenceEquals(row, item));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            FlushComposerTextDraft();
            if (!MatchesView() || _composerTextDraftRetries.ContainsKey(scope.ThreadId)) return;
            var original = ComposerText;
            var reply = ReplyDraft;
            var attachments = Attachments.ToArray();
            var guard = store.ReadComposerDraftWriteGuard(scope.ThreadId);
            var stored = store.ReadFullComposerDraftState(scope.ThreadId);
            var localFiles = CachedDraftAttachments();
            if ((guard.Body ?? "") != original ||
                guard.ReplyTurnId != (reply is null ? null : ToolStepCitation.StorageKey(reply)) ||
                localFiles.Length != Attachments.Count ||
                !(stored?.Attachments ?? []).SequenceEqual(localFiles))
            {
                DetailsGitFeedback = UiText.T("当前草稿已变更，未加入拉取请求。");
                return;
            }
            if (original.Contains(url, StringComparison.Ordinal)) return;
            // The Git recheck is local and read-only. Retain the exact draft
            // snapshot over that await rather than adopting a sibling edit.
            if (await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(scope.Directory, row.Model, deadline.Token) is not { } bound ||
                bound.Repository != scope.Repository || !MatchesView()) return;
            var request = UiText.T("请检查并修复这个拉取请求中失败的检查：") + "\n" + url;
            var body = original.Length == 0 ? request : original + "\n\n" + request;
            if (!MatchesView() || ComposerText != original || ReplyDraft != reply || !Attachments.SequenceEqual(attachments) ||
                !ComposerSubmissionValidator.ValidateProviderTurn(body, reply).CanDispatch ||
                !store.TryReplaceComposerDraftBody(scope.ThreadId, guard, body))
            {
                if (MatchesView()) DetailsGitFeedback = UiText.T("当前草稿已变更，未加入拉取请求。");
                return;
            }
            SetComposerDraftFields(body, reply, persist: false);
            DetailsGitFeedback = UiText.T("已加入当前草稿，未发送。");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        catch (Exception error) when (error is System.Data.Common.DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (MatchesView()) DetailsGitFeedback = UiText.T("当前草稿已变更，未加入拉取请求。");
        }
    }

    private void RebuildVisibleDetailsPullRequests()
    {
        VisibleDetailsPullRequests.Clear();
        var count = IsDetailsPullRequestsExpanded ? _allDetailsPullRequests.Count : Math.Min(1, _allDetailsPullRequests.Count);
        for (var i = 0; i < count; i++)
            VisibleDetailsPullRequests.Add(_allDetailsPullRequests[i]);
        OnPropertyChanged(nameof(HasDetailsPullRequests));
        OnPropertyChanged(nameof(HasMoreDetailsPullRequests));
        OnPropertyChanged(nameof(DetailsMorePullRequestsLabel));
    }

    [RelayCommand]
    private void ToggleMoreDetailsPullRequests()
    {
        IsDetailsPullRequestsExpanded = !IsDetailsPullRequestsExpanded;
        RebuildVisibleDetailsPullRequests();
    }

    [RelayCommand]
    private void OpenWorkspaceInEditor()
    {
        if (IsDetailsRemoteEditor)
        {
            OpenBoundRemoteWorkspaceInEditor();
            return;
        }
        var root = InspectorWorkingDirectory;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            OpenPathInConfiguredEditor(root);
    }

    [RelayCommand]
    private void OpenWorkspaceInFinder()
    {
        var root = InspectorWorkingDirectory;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                    Process.Start(new ProcessStartInfo("open", $"\"{root}\"") { UseShellExecute = false });
                else if (OperatingSystem.IsWindows())
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = false });
                else if (OperatingSystem.IsLinux())
                    OpenLinuxDesktopResource(Path.GetFullPath(root));
                else
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{root}\"") { UseShellExecute = false });
            }
            catch { }
        }
    }

    [RelayCommand]
    private Task SwitchDetailsBranchAsync(string? branch) => SwitchDetailsBranchCoreAsync(branch, null);

    [RelayCommand]
    private Task SwitchDetailsRemoteBranchAsync(GitRemoteBranchChoice? choice) =>
        choice is not null && _detailsRemoteBranches.Contains(choice) &&
        ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, _detailsRemoteBranchesCheckout)
            ? SwitchDetailsBranchCoreAsync(choice.Branch, choice) : Task.CompletedTask;

    private async Task SelectDetailsDraftWorktreeBaseAsync(WorktreeDraftOptions options, string? branch)
    {
        if (branch is null || IsStaticPreview || IsOrchestrationClosing || IsOverlayOpen ||
            DraftProject is not { IsRemote: false, IsArchived: false } project ||
            !options.CanBrowseBaseReferences || options.WorktreeBlocked ||
            !VisibleDetailsBranches.Contains(branch) || !DetailsLocalBranchCanSwitch(branch))
            return;
        var root = InspectorWorkingDirectory;
        if (!ProjectMachine.Local.SamePath(root, project.Location)) return;

        var visit = ComposerDraftVisit;
        var mode = options.WorkspaceMode;
        var previous = options.BaseBranch;
        var priorReference = options.SelectedBaseReference;
        var fullRef = "refs/heads/" + branch;
        if (!NewThreadDraftPreferences.IsSafeBaseBranch(fullRef)) return;
        bool Current() => !IsOrchestrationClosing && !IsOverlayOpen &&
            ActiveThread is null && IsNamedProjectDraft && ComposerDraftVisit == visit &&
            ReferenceEquals(DraftProject, project) && ReferenceEquals(CurrentProject, project) &&
            ReferenceEquals(ComposerWorktreeOptions, options) && options.UsesWorktree && !options.WorktreeBlocked &&
            ReferenceEquals(options.WorkspaceMode, mode) && options.BaseBranch == previous &&
            options.SelectedBaseReference == priorReference && DetailsLocalBranchCanSwitch(branch) &&
            ProjectMachine.Local.SamePath(InspectorWorkingDirectory, root);
        if (!Current()) return;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var choices = await options.ReadBaseReferencesAsync(budget.Token);
            if (budget.IsCancellationRequested || !Current() || project.IsArchived || project.IsRemote ||
                !choices.Any(choice => choice.FullName == fullRef && choice.Label == branch))
                return;
            options.RestoreBaseBranch(branch, fullRef);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task SwitchDetailsBranchCoreAsync(string? branch, GitRemoteBranchChoice? remote)
    {
        if (remote is null && IsNamedProjectDraft && ActiveThread is null &&
            ComposerWorktreeOptions is { UsesWorktree: true } worktreeDraft)
        {
            // A local branch in the side card selects a base for this independent
            // draft, not a checkout. Stale or ineligible choices never fall through.
            await SelectDetailsDraftWorktreeBaseAsync(worktreeDraft, branch);
            return;
        }
        if (string.IsNullOrWhiteSpace(branch) || remote is null && branch == DetailsBranchName || IsStaticPreview ||
            CurrentProject is not { IsRemote: false } project) return;
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        var threadId = ActiveThread?.ThreadId;
        var visit = _composerDraftVisit;
        DetailsGitFeedback = "";

        // Two conversations can share a checkout. Returning to the same conversation
        // after a visit elsewhere must not authorize its previous local switch.
        bool MatchesView() => CurrentProject is { IsRemote: false } &&
            (remote is not null || !IsOrchestrationClosing && ReferenceEquals(CurrentProject, project) &&
                ActiveThread?.ThreadId == threadId && _composerDraftVisit == visit) &&
            LiberCode.Core.Projects.ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory);

        string? checkout = null;
        var ownsSwitch = false;
        try
        {
            checkout = await _gitWorkspace.GetRepositoryRootAsync(root, _hostLifetime.Token);
            if (remote is null && !MatchesView()) return;
            bool PullInProgress() => checkout is not null && _detailsPullCheckouts.Contains(checkout);
            bool CanSwitch() => MatchesView() && !PullInProgress();
            if (checkout is not null && !PullInProgress())
            {
                ownsSwitch = _detailsSwitchCheckouts.Add(checkout);
                if (!ownsSwitch) return;
            }
            var result = PullInProgress() ? new GitBranchSwitchResult(false, WorkspaceChanged: true)
                : remote is not null
                    ? await _gitWorkspace.SwitchRemoteBranchWhenIdleAsync(root, remote, CaptureGitBusyCheckouts, CanSwitch, _hostLifetime.Token)
                    : await _gitWorkspace.SwitchBranchWhenIdleAsync(root, branch, CaptureGitBusyCheckouts, CanSwitch, _hostLifetime.Token);
            if (!MatchesView()) return;
            if (result.WorkspaceChanged && PullInProgress())
            {
                DetailsGitFeedback = UiText.T("此工作区正在拉取，完成后再切换分支。");
                return;
            }
            if (result.Switched)
            {
                DetailsBranchName = branch;
                DetailsGitFeedback = "";
                RefreshThreadDetails();
            }
            else if (result.BlockingThreadTitle is { } title)
            {
                DetailsGitFeedback = result.SecondBlockingThreadTitle is { } second
                    ? string.Format(GitPublicationText("线程“{0}”和“{1}”仍在此工作区运行，未切换分支。请等待任务结束，或使用独立工作树。",
                        "'{0}' and '{1}' are still working in this checkout. Wait for them to finish, or use a worktree for a separate branch."),
                        title, second)
                    : string.Format(UiText.T("线程“{0}”仍在此工作区运行，未切换分支。"), title);
            }
            else if (result.WorkspaceChanged)
            {
                DetailsGitFeedback = UiText.T("工作区状态已变更，未切换分支。请重试。");
            }
            else if (result.RemoteBranchCollision)
            {
                DetailsGitFeedback = UiText.T("已有同名本地分支，且未跟踪所选远端分支。请选择本地分支。");
            }
            else if (result.IndexLocked)
            {
                DetailsGitFeedback = UiText.T("Git 索引已锁定。请等待其他 Git 操作完成后重试。");
            }
            else if (result.UntrackedFilesWouldBeOverwritten)
            {
                DetailsGitFeedback = UiText.T("切换分支会覆盖本地未跟踪的文件。请先将冲突文件移走，再重试。");
            }
            else if (result.LocalChangesWouldBeOverwritten)
            {
                DetailsGitFeedback = UiText.T("本地改动会被覆盖，未切换分支。请先提交或储藏改动，再重试。");
            }
            else
            {
                DetailsGitFeedback = UiText.T("切换分支失败。");
            }
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (MatchesView()) DetailsGitFeedback = UiText.T("切换分支失败。");
        }
        finally
        {
            if (ownsSwitch) _detailsSwitchCheckouts.Remove(checkout!);
        }
    }

    private IReadOnlyList<GitBusyCheckout> CaptureGitBusyCheckouts()
    {
        var busy = new List<GitBusyCheckout>();
        foreach (var thread in Threads.Where(thread => HasArchiveBlockingRun(thread) || thread.Status == ThreadStatus.Waiting))
        {
            if (Projects.FirstOrDefault(project => project.Id == thread.ProjectId && !project.IsRemote)
                is not { } project) continue;
            var directory = ComposerDirectory(thread);
            var atBase = LiberCode.Core.Projects.ProjectMachine.Local.SamePath(directory, project.Location);
            var ordinaryBase = atBase && !project.IsArchived && !_archivedThreads.Contains(thread.ThreadId) &&
                thread is { IsBorrowedWorktree: false, LocalSideChatParentId: null, ImportedConversation: null, ForkedFrom: null } &&
                _delegations.FindByChild(thread.ThreadId) is null &&
                _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is null or "";
            busy.Add(new(directory, thread.Title)
            {
                ThreadId = thread.ThreadId,
                CanDiscoverChildRepositories = ordinaryBase
            });
            // Tracked folders belong to the base checkout, not to a
            // thread working in its own isolated worktree.
            if (atBase)
                foreach (var folder in project.Configuration.Folders.Take(LiberCode.Core.Projects.ProjectWorkspace.MaximumTrackedFolders))
                    if (LiberCode.Core.Projects.ProjectWorkspace.ResolveFolder(project.Location, folder.Path) is { } path && Directory.Exists(path))
                        busy.Add(new(path, thread.Title) { ThreadId = thread.ThreadId });
            // A task container can own several checkouts without itself
            // being a Git checkout. Use its registered paths, not a
            // broader path prefix that would include unrelated repos.
            if (PersistentEngine?.ReadManagedWorktree(directory) is { Host: null or "" } task)
                foreach (var checkout in task.Checkouts)
                    busy.Add(new(checkout.Path, thread.Title) { ThreadId = thread.ThreadId });
        }
        return busy;
    }

    private readonly GitQuickPublication _detailsPublication = new(new GitPublicationJournal(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "git-publication")));
    private bool _detailsPublicationPending;

    internal async Task PublishDetailsAsync(bool includeCommit, Func<GitQuickPublicationPlan, Task<bool>> confirm,
        Func<bool> viewIsCurrent, bool fromPrimary = false)
    {
        if (DetailsPublicationBlocked || IsStaticPreview || CurrentProject is not { IsRemote: false, Location.Length: > 0 } ||
            !viewIsCurrent() || !Directory.Exists(InspectorWorkingDirectory)) return;
        var checkout = InspectorWorkingDirectory;
        var checkoutThread = ActiveThread?.ThreadId;
        var project = CurrentProject;
        var trackedDefaultPush = fromPrimary && !includeCommit && _defaultPublication is { PushExisting: true };
        var observed = includeCommit || trackedDefaultPush ? _defaultPublication : null;
        var visit = _composerDraftVisit;
        if ((includeCommit || fromPrimary) && !DetailsCanInvokePrimaryPublication ||
            fromPrimary && !includeCommit && !DetailsOfferPushOnly ||
            trackedDefaultPush && !OwnsTrackedDefaultPush(observed)) return;
        bool MatchesView() => viewIsCurrent() && ReferenceEquals(CurrentProject, project) &&
            (!(includeCommit || trackedDefaultPush) || visit == _composerDraftVisit && ReferenceEquals(observed, _defaultPublication)) &&
            (!trackedDefaultPush || OwnsTrackedDefaultPush(observed)) &&
            checkoutThread == ActiveThread?.ThreadId && LiberCode.Core.Projects.ProjectMachine.Local.SamePath(checkout, InspectorWorkingDirectory);

        async Task<bool> MatchesDefaultAsync(GitQuickPublicationPlan plan)
        {
            if (observed is null) return true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                if (observed.Matches(plan) && DetailsBranchName == observed.Snapshot.Branch &&
                    await _gitWorkspace.ObserveShippingBranchAsync(checkout, observed.Snapshot.Branch, timeout.Token)
                        is { } current && current == observed.Snapshot)
                {
                    // A clean-default primary is only permission to review the
                    // existing commit. Refuse a changed clean status, endpoint or
                    // tracking route both before and after explicit confirmation.
                    if (!trackedDefaultPush ||
                        await GitQuickPublication.ObserveDefaultPublicationAsync(checkout, current, current.Tracking, timeout.Token)
                            is { PushExisting: true } fresh && fresh.Matches(plan))
                        return MatchesView();
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
            {
                // An incomplete observation must not route a default action to a new target.
            }
            if (MatchesView()) DetailsGitFeedback = DescribeQuickPublication(GitQuickPublicationStatus.Stale);
            return false;
        }

        _detailsPublicationPending = true;
        try
        {
            var result = await _detailsPublication.PrepareAsync(checkout, includeCommit, _hostLifetime.Token);
            if (!MatchesView()) return;
            if (result.Plan is not { } plan)
            {
                DetailsGitFeedback = DescribeQuickPublication(result.Status);
                return;
            }
            if (!await MatchesDefaultAsync(plan) || !await confirm(plan) || !MatchesView()) return;
            const string heads = "refs/heads/";
            var reviewedBranch = plan.Branch.StartsWith(heads, StringComparison.Ordinal) ? plan.Branch[heads.Length..] : plan.Branch;
            var symbolic = await ProjectMachine.Local.RunAsync(plan.Checkout, "git", ["symbolic-ref", "--quiet", "HEAD"],
                _hostLifetime.Token);
            if (!MatchesView()) return;
            // Read the full ref; a branch and tag can share a short name.
            if (symbolic.ExitCode == 1 || symbolic.ExitCode == 0 &&
                !string.Equals(heads + reviewedBranch, symbolic.StdOut.TrimEnd('\r', '\n'), StringComparison.Ordinal))
            {
                DetailsGitFeedback = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    GitPublicationText("分支“{0}”当前未检出，未推送。", "Branch {0} is no longer checked out. Nothing was pushed."),
                    reviewedBranch);
                RefreshThreadDetails();
                return;
            }
            if (!await MatchesDefaultAsync(plan)) return;
            DetailsGitFeedback = includeCommit ? UiText.T("正在提交并推送…") : UiText.T("正在推送…");
            var status = await _detailsPublication.ExecuteConfirmedAsync(plan, MatchesView, _hostLifetime.Token);
            if (!MatchesView()) return;
            DetailsGitFeedback = DescribeQuickPublication(status, plan.Branch, plan.Remote, plan.RemoteBranch);
            RefreshThreadDetails();
            if (plan.Staged is not null && IsRightPanelOpen && IsDiffTab &&
                status is GitQuickPublicationStatus.Pushed or GitQuickPublicationStatus.AlreadyPushed
                    or GitQuickPublicationStatus.CommittedWithoutPush or GitQuickPublicationStatus.CommittedPushUnconfirmed
                    or GitQuickPublicationStatus.CommittedPushRejectedByRemote or GitQuickPublicationStatus.CommittedPushRejectedNonFastForward)
                RefreshDiffFiles();
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        finally { _detailsPublicationPending = false; }
    }

    public string GitResumePushLabel => GitPublicationText("续推已确认提交", "Resume Confirmed Push");
    public string GitCreatePullRequestLabel => GitPublicationText("创建或检查拉取请求", "Create or Check Pull Request");

    internal async Task ContinueDetailsPublicationAsync(bool pullRequest, Func<GitQuickPublicationReceipt, Task<bool>> reviewPush,
        Func<GitPullRequestReview, Task<bool>> reviewPullRequest, Func<bool> viewIsCurrent)
    {
        if (DetailsPublicationBlocked || IsStaticPreview || CurrentProject is not { IsRemote: false, Location.Length: > 0 } ||
            !viewIsCurrent() || !Directory.Exists(InspectorWorkingDirectory)) return;
        var checkout = InspectorWorkingDirectory;
        var checkoutThread = ActiveThread?.ThreadId;
        var project = CurrentProject;
        bool MatchesView() => viewIsCurrent() && ReferenceEquals(CurrentProject, project) &&
            checkoutThread == ActiveThread?.ThreadId && LiberCode.Core.Projects.ProjectMachine.Local.SamePath(checkout, InspectorWorkingDirectory);

        _detailsPublicationPending = true;
        try
        {
            if (!pullRequest)
            {
                if (await _detailsPublication.GetCurrentReceiptAsync(checkout, _hostLifetime.Token) is not { } receipt)
                {
                    if (MatchesView()) DetailsGitFeedback = GitPublicationText("没有与当前工作区和分支匹配的推送记录。",
                        "No confirmed publication matches this checkout and branch.");
                    return;
                }
                if (!MatchesView()) return;
                if (receipt.Pushed)
                {
                    DetailsGitFeedback = GitPublicationText("正在核对已确认的远端分支…", "Checking the previously confirmed remote branch…");
                    var checkedStatus = await _detailsPublication.ResumePushConfirmedAsync(receipt, MatchesView, _hostLifetime.Token);
                    if (!MatchesView()) return;
                    DetailsGitFeedback = DescribeQuickPublication(checkedStatus, receipt.Branch, receipt.Remote, receipt.Destination);
                    return;
                }
                if (!await reviewPush(receipt) || !MatchesView()) return;
                DetailsGitFeedback = GitPublicationText("正在核对远端并续推…", "Checking the remote before resuming…");
                var outcome = await _detailsPublication.ResumePushConfirmedAsync(receipt, MatchesView, _hostLifetime.Token);
                if (!MatchesView()) return;
                DetailsGitFeedback = DescribeQuickPublication(outcome, receipt.Branch, receipt.Remote, receipt.Destination);
                RefreshThreadDetails();
                return;
            }

            var result = await _detailsPublication.PreparePullRequestAsync(checkout, _hostLifetime.Token);
            if (!MatchesView()) return;
            if (result.Review is { } review)
            {
                if (!await reviewPullRequest(review) || !MatchesView()) return;
                DetailsGitFeedback = GitPublicationText("正在检查拉取请求…", "Checking the pull request…");
                result = await _detailsPublication.CreatePullRequestConfirmedAsync(review, MatchesView, _hostLifetime.Token);
                if (!MatchesView()) return;
            }
            DetailsGitFeedback = result.Status switch
            {
                GitPullRequestPublicationStatus.Created => GitPublicationText("已创建拉取请求：", "Pull request created: ") + result.Url,
                GitPullRequestPublicationStatus.Existing => GitPublicationText("已存在拉取请求：", "Existing pull request: ") + result.Url,
                GitPullRequestPublicationStatus.AwaitingConfirmation => GitPublicationText(
                    "拉取请求结果未确认。再次检查只会查找现有请求，不会重复创建。",
                    "Pull request creation is unconfirmed. Checking again will only look for an existing pull request."),
                GitPullRequestPublicationStatus.Stale => GitPublicationText(
                    "分支、GitHub 仓库或已推送提交已变化，未创建拉取请求。",
                    "The branch, GitHub repository, or published commit changed. No pull request was created."),
                _ => GitPublicationText(
                    "无法确认 GitHub 上同仓库的已推送分支。请检查推送记录、gh 登录状态和仓库权限。",
                    "Could not verify the pushed branch in the same GitHub repository. Check your push, gh sign-in, and repository permissions.")
            };
            RefreshThreadDetails();
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        finally { _detailsPublicationPending = false; }
    }

    internal static string GitPublicationText(string chinese, string english) => UiText.IsEnglish ? english : chinese;

    private static string DescribeQuickPublication(GitQuickPublicationStatus status, string branch, string remote,
        string destination)
    {
        static string ShortBranch(string value) => value.StartsWith("refs/heads/", StringComparison.Ordinal)
            ? value["refs/heads/".Length..] : value;
        var route = $"{ShortBranch(branch)} → {remote}/{ShortBranch(destination)}";
        return status switch
        {
            GitQuickPublicationStatus.Pushed => GitPublicationText($"推送成功：{route}。", $"Push succeeded: {route}."),
            GitQuickPublicationStatus.AlreadyPushed => GitPublicationText(
                $"已确认远端收到此提交，未重复推送：{route}。",
                $"This commit is already confirmed as pushed; nothing was sent again: {route}."),
            GitQuickPublicationStatus.ConfirmedDestinationMissing => GitPublicationText(
                $"远端已没有此前确认的分支：{route}。未重新推送。", $"The previously confirmed remote branch is gone: {route}. Nothing was pushed."),
            GitQuickPublicationStatus.ConfirmedDestinationChanged => GitPublicationText(
                $"远端分支已不在此前确认的提交上：{route}。未重新推送。",
                $"The remote branch no longer points to the previously confirmed commit: {route}. Nothing was pushed."),
            _ => DescribeQuickPublication(status)
        };
    }

    private static string DescribeQuickPublication(GitQuickPublicationStatus status) => status switch
    {
        GitQuickPublicationStatus.NoStagedChanges => GitPublicationText(
            "没有已暂存的改动。请先暂存要提交的文件，未暂存的文件不会自动加入。",
            "No staged changes. Stage the files you want to commit; unstaged files are not added automatically."),
        GitQuickPublicationStatus.IndexBusy => GitPublicationText(
            "Git 索引正被其他操作使用。请等待操作结束后重新确认。",
            "The Git index is busy. Wait for the other operation and review again."),
        GitQuickPublicationStatus.Stale or GitQuickPublicationStatus.WorkspaceChanged => GitPublicationText(
            "工作区、分支、暂存内容或推送目标已变更。未执行推送，请重新确认。",
            "The workspace, branch, staged changes, or push target changed. Nothing was pushed; review again."),
        GitQuickPublicationStatus.CommitFailed => GitPublicationText(
            "无法确认提交成功，未推送。请在 Git 中检查提交、提交检查或签名状态。",
            "The commit could not be confirmed and was not pushed. Check the commit, hooks, or signing in Git."),
        GitQuickPublicationStatus.CommittedWithoutPush => GitPublicationText(
            "Git 已尝试提交，但提交内容、分支或推送目标无法再次确认。未推送，请检查本地提交。",
            "Git attempted the commit, but its contents, branch, or target could not be confirmed. Nothing was pushed; check the local commit."),
        GitQuickPublicationStatus.PushRejectedByRemote => GitPublicationText(
            "远端拒绝了推送。请检查权限或分支规则。",
            "The remote rejected the push. Check permissions or branch rules."),
        GitQuickPublicationStatus.PushRejectedNonFastForward => GitPublicationText(
            "远端分支已有不同的提交。请先拉取或变基，再重新确认推送。",
            "The remote branch has different commits. Pull or rebase before reviewing another push."),
        GitQuickPublicationStatus.CommittedPushRejectedByRemote => GitPublicationText(
            "本地提交已保存，但远端拒绝了推送。请检查权限或分支规则。",
            "The local commit was saved, but the remote rejected the push. Check permissions or branch rules."),
        GitQuickPublicationStatus.CommittedPushRejectedNonFastForward => GitPublicationText(
            "本地提交已保存，但远端分支已有不同的提交。请先拉取或变基，再重新确认推送。",
            "The local commit was saved, but the remote branch has different commits. Pull or rebase before reviewing another push."),
        GitQuickPublicationStatus.CommittedPushUnconfirmed => GitPublicationText(
            "已在本地提交，但无法确认推送成功。请检查远端；不会自动重试。",
            "The local commit succeeded, but the push could not be confirmed. Check the remote; it was not retried."),
        GitQuickPublicationStatus.PushUnconfirmed => GitPublicationText(
            "无法确认推送成功。请检查远端和本地提交；不会自动重试。",
            "The push could not be confirmed. Check the remote and local commit; it was not retried."),
        GitQuickPublicationStatus.Pushed => GitPublicationText("推送成功。", "Push succeeded."),
        GitQuickPublicationStatus.AlreadyPushed => GitPublicationText("已确认远端收到此提交，未重复推送。", "This commit is already confirmed as pushed; nothing was sent again."),
        GitQuickPublicationStatus.RemoteUnverified => GitPublicationText("无法核对远端，未重复发送。", "Could not verify the remote. Nothing was resent."),
        GitQuickPublicationStatus.ReceiptUnavailable => GitPublicationText("无法读取或保存本机推送记录，未执行推送。", "Could not read or save the local publication receipt. Nothing was pushed."),
        _ => GitPublicationText(
            "无法确认唯一且受支持的上游推送目标。请检查绑定的上游分支、推送地址和工作区状态。",
            "A unique supported upstream could not be confirmed. Check the upstream branch, push URL, and checkout."),
    };

    [RelayCommand]
    private async Task GitPullDetailsAsync()
    {
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        string? checkout = null;
        var acquired = false;
        bool MatchesView() => CurrentProject is { IsRemote: false } &&
            ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory);
        try
        {
            checkout = await _gitWorkspace.GetRepositoryRootAsync(root, _hostLifetime.Token);
            if (!MatchesView() || checkout is null) return;
            if (_detailsSwitchCheckouts.Contains(checkout))
            {
                DetailsGitFeedback = UiText.T("此工作区正在切换分支，完成后再拉取。");
                return;
            }
            acquired = _detailsPullCheckouts.Add(checkout);
            if (!acquired) return;
            DetailsGitFeedback = UiText.T("正在拉取…");
            var (ok, err) = await RunQuickGitAsync(checkout, ["pull"]);
            if (!MatchesView()) return;
            DetailsGitFeedback = ok && err.Length == 0 ? UiText.T("拉取成功。") : err;
            RefreshThreadDetails();
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (MatchesView()) DetailsGitFeedback = UiText.T("无法启动 git。");
        }
        finally
        {
            if (acquired) _detailsPullCheckouts.Remove(checkout!);
        }
    }

    private static async Task<(bool Ok, string Message)> RunQuickGitAsync(string root, string[] args)
    {
        try
        {
            var environment = new Dictionary<string, string>
            {
                ["LC_ALL"] = "C",
                ["GIT_TERMINAL_PROMPT"] = "0"
            };
            string? upstreamLabel = null;
            if (args is ["pull"])
            {
                var target = await ReadExactPullTargetAsync(root, environment);
                if (target.Detached)
                    return (false, GitPublicationText("当前处于分离的 HEAD。请切换到有上游的分支后再拉取。",
                        "Cannot pull from detached HEAD. Switch to a branch with an upstream first."));
                if (target.Remote is not { } remote || target.RemoteBranch is not { } mergeRef)
                    return (false, GitPublicationText("未能确认当前分支的上游。请先配置唯一的上游，再拉取。",
                        "No upstream could be confirmed for this branch. Configure a single upstream before pulling."));
                if (target.CheckoutChanged) return (false, UiText.T("拉取前分支已切换，请重试。"));
                args = ["pull", "--", remote, mergeRef];
                // The configured merge ref names the source even if the
                // tracking ref has not yet been created in this checkout.
                const string prefix = "refs/heads/";
                var branch = mergeRef[prefix.Length..];
                upstreamLabel = remote == "." ? branch : $"{remote}/{branch}";
            }
            var result = await ProjectMachine.Local.RunAsync(root, "git", args, CancellationToken.None,
                environment: environment);
            if (result.ExitCode == 0)
                return (true, upstreamLabel is null ? "" : string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    GitPublicationText("已从上游“{0}”拉取。", "Pulled from upstream {0}."), upstreamLabel));
            // Keep Git output local; it can contain the configured URL,
            // credentials, or a private filesystem path.
            var canNotReachRemote = new[]
            {
                "could not read from remote repository", "does not appear to be a git repository",
                "could not resolve host", "authentication failed", "failed to connect", "permission denied"
            }.Any(marker => result.StdErr.Contains(marker, StringComparison.OrdinalIgnoreCase));
            var errorLines = result.StdErr.Split('\n');
            var label = errorLines.Any(line =>
                line.StartsWith("error: cannot lock ref 'refs/", StringComparison.Ordinal) ||
                line.StartsWith("fatal: cannot lock ref 'refs/", StringComparison.Ordinal))
                ? GitPublicationText("无法更新本地 Git 引用（Git 退出码 {0}）。等其他 Git 操作完成后再重试。",
                    "Git could not update a local Git reference (Git exit code {0}). Wait for other Git operations to finish, then retry.")
                : errorLines.Any(line => line.StartsWith("fatal: couldn't find remote ref ", StringComparison.Ordinal))
                    ? GitPublicationText("远端已不存在所跟踪的分支（Git 退出码 {0}）。请核对当前分支的上游设置。",
                        "The tracked branch no longer exists on the remote (Git exit code {0}). Check this branch's upstream setting.")
                    : UiText.T(canNotReachRemote
                        ? "无法访问远端仓库（Git 退出码 {0}）。请检查远端地址、网络和权限。"
                        : "拉取失败（Git 退出码 {0}）。请检查上游分支和本地改动。");
            return (false, string.Format(System.Globalization.CultureInfo.CurrentCulture, label, result.ExitCode));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (false, UiText.T("无法启动 git。"));
        }
    }

    private static async Task<(string? Remote, string? RemoteBranch, bool CheckoutChanged, bool Detached)> ReadExactPullTargetAsync(
        string root, IReadOnlyDictionary<string, string> environment)
    {
        // User requested a pull of the selected branch, not a fetch of every
        // configured ref. Keep normal pull merge/rebase behavior.
        async Task<string?> SingleLineAsync(params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(root, "git", args, CancellationToken.None,
                environment: environment);
            var value = result.StdOut.TrimEnd('\r', '\n');
            return result.ExitCode == 0 && value.Length != 0 && !value.Any(char.IsControl) ? value : null;
        }

        async Task<string?> SingleConfigValueAsync(string key)
        {
            var result = await ProjectMachine.Local.RunAsync(root, "git",
                ["config", "--null", "--get-all", key], CancellationToken.None, environment: environment);
            var raw = result.StdOut;
            if (result.ExitCode != 0 || raw.Length < 2 || raw.IndexOf('\0') != raw.Length - 1) return null;
            var value = raw[..^1];
            return value.Any(char.IsControl) ? null : value;
        }

        const string localPrefix = "refs/heads/";
        var symbolic = await ProjectMachine.Local.RunAsync(root, "git", ["symbolic-ref", "--quiet", "HEAD"],
            CancellationToken.None, environment: environment);
        if (symbolic.ExitCode == 1) return (null, null, false, true);
        var reference = symbolic.StdOut.TrimEnd('\r', '\n');
        if (symbolic.ExitCode != 0 || !reference.StartsWith(localPrefix, StringComparison.Ordinal) ||
            reference.Length == localPrefix.Length || reference.Any(char.IsControl)) return default;
        var branch = reference[localPrefix.Length..];
        var remote = await SingleConfigValueAsync($"branch.{branch}.remote");
        var remoteBranch = await SingleConfigValueAsync($"branch.{branch}.merge");
        if (remote is null || remoteBranch is null || !remoteBranch.StartsWith(localPrefix, StringComparison.Ordinal))
            return default;
        if (remote != "." && await SingleConfigValueAsync($"remote.{remote}.url") is null)
            return default;
        var refFormat = await ProjectMachine.Local.RunAsync(root, "git", ["check-ref-format", remoteBranch],
            CancellationToken.None, environment: environment);
        if (refFormat.ExitCode != 0) return default;
        return (remote, remoteBranch, await SingleLineAsync("symbolic-ref", "--quiet", "HEAD") != reference, false);
    }

}
