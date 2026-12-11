using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private async Task OpenExistingPullRequestWorktreeAsync(PullRequestItemViewModel? row)
    {
        if (row is null || !ShowsOpenPullRequestLocalBranch || !CanOpenSelectedLocalPullRequestBranch(row) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            InspectorWorkingDirectory is not { Length: > 0 } directory) return;
        CancelBorrowExistingWorktree();
        var visit = ++_prLocalCheckoutVisit;
        var draftVisit = _composerDraftVisit;
        var source = ActiveThread?.ThreadId;
        var token = _hostLifetime.Token;

        bool StillOwns() => visit == _prLocalCheckoutVisit && draftVisit == _composerDraftVisit && !token.IsCancellationRequested &&
            source == ActiveThread?.ThreadId && ReferenceEquals(CurrentProject, project) && IsRightPanelOpen && IsPullRequestTab &&
            ProjectMachine.Local.SamePath(InspectorWorkingDirectory, directory) && CanOpenSelectedLocalPullRequestBranch(row);

        try
        {
            var evidence = await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(directory, row.Model, token);
            if (!StillOwns()) return;
            if (evidence is null) { NoWorktree(); return; }
            var candidates = Threads.Where(thread => thread.ProjectId == project.Id && thread.ThreadId != source &&
                !_archivedThreads.Contains(thread.ThreadId) && thread.ImportedConversation is null &&
                _delegations.FindByChild(thread.ThreadId) is null &&
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is { IsArchived: false, WorktreePath.Length: > 0 } state &&
                state.Branch == evidence.Branch).Take(2).ToArray();
            if (candidates.Length == 0)
            {
                if (!await TryOfferBorrowExistingWorktreeAsync(row, evidence, project, directory, StillOwns, token) && StillOwns())
                    NoWorktree();
                return;
            }
            if (candidates is not [var target]) { NoWorktree(); return; }
            var path = _threadUiStates[target.ThreadId].WorktreePath!;
            bool TargetStillOwned() => Threads.Any(t => t.ThreadId == target.ThreadId && t.ProjectId == project.Id) &&
                !_archivedThreads.Contains(target.ThreadId) &&
                _threadUiStates.GetValueOrDefault(target.ThreadId) is { IsArchived: false, WorktreePath: { } actual } state &&
                state.Branch == evidence.Branch && ProjectMachine.Local.SamePath(actual, path);
            var current = await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(directory, row.Model, token);
            if (!StillOwns()) return;
            if (!ReferenceEquals(evidence, current) || !TargetStillOwned()) { NoWorktree(); return; }
            var existing = await _gitWorkspace.InspectExistingPullRequestWorktreeAsync(evidence.Checkout, path,
                evidence.Branch, evidence.HeadObject, token);
            if (!StillOwns()) return;
            if (existing is null || !TargetStillOwned()) { NoWorktree(); return; }
            // An explicit read-only reuse cannot save or overwrite an unrelated
            // active inspector draft as a side effect.
            if (IsInspectorTextEditing && ActiveInspectorFile is not null)
            {
                PullRequestLocalCheckoutStatus = UiText.T("请先保存或关闭当前文件编辑。工作树未修改。");
                return;
            }
            if (!await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == target.ThreadId, () =>
                {
                    if (!StillOwns() || !TargetStillOwned()) return false;
                    SelectThread(target, fromSidebar: false);
                    return ActiveThread?.ThreadId == target.ThreadId;
                })) return;
            if (ActiveThread?.ThreadId != target.ThreadId || !TargetStillOwned()) return;
            var status = UiText.T(existing.IsOnPullRequestHead
                ? "已打开现有工作树。"
                : "已打开现有工作树；保留了不同于拉取请求的提交和本地修改。");
            PullRequestLocalCheckoutStatus = status;
            AttachmentFeedback = status;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { if (StillOwns()) NoWorktree(); }
        void NoWorktree() => PullRequestLocalCheckoutStatus = UiText.T("无法确认此拉取请求的现有工作树。未变更文件。");
    }
}
