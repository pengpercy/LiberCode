using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _prLocalCheckoutVisit;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPullRequestLocalCheckoutStatus))]
    private string _pullRequestLocalCheckoutStatus = "";
    public bool HasPullRequestLocalCheckoutStatus => PullRequestLocalCheckoutStatus.Length != 0;
    public bool ShowsOpenPullRequestLocalBranch => IsRightPanelOpen && IsPullRequestTab &&
        CanOpenSelectedLocalPullRequestBranch(SelectedPullRequest);

    private bool CanOpenSelectedLocalPullRequestBranch(PullRequestItemViewModel? row) =>
        !IsStaticPreview && !IsImportedPreview && !_showingOfflinePullRequestList &&
        CurrentProject is { IsRemote: false, IsArchived: false } &&
        row is { IsMerged: false, IsClosed: false } && ReferenceEquals(SelectedPullRequest, row) &&
        InspectorRecentPullRequests.Any(current => ReferenceEquals(row, current)) &&
        _inspectorGitHub.HasBoundLocalPullRequestBranch(row.Model);

    private void InvalidateOpenPullRequestLocalBranch()
    {
        ++_prLocalCheckoutVisit;
        CancelBorrowExistingWorktree();
        PullRequestLocalCheckoutStatus = "";
        OnPropertyChanged(nameof(ShowsOpenPullRequestLocalBranch));
    }

    [RelayCommand]
    private async Task OpenPullRequestLocalBranchAsync(PullRequestItemViewModel? row)
    {
        if (!ShowsOpenPullRequestLocalBranch || row is null || !ReferenceEquals(SelectedPullRequest, row) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            InspectorWorkingDirectory is not { Length: > 0 } directory) return;
        var visit = ++_prLocalCheckoutVisit;
        var composerVisit = _composerDraftVisit;
        var ownerThread = ActiveThread?.ThreadId;
        var ct = _hostLifetime.Token;
        bool StillOwns() => visit == _prLocalCheckoutVisit && composerVisit == _composerDraftVisit &&
            ownerThread == ActiveThread?.ThreadId && ReferenceEquals(CurrentProject, project) &&
            ProjectMachine.Local.SamePath(InspectorWorkingDirectory, directory) && IsRightPanelOpen && IsPullRequestTab &&
            CanOpenSelectedLocalPullRequestBranch(row) && !ct.IsCancellationRequested;

        string? lockedCheckout = null;
        PullRequestLocalCheckoutStatus = "";
        try
        {
            var captured = await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(directory, row.Model, ct);
            if (!StillOwns()) return;
            if (captured is null)
            {
                PullRequestLocalCheckoutStatus = UiText.T("无法确认此拉取请求的本地分支。");
                return;
            }
            if (_detailsPullCheckouts.Contains(captured.Checkout) || !_detailsSwitchCheckouts.Add(captured.Checkout))
            {
                PullRequestLocalCheckoutStatus = UiText.T("此工作区正在进行另一项 Git 操作。");
                return;
            }
            lockedCheckout = captured.Checkout;

            async Task<bool> StillAuthorized(CancellationToken token)
            {
                if (!StillOwns() || _detailsPullCheckouts.Contains(captured.Checkout)) return false;
                var current = await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(directory, row.Model, token);
                return ReferenceEquals(current, captured) && StillOwns() &&
                    !_detailsPullCheckouts.Contains(captured.Checkout);
            }

            var result = await _gitWorkspace.OpenObservedLocalPullRequestBranchAsync(captured.Checkout, captured.Branch,
                captured.HeadObject, CaptureGitBusyCheckouts, StillOwns, StillAuthorized, ct);
            if (!StillOwns()) return;
            PullRequestLocalCheckoutStatus = UiText.T(result.IsOnPullRequestHead switch
            {
                true => "已打开拉取请求的本地分支。",
                false => "已打开本地分支；包含尚未发布的提交。",
                _ when result.Switch.LocalChangesWouldBeOverwritten => "本地文件存在冲突，未打开拉取请求分支。",
                _ => "无法确认本地分支打开结果。未执行重置或拉取。"
            });
            if (result.Opened)
            {
                DetailsBranchName = captured.Branch;
                if (IsThreadDetailsOpen) RefreshThreadDetails();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (StillOwns()) PullRequestLocalCheckoutStatus = UiText.T("无法确认本地分支打开结果。未执行重置或拉取。");
        }
        finally
        {
            if (lockedCheckout is not null) _detailsSwitchCheckouts.Remove(lockedCheckout);
        }
    }
}
