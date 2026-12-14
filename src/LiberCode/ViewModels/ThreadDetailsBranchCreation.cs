using System.Globalization;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public string? DetailsNewBranchName => GitWorkspaceService.NameForNewLocalBranch(DetailsBranchSearch);
    public bool CanCreateDetailsLocalBranch => !IsStaticPreview && IsDetailsGitAvailable &&
        CurrentProject is { IsRemote: false } && DetailsBranchName != "HEAD" &&
        DetailsNewBranchName is { } name && !DetailsBranches.Contains(name, StringComparer.Ordinal);
    public string DetailsNewBranchLabel => DetailsNewBranchName is { } name
        ? string.Format(CultureInfo.CurrentCulture, UiText.T("创建分支“{0}”"), name) : "";

    private void NotifyDetailsBranchCreation()
    {
        OnPropertyChanged(nameof(DetailsNewBranchName));
        OnPropertyChanged(nameof(CanCreateDetailsLocalBranch));
        OnPropertyChanged(nameof(DetailsNewBranchLabel));
        OnPropertyChanged(nameof(CanRenameDetailsLocalBranch));
    }

    internal async Task CreateDetailsLocalBranchAsync(string name, Func<bool> ownsFlyout)
    {
        if (!CanCreateDetailsLocalBranch || name != DetailsNewBranchName || !ownsFlyout()) return;
        var project = CurrentProject;
        var directory = InspectorWorkingDirectory;
        var branch = DetailsBranchName;
        var visit = _composerDraftVisit;
        bool OwnsView() => ownsFlyout() && ReferenceEquals(CurrentProject, project) &&
            ProjectMachine.Local.SamePath(directory, InspectorWorkingDirectory) && _composerDraftVisit == visit &&
            DetailsBranchName == branch && name == DetailsNewBranchName;
        DetailsGitFeedback = "";
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            var created = await _gitWorkspace.CreateLocalBranchAsync(directory, name, branch, OwnsView, deadline.Token);
            if (!OwnsView()) return;
            if (created) DetailsBranchSearch = name;
            else DetailsGitFeedback = UiText.T("未能创建本地分支；未切换当前检出。");
            await RefreshDetailsBranchPickerAsync();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (OwnsView()) DetailsGitFeedback = UiText.T("未能创建本地分支；未切换当前检出。");
        }
    }
}
