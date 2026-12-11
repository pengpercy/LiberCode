using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private async Task GitFetchTrackingDetailsAsync()
    {
        var cwd = InspectorWorkingDirectory;
        var project = CurrentProject;
        var context = ComposerContextId;
        if (IsStaticPreview || project is not { IsRemote: false } || !Directory.Exists(cwd)) return;
        string? checkout = null;
        var held = false;
        bool OwnsView() => ReferenceEquals(project, CurrentProject) && ComposerContextId == context &&
            ProjectMachine.Local.SamePath(cwd, InspectorWorkingDirectory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            checkout = await _gitWorkspace.GetRepositoryRootAsync(cwd, timeout.Token);
            if (!OwnsView() || checkout is null) return;
            if (_detailsSwitchCheckouts.Contains(checkout) || !(held = _detailsPullCheckouts.Add(checkout)))
            {
                DetailsGitFeedback = GitPublicationText("此工作区有其他 Git 操作，请稍后重试。",
                    "Another Git operation is using this checkout. Try again shortly.");
                return;
            }

            DetailsGitFeedback = GitPublicationText("正在刷新远端跟踪引用…", "Refreshing remote-tracking refs…");
            var result = await _gitWorkspace.RefreshRemoteTrackingAsync(checkout, OwnsView, timeout.Token);
            if (OwnsView())
                DetailsGitFeedback = result.Status switch
                {
                    GitRemoteTrackingRefreshStatus.Updated => GitPublicationText("已刷新远端引用，未改动当前工作区。",
                        "Remote-tracking refs refreshed. The current checkout was not changed."),
                    GitRemoteTrackingRefreshStatus.UnsupportedTarget => GitPublicationText(
                        "无法确认唯一的 HTTPS 或本机文件上游及标准跟踪规则。",
                        "Could not confirm one HTTPS or local file upstream with standard tracking rules."),
                    GitRemoteTrackingRefreshStatus.SelectionChanged => GitPublicationText("工作区或远端配置已变化，请重试。",
                        "The checkout or remote configuration changed. Try again."),
                    _ => GitPublicationText("无法刷新远端引用。请检查仓库访问权限和网络。",
                        "Remote-tracking refs could not be refreshed. Check repository access and connectivity.")
                };
            if (result is not { Status: GitRemoteTrackingRefreshStatus.Updated, CommonGitDirectory: { } common }) return;

            var current = InspectorWorkingDirectory;
            var currentScope = ComposerContextId;
            if (CurrentProject is not { IsRemote: false } || !Directory.Exists(current) ||
                !await _gitWorkspace.SharesRemoteTrackingStoreAsync(current, common, timeout.Token) ||
                ComposerContextId != currentScope || !ProjectMachine.Local.SamePath(current, InspectorWorkingDirectory))
                return;

            // Do not initiate an unrelated PR/provider lookup after a user Fetch.
            // Drop stale picker results only for the repository whose refs changed.
            InvalidateDiffBasePicker();
            OnPropertyChanged(nameof(IsDiffBasePickerScopeCurrent));
            if (IsDiffTab && IsRightPanelOpen) RefreshDiffFiles();
            if (IsThreadDetailsOpen) await RefreshDetailsBranchPickerAsync();
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is OperationCanceledException or IOException or ArgumentException or
            UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (OwnsView()) DetailsGitFeedback = GitPublicationText("未能完成远端引用刷新，请重试。",
                "The remote-tracking refresh did not finish. Try again.");
        }
        finally
        {
            if (held) _detailsPullCheckouts.Remove(checkout!);
        }
    }
}
