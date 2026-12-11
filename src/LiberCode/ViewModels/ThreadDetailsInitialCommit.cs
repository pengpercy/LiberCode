using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly GitInitialCommit _initialCommit = new();

    internal async Task CreateDetailsInitialCommitAsync(Func<GitInitialCommitPlan, Task<GitInitialCommitPlan?>> select,
        Func<bool> viewIsCurrent)
    {
        if (_detailsPublicationPending || IsStaticPreview || CurrentProject is not { IsRemote: false } project ||
            !viewIsCurrent()) return;
        var root = InspectorWorkingDirectory;
        var thread = ActiveThread?.ThreadId;
        bool Current() => viewIsCurrent() && ReferenceEquals(CurrentProject, project) && thread == ActiveThread?.ThreadId &&
            ProjectMachine.Local.SamePath(root, InspectorWorkingDirectory);
        _detailsPublicationPending = true;
        try
        {
            var result = await _initialCommit.PrepareAsync(root,
                GitPublicationText("首次提交", "Initial commit"), null, _hostLifetime.Token);
            if (!Current()) return;
            if (result.Plan is not { } plan)
            {
                DetailsGitFeedback = result.Status is GitInitialCommitStatus.NoFiles
                    ? GitPublicationText("没有可提交的文件。", "There are no files to commit.")
                    : GitPublicationText("此操作仅适用于还没有提交、也没有暂存文件的本地 Git 仓库。",
                        "This action requires a local Git repository with no commits or staged files yet.");
                return;
            }
            if (await select(plan) is not { } selected || !Current()) return;
            var status = await _initialCommit.ExecuteAsync(selected, Current, _hostLifetime.Token);
            if (!Current()) return;
            DetailsGitFeedback = status switch
            {
                GitInitialCommitStatus.Committed => GitPublicationText("已创建首次本地提交，未推送。", "Created the first local commit. Nothing was pushed."),
                GitInitialCommitStatus.IndexBusy => GitPublicationText("Git 索引忙，请稍后重试。", "The Git index is busy. Try again."),
                GitInitialCommitStatus.Stale => GitPublicationText("工作区已变化。未提交，请重新确认。", "The workspace changed. Review the files again."),
                GitInitialCommitStatus.CommittedIndexUnconfirmed => GitPublicationText(
                    "本地提交已创建，但未能确认暂存状态。请先检查 Git 状态。", "The local commit was created, but staging could not be confirmed. Check Git status."),
                _ => GitPublicationText("首次提交未完成。请检查 Git 作者设置、签名或提交钩子。", "The first commit did not finish. Check Git author settings, signing, or commit hooks.")
            };
            if (status is GitInitialCommitStatus.Committed or GitInitialCommitStatus.CommittedIndexUnconfirmed)
            {
                RefreshThreadDetails();
                if (IsRightPanelOpen && IsDiffTab) RefreshDiffFiles();
            }
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        finally { _detailsPublicationPending = false; }
    }
}
