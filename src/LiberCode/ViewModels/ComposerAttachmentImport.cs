using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record ComposerImport(string? Context, CancellationTokenSource Stop)
    {
        public CancellationToken Token => Stop.Token;
    }

    internal sealed record LocalAttachmentPathOwner(string ProjectId, string Root, string ProviderId, long Visit);

    internal LocalAttachmentPathOwner? CaptureLocalAttachmentPathOwner(ComposerImport import)
    {
        // A pathname is meaningful only on the selected machine. Never pass a
        // local path to SSH, a scoped runtime, a question, or an unknown launcher.
        if (!ReferenceEquals(_composerImport, import) || import.Token.IsCancellationRequested ||
            import.Context != ComposerContextId || IsStaticPreview || IsScheduledWorker || IsOrchestrationClosing ||
            !CanWriteMainConversation || ActiveRuntimeMode != RuntimeMode.FullAccess || IsPlanMode || IsMultiModel ||
            HasProviderQuestion || HasPendingPreviewAction || IsEditingQueuedPrompt || IsBrowsingComposerHistory ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is { } thread && (_archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null) ||
            SelectedProvider is not { Driver: ProviderDriverKind.Codex } provider || !IsPickerProviderAllowed(provider) ||
            project.Configuration.IsProviderDisabled(provider.InstanceId) ||
            (provider.Configuration is not null && provider.Configuration is not
                { RemoteHost.Length: 0, LaunchArguments.Length: 0, BinaryPath.Length: 0, ServerUrl.Length: 0 }))
            return null;
        return new(project.Id, project.Location, provider.InstanceId, _composerDraftVisit);
    }

    internal bool OwnsLocalComposerFolderDrop(ComposerImport import, LocalAttachmentPathOwner owner) =>
        OperatingSystem.IsLinux() && CaptureLocalAttachmentPathOwner(import) == owner && !IsViewingNativeAgent &&
        !IsImportedPreview && ActiveThread is { LocalSideChatParentId: null, IsBorrowedWorktree: false, ImportedConversation: null } thread &&
        thread.ProjectId == owner.ProjectId && _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is null &&
        ComposerDirectory(thread) == owner.Root && CurrentProject is { } project && project.Id == owner.ProjectId &&
        project.Location == owner.Root && project.Configuration.Workspace != "worktree";

    internal bool CanPasteOwnedNamedLinks(ComposerImport import) =>
        ReferenceEquals(_composerImport, import) && !import.Token.IsCancellationRequested &&
        !IsStaticPreview && !IsScheduledWorker && !IsOrchestrationClosing && CanWriteMainConversation &&
        !IsViewingNativeAgent && !HasProviderQuestion && !HasPendingPreviewAction &&
        !IsEditingQueuedPrompt && !IsBrowsingComposerHistory &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { LocalSideChatParentId: null, IsBorrowedWorktree: false, ImportedConversation: null } thread &&
        thread.ThreadId == import.Context && thread.ThreadId == ComposerContextId && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null &&
        ComposerText.Length == 0 && ReplyDraft is null && Attachments.Count == 0;

    private ComposerImport? _composerImport;
    // History, stash, and prompt-share commands use the same reserved import slot.
    private int _composerImports => _composerImport is null ? 0 : 1;
    private int? _attachmentReadPercent;
    private bool _attachmentPreparationStarted;

    public bool ShowsAttachmentImportStatus => _attachmentPreparationStarted;
    public bool IsAttachmentImporting => _composerImports != 0;
    public bool CanCancelAttachmentImport => _composerImport is { Stop.IsCancellationRequested: false };
    public double AttachmentImportPercent => _attachmentReadPercent ?? 0;
    public bool IsAttachmentImportIndeterminate => !_attachmentReadPercent.HasValue;

    internal ComposerImport? BeginComposerImport()
    {
        if (_composerImport is not null || _hostLifetime.IsCancellationRequested) return null;
        var import = new ComposerImport(ComposerContextId, CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token));
        _composerImport = import;
        AttachmentFeedback = "";
        OnPropertyChanged(nameof(IsAttachmentImporting));
        OnPropertyChanged(nameof(CanCancelAttachmentImport));
        return import;
    }

    internal void EndComposerImport(ComposerImport import)
    {
        if (!ReferenceEquals(_composerImport, import)) return;
        if (import.Stop.IsCancellationRequested && !_hostLifetime.IsCancellationRequested && import.Context == ComposerContextId)
            AttachmentFeedback = UiText.T("已取消");
        _composerImport = null;
        _attachmentPreparationStarted = false;
        OnPropertyChanged(nameof(ShowsAttachmentImportStatus));
        import.Stop.Dispose();
        SetAttachmentReadProgress(null);
        OnPropertyChanged(nameof(IsAttachmentImporting));
        OnPropertyChanged(nameof(CanCancelAttachmentImport));
    }

    [RelayCommand]
    private void CancelAttachmentImport()
    {
        if (!CanCancelAttachmentImport) return;
        _composerImport!.Stop.Cancel();
        OnPropertyChanged(nameof(CanCancelAttachmentImport));
    }

    // Check the captured draft before opening a file or encoding a bitmap. The
    // final admission check still runs after asynchronous preparation.
    internal bool HasComposerAttachmentSlot(ComposerImport import)
    {
        if (!ReferenceEquals(_composerImport, import)) return false;
        if (import.Context != ComposerContextId)
            return import.Context is { } owner &&
                (!_draftAttachments.TryGetValue(owner, out var files) || files.Length < ComposerAttachment.MaxCount);
        if (Attachments.Count < ComposerAttachment.MaxCount) return true;
        AttachmentFeedback = UiText.T("每条消息最多添加 100 个附件。");
        return false;
    }

    internal void ShowAttachmentPreparation(ComposerImport import)
    {
        if (!ReferenceEquals(_composerImport, import) || _attachmentPreparationStarted) return;
        import.Token.ThrowIfCancellationRequested();
        _attachmentPreparationStarted = true;
        OnPropertyChanged(nameof(ShowsAttachmentImportStatus));
    }

    private void SetAttachmentReadProgress(int? percent)
    {
        if (_attachmentReadPercent == percent) return;
        _attachmentReadPercent = percent;
        OnPropertyChanged(nameof(AttachmentImportPercent));
        OnPropertyChanged(nameof(IsAttachmentImportIndeterminate));
    }

    internal Task PrepareComposerAttachmentAsync(ComposerImport import, string name, Stream stream) =>
        PrepareComposerAttachmentCoreAsync(import, name, stream, compressSelectedPng: false);

    internal Task PrepareSelectedComposerAttachmentAsync(ComposerImport import, string name, Stream stream) =>
        PrepareComposerAttachmentCoreAsync(import, name, stream, compressSelectedPng: true);

    private async Task PrepareComposerAttachmentCoreAsync(ComposerImport import, string name, Stream stream,
        bool compressSelectedPng)
    {
        if (!ReferenceEquals(_composerImport, import)) return;
        var token = import.Token;
        token.ThrowIfCancellationRequested();
        ShowAttachmentPreparation(import);
        SetAttachmentReadProgress(null);
        var reading = true;
        var progress = new Progress<int>(percent =>
        {
            if (reading && ReferenceEquals(_composerImport, import) && !token.IsCancellationRequested)
                SetAttachmentReadProgress(percent);
        });
        try
        {
            // Storage streams may be synchronously backed; hashing and image probing
            // must not monopolize the desktop dispatcher while the user can cancel.
            var attachment = await Task.Run(() => compressSelectedPng
                ? ComposerAttachment.ReadSelectedAttachmentAsync(name, stream, token, progress)
                : ComposerAttachment.ReadAsync(name, stream, token, progress), token);
            reading = false;
            SetAttachmentReadProgress(null); // durable verification/commit has no measured progress
            await AddComposerAttachmentAsync(import.Context, attachment, token);
        }
        finally
        {
            reading = false;
        }
    }
}
