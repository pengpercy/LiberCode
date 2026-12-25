using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Folder mentions confer only the existing inert path-text action, never a read or expansion.
    internal sealed record FolderMentionScope(ProjectOption Project, object Window, long TreeEpoch);

    internal sealed record FileMentionDrag(string Token, string Owner, long Visit, string ProjectId, string Root, string Path,
        string Markdown, FileTreeNode Source, FileTreeNode? PreviousSelection, FolderMentionScope? Folder);

    private FileMentionDrag? _fileMentionDrag;
    private bool _fileMentionDropReceived;
    private FileMentionDrag? _folderMentionDropReceipt;
    public bool IsFileMentionDragActive => _fileMentionDrag is not null;

    internal FileMentionDrag? BeginFileMentionDrag(FileTreeNode node, object? folderWindow = null)
    {
        if (_fileMentionDrag is not null || !VisibleFileTreeNodes.Contains(node) || !CanWriteMainConversation ||
            node.IsDirectory && (folderWindow is null || !CanDragFolderMention(node)) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ComposerContextId is not { } owner || node.RelativePath is not { Length: > 0 and <= 4096 } relative ||
            Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(part => part is "" or "." or ".." ) ||
            WorkspaceFilePreviewRoute.Resolve(relative, InspectorWorkingDirectory, [InspectorWorkingDirectory]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } file } || !ProjectMachine.Local.SamePath(file, node.FullPath) ||
            ComposerFileLink.SerializeReadableSelection(relative) is not { } markdown)
            return null;
        var drag = new FileMentionDrag(Guid.NewGuid().ToString("N"), owner, _composerDraftVisit, project.Id,
            InspectorWorkingDirectory, file, markdown, node, _selectedFileTreeNode,
            node.IsDirectory ? new(project, folderWindow!, _fileTreeRevealViewEpoch) : null);
        // A new drag supersedes an older directory drop still completing metadata validation.
        _folderMentionDropReceipt = null;
        _fileMentionDrag = drag;
        _fileMentionDropReceived = false;
        SelectFileTreeNode(node);
        OnPropertyChanged(nameof(IsFileMentionDragActive));
        return drag;
    }

    internal FileMentionDrag? MatchFileMentionDrag(string? token, string? markdown) =>
        !_fileMentionDropReceived && _fileMentionDrag is { } drag && token == drag.Token &&
        markdown == drag.Markdown && OwnsFileMentionDrag(drag)
            ? drag : null;

    // A drop is single-use even while the platform drag loop is still unwinding.
    internal bool TryReceiveFileMentionDrop(FileMentionDrag drag)
    {
        if (!ReferenceEquals(_fileMentionDrag, drag) || _fileMentionDropReceived || !OwnsFileMentionDrag(drag)) return false;
        _fileMentionDropReceived = true;
        if (drag.Folder is not null) _folderMentionDropReceipt = drag;
        return true;
    }

    internal bool OwnsFileMentionDrag(FileMentionDrag drag) =>
        !IsOrchestrationClosing && CanWriteMainConversation && ComposerContextId == drag.Owner && _composerDraftVisit == drag.Visit &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == drag.ProjectId &&
        ProjectMachine.Local.SamePath(InspectorWorkingDirectory, drag.Root) &&
        (drag.Folder is not { } folder || ReferenceEquals(project, folder.Project) &&
            folder.TreeEpoch == _fileTreeRevealViewEpoch && CanDragFolderMention(drag.Source));

    private bool CanDragFolderMention(FileTreeNode node) => OperatingSystem.IsLinux() &&
        node.IsDirectory && !node.IsNameSearchResult && string.IsNullOrEmpty(FileTreeSearchQuery) &&
        CanShowLocalFileTreePathHint && IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsFileContentSearchMode &&
        !IsViewingNativeAgent && !IsScheduledWorker && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        !IsComposerMenuOpen && !IsCitationCommentOpen && !HasProviderQuestion && !HasPendingPreviewAction &&
        !IsEditingQueuedPrompt && !IsBrowsingComposerHistory && !IsAttachmentImporting &&
        VisibleFileTreeNodes.Any(candidate => ReferenceEquals(candidate, node));

    internal bool OwnsFolderMentionDrop(FileMentionDrag drag) =>
        drag.Folder is not null && ReferenceEquals(_folderMentionDropReceipt, drag) && OwnsFileMentionDrag(drag);

    internal void FinishFolderMentionDrop(FileMentionDrag drag)
    {
        if (ReferenceEquals(_folderMentionDropReceipt, drag)) _folderMentionDropReceipt = null;
    }

    internal void EndFileMentionDrag(FileMentionDrag drag, bool completedMove = false)
    {
        if (!ReferenceEquals(_fileMentionDrag, drag)) return;
        _fileMentionDrag = null;
        if (!completedMove) FinishFolderMentionDrop(drag);
        // A later selection or replacement tree belongs to the user, not this drag.
        if (ReferenceEquals(_selectedFileTreeNode, drag.Source))
            SelectFileTreeNode(OwnsFileMentionDrag(drag) && drag.PreviousSelection is { } previous &&
                VisibleFileTreeNodes.Contains(previous) ? previous : null);
        OnPropertyChanged(nameof(IsFileMentionDragActive));
    }
}
