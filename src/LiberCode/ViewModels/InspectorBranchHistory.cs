using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record BranchHistoryScope(string? Conversation, string Directory, int Request, string Branch,
        string Basis, string MergeBase);

    private BranchHistoryScope? _branchHistoryScope;
    private CancellationTokenSource? _branchHistoryRead;

    [ObservableProperty] private bool _canOpenBranchHistory;
    [ObservableProperty] private bool _isBranchHistoryOpen;
    [ObservableProperty] private bool _isBranchHistoryBusy;
    [ObservableProperty] private bool _isBranchHistoryTruncated;
    [ObservableProperty] private IReadOnlyList<GitBranchHistoryCommit> _branchHistoryCommits = [];
    [ObservableProperty] private string _branchHistoryStatus = "";

    private void SetBranchHistoryScope(string directory, int request, string? branch, string? basis, string? mergeBase)
    {
        ResetBranchHistory();
        if (branch is not { Length: > 0 } || basis is null || mergeBase is null) return;
        _branchHistoryScope = new(ComposerContextId, directory, request, branch, basis, mergeBase);
        CanOpenBranchHistory = true;
    }

    private void ResetBranchHistory()
    {
        _branchHistoryScope = null;
        CancelBranchHistoryRead();
        CanOpenBranchHistory = false;
    }

    private void CancelBranchHistoryRead()
    {
        var previous = _branchHistoryRead;
        _branchHistoryRead = null;
        previous?.Cancel();
        IsBranchHistoryOpen = false;
        IsBranchHistoryBusy = false;
        IsBranchHistoryTruncated = false;
        BranchHistoryCommits = [];
        BranchHistoryStatus = "";
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleBranchHistoryAsync()
    {
        if (_branchHistoryScope is not { } scope || !IsCurrent()) return;
        if (IsBranchHistoryOpen)
        {
            CancelBranchHistoryRead();
            return;
        }
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        owner.CancelAfter(TimeSpan.FromSeconds(8));
        _branchHistoryRead = owner;
        IsBranchHistoryOpen = true;
        IsBranchHistoryBusy = true;
        try
        {
            var result = await _gitWorkspace.ReadBranchHistoryAsync(scope.Directory, scope.Branch, scope.Basis, scope.MergeBase, owner.Token);
            if (!ReferenceEquals(_branchHistoryRead, owner) || !IsCurrent()) return;
            if (result is null)
            {
                BranchHistoryStatus = UiText.T("无法读取当前分支的提交。");
                return;
            }
            BranchHistoryCommits = result.Commits;
            IsBranchHistoryTruncated = result.Truncated;
            if (result.Commits.Count == 0) BranchHistoryStatus = UiText.T("此分支没有独有提交。");
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
        {
            if (ReferenceEquals(_branchHistoryRead, owner) && IsCurrent())
                BranchHistoryStatus = UiText.T("无法读取当前分支的提交。");
        }
        finally
        {
            if (ReferenceEquals(_branchHistoryRead, owner))
            {
                _branchHistoryRead = null;
                IsBranchHistoryBusy = false;
            }
        }

        bool IsCurrent() => DiffEntryStillCurrent() && _branchHistoryScope == scope && scope.Request == _diffRowsRequest &&
            ComposerContextId == scope.Conversation && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory);
    }
}
