using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly GitSelectedCommit _selectedCommit = new();

    private (object Project, string? Thread, GitSelectedCommitPlan Snapshot, GitSelectedCommitPlan Selected)? _selectedCommitRetry;

    internal async Task CreateDetailsSelectedCommitAsync(
        Func<GitSelectedCommitPlan, GitSelectedCommitPlan?, Task<GitSelectedCommitPlan?>> select,
        Func<bool> viewIsCurrent)
    {
        if (DetailsPublicationBlocked || IsStaticPreview || CurrentProject is not { IsRemote: false } project ||
            !viewIsCurrent()) return;
        var root = InspectorWorkingDirectory;
        var thread = ActiveThread?.ThreadId;
        bool Current() => viewIsCurrent() && ReferenceEquals(CurrentProject, project) && thread == ActiveThread?.ThreadId &&
            ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory);
        _detailsPublicationPending = true;
        try
        {
            var result = await _selectedCommit.PrepareAsync(root,
                GitPublicationText("更新选中的文件", "Update selected files"), token: _hostLifetime.Token);
            if (!Current())
            {
                _selectedCommitRetry = null;
                return;
            }
            if (result.Plan is not { } draft)
            {
                _selectedCommitRetry = null;
                DetailsGitFeedback = DescribeSelectedLocalCommit(result.Status);
                return;
            }
            if (_selectedCommitRetry is { } saved &&
                (!ReferenceEquals(saved.Project, project) || saved.Thread != thread || !draft.MatchesSnapshot(saved.Snapshot)))
                _selectedCommitRetry = null;
            var confirmed = await select(draft, _selectedCommitRetry?.Selected);
            if (!Current())
            {
                _selectedCommitRetry = null;
                return;
            }
            if (confirmed is null) return;
            _selectedCommitRetry = null;
            var status = await _selectedCommit.ExecuteAsync(confirmed, Current, _hostLifetime.Token);
            if (!Current()) return;
            if (status == GitSelectedCommitStatus.RetryableRejection)
                _selectedCommitRetry = (project, thread, draft, confirmed);
            DetailsGitFeedback = DescribeSelectedLocalCommit(status);
            if (status is GitSelectedCommitStatus.Committed or GitSelectedCommitStatus.CommittedIndexUnconfirmed)
            {
                RefreshThreadDetails();
                if (IsRightPanelOpen && IsDiffTab) RefreshDiffFiles();
            }
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        finally { _detailsPublicationPending = false; }
    }

    private static string DescribeSelectedLocalCommit(GitSelectedCommitStatus status) => status switch
    {
        GitSelectedCommitStatus.Committed => GitPublicationText("只提交了选中的文件，未推送。", "Committed only the selected files. Nothing was pushed."),
        GitSelectedCommitStatus.NoChanges => GitPublicationText("选中的文件没有可提交的改动。", "The selected files have no changes to commit."),
        GitSelectedCommitStatus.IndexBusy => GitPublicationText("Git 索引忙，请稍后重试。", "The Git index is busy. Try again."),
        GitSelectedCommitStatus.Stale => GitPublicationText("工作区已变化。未提交，请重新确认。", "The workspace changed. Review the files again."),
        GitSelectedCommitStatus.CommittedIndexUnconfirmed => GitPublicationText("本地提交已创建，但暂存状态未确认。请先检查 Git 状态。",
            "The local commit was created, but staging could not be confirmed. Check Git status."),
        GitSelectedCommitStatus.Rejected or GitSelectedCommitStatus.RetryableRejection => GitPublicationText("所选文件未提交。请检查提交钩子、签名或文件变化。",
            "The selected files were not committed. Check commit hooks, signing, or changed files."),
        _ => GitPublicationText("现在不能选择文件提交。请完成正在进行的 Git 操作，或检查暂存状态。",
            "Selected-file commit is unavailable. Finish any Git operation in progress or check the index.")
    };
}
