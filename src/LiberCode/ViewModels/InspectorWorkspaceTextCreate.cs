using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record WorkspaceTextCreationOwner(string? ThreadId, string ProjectId, string Root);
    private WorkspaceTextCreationOwner? _workspaceTextCreationOwner;
    private CancellationTokenSource? _workspaceTextCreation;

    [ObservableProperty] private bool _isWorkspaceTextCreationOpen;
    [ObservableProperty] private bool _isCreatingWorkspaceText;
    [ObservableProperty] private string _newWorkspaceTextPath = "";
    [ObservableProperty] private string _newWorkspaceTextContents = "";
    [ObservableProperty] private string _workspaceTextCreationFeedback = "";

    public bool CanCreateWorkspaceText => CurrentWorkspaceTextCreationOwner() is not null;

    private WorkspaceTextCreationOwner? CurrentWorkspaceTextCreationOwner() =>
        !IsStaticPreview && !IsImportedPreview && IsRightPanelOpen && IsFilesTab && IsFileTreeVisible &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        InspectorWorkingDirectory is { Length: > 0 } root && Path.IsPathFullyQualified(root)
            ? new(ActiveThread?.ThreadId, project.Id, root) : null;

    private void RefreshWorkspaceTextCreationScope()
    {
        ResetStaleInspectorFileTabs();
        RefreshProjectContentSearchScope();
        if (_contentOwner is not null && _contentOwner != CurrentContentOwner())
            ResetVisibleContents(clearQuery: true);
        if (_workspaceTextCreationOwner is not null && _workspaceTextCreationOwner != CurrentWorkspaceTextCreationOwner())
            CloseWorkspaceTextCreation();
        OnPropertyChanged(nameof(CanCreateWorkspaceText));
    }

    [RelayCommand]
    private void OpenWorkspaceTextCreation()
    {
        if (IsWorkspaceTextCreationOpen || CurrentWorkspaceTextCreationOwner() is not { } owner) return;
        _workspaceTextCreationOwner = owner;
        NewWorkspaceTextPath = _selectedFileTreeNode is { IsDirectory: true } directory &&
            ProjectWorkspace.ContainsFolder(owner.Root, directory.FullPath) &&
            !ProjectWorkspace.PathComparer.Equals(owner.Root, directory.FullPath)
                ? Path.GetRelativePath(owner.Root, directory.FullPath).Replace(Path.DirectorySeparatorChar, '/') + "/" : "";
        NewWorkspaceTextContents = WorkspaceTextCreationFeedback = "";
        IsWorkspaceTextCreationOpen = true;
    }

    [RelayCommand]
    private void CloseWorkspaceTextCreation()
    {
        _workspaceTextCreationOwner = null;
        var previous = _workspaceTextCreation;
        _workspaceTextCreation = null;
        previous?.Cancel();
        IsCreatingWorkspaceText = IsWorkspaceTextCreationOpen = false;
        NewWorkspaceTextPath = NewWorkspaceTextContents = WorkspaceTextCreationFeedback = "";
    }

    [RelayCommand]
    private async Task CreateWorkspaceTextAsync()
    {
        if (_workspaceTextCreation is not null || !IsWorkspaceTextCreationOpen ||
            _workspaceTextCreationOwner is not { } owner || owner != CurrentWorkspaceTextCreationOwner()) return;
        var relative = NewWorkspaceTextPath;
        var contents = NewWorkspaceTextContents;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        var ct = work.Token;
        _workspaceTextCreation = work;
        IsCreatingWorkspaceText = true;
        WorkspaceTextCreationFeedback = "";
        WorkspaceTextCreateResult result;
        try { result = await Task.Run(() => WorkspaceTextCreate.CreateAsync(owner.Root, relative, contents, ct), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        finally
        {
            if (ReferenceEquals(_workspaceTextCreation, work))
            {
                _workspaceTextCreation = null;
                IsCreatingWorkspaceText = false;
            }
        }
        if (ct.IsCancellationRequested || _workspaceTextCreationOwner != owner || owner != CurrentWorkspaceTextCreationOwner()) return;
        if (result.Status != WorkspaceTextCreateStatus.Created)
        {
            WorkspaceTextCreationFeedback = result.Status switch
            {
                WorkspaceTextCreateStatus.OutsideRoot => UiText.T("不能使用绝对路径，请输入工作区相对路径。"),
                WorkspaceTextCreateStatus.Exists => UiText.T("文件已存在，未覆盖。"),
                _ => UiText.T("无法在当前工作区新建此文件。")
            };
            return;
        }
        CloseWorkspaceTextCreation();
        EnsureFileTreeLoaded(forceRefresh: true);
        // The path verifier accepts the canonical system spelling, while the
        // visible tree uses the registered workspace's lexical root.
        var path = Path.GetFullPath(relative.Replace('\\', '/'), owner.Root);
        await OpenFileInRightPanelAsync(CreateFileReference(path));
    }
}
