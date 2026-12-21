using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record CommittedBranchChangesScope(string? Conversation, string Project, string Directory,
        string Checkout, int Request, string ExactBaseReference);

    private CommittedBranchChangesScope? _committedBranchChangesScope;
    private CancellationTokenSource? _committedBranchChangesRead;

    [ObservableProperty] private bool _canOpenCommittedBranchChanges;
    [ObservableProperty] private bool _isCommittedBranchChangesOpen;
    [ObservableProperty] private bool _isCommittedBranchChangesBusy;
    [ObservableProperty] private IReadOnlyList<GitFileDiffEntry> _committedBranchChangesFiles = [];
    [ObservableProperty] private string _committedBranchChangesRange = "";
    [ObservableProperty] private string _committedBranchChangesFullRange = "";
    [ObservableProperty] private string _committedBranchChangesStatus = "";

    private void SetCommittedBranchChangesScope(string directory, string? checkout, int request, string? exactBaseReference)
    {
        if (request != _workspaceRequest || checkout is null ||
            exactBaseReference is not { Length: > 0 } || IsStaticPreview || IsImportedPreview ||
            !IsRightPanelOpen || !IsDiffTab || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            !ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, directory))
            return;

        var next = new CommittedBranchChangesScope(ComposerContextId, project.Id, directory, checkout, request, exactBaseReference);
        if (_committedBranchChangesScope == next) return;
        ResetCommittedBranchChanges();
        _committedBranchChangesScope = next;
        CanOpenCommittedBranchChanges = true;
    }

    private void ResetCommittedBranchChanges()
    {
        _committedBranchChangesScope = null;
        CanOpenCommittedBranchChanges = false;
        CloseCommittedBranchChanges();
    }

    private void CloseCommittedBranchChanges()
    {
        var previous = _committedBranchChangesRead;
        _committedBranchChangesRead = null;
        previous?.Cancel();
        IsCommittedBranchChangesOpen = false;
        IsCommittedBranchChangesBusy = false;
        CommittedBranchChangesFiles = [];
        CommittedBranchChangesRange = "";
        CommittedBranchChangesFullRange = "";
        CommittedBranchChangesStatus = "";
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleCommittedBranchChangesAsync()
    {
        if (_committedBranchChangesScope is not { } scope || !IsCurrent()) return;
        if (IsCommittedBranchChangesOpen)
        {
            CloseCommittedBranchChanges();
            return;
        }

        using var owner = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        owner.CancelAfter(TimeSpan.FromSeconds(8));
        _committedBranchChangesRead = owner;
        IsCommittedBranchChangesOpen = true;
        IsCommittedBranchChangesBusy = true;
        try
        {
            var result = await _gitWorkspace.ReadCommittedBranchChangesAsync(scope.Directory, scope.ExactBaseReference, owner.Token);
            if (!CanPublish()) return;
            if (result is null || result.BaseReference != scope.ExactBaseReference ||
                !ProjectWorkspace.PathComparer.Equals(result.Checkout, scope.Checkout))
            {
                ShowUnavailable();
                return;
            }

            CommittedBranchChangesRange = $"{result.BaseReference} · {Short(result.MergeBase)}…{Short(result.Head)}";
            CommittedBranchChangesFullRange = $"{result.BaseReference} ({result.BaseTip}) · {result.MergeBase}…{result.Head}";
            CommittedBranchChangesFiles = result.Files;
            if (result.Files.Count == 0)
                CommittedBranchChangesStatus = UiText.T("此分支没有已提交的文件改动。");
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (CanPublish()) ShowUnavailable();
        }
        finally
        {
            if (ReferenceEquals(_committedBranchChangesRead, owner))
            {
                _committedBranchChangesRead = null;
                IsCommittedBranchChangesBusy = false;
            }
        }

        void ShowUnavailable() => CommittedBranchChangesStatus = UiText.T("无法读取此分支已提交的文件改动。");
        bool CanPublish() => ReferenceEquals(_committedBranchChangesRead, owner) && IsCurrent();
        bool IsCurrent() => ReferenceEquals(_committedBranchChangesScope, scope) && scope.Request == _workspaceRequest &&
            IsRightPanelOpen && ShowsWorkspaceDiff && !IsOrchestrationClosing && !IsImportedPreview &&
            CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == scope.Project &&
            ComposerContextId == scope.Conversation && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory);

        static string Short(string oid) => oid[..Math.Min(oid.Length, 12)];
    }
}
