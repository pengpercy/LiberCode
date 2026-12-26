using Avalonia.Threading;
using LiberCode.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorEditKey(string Owner, string Root, string Path);
    private sealed record InspectorEditDraft(WorkspaceTextSnapshot Snapshot, string Draft,
        Task<WorkspaceTextSnapshot?>? OwnSave = null);

    private readonly Dictionary<InspectorEditKey, InspectorEditDraft> _inspectorEditDrafts = [];
    private InspectorEditKey? _inspectorEditKey;
    private WorkspaceTextSnapshot? _inspectorEditSnapshot;
    private Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>>
        _writeInspectorText = WorkspaceTextEdit.SaveAsync;
    private CancellationTokenSource? _inspectorEditCancellation;
    // A rejoining editor displays the retained draft but has no admitted
    // write snapshot until its own retired save receipt settles.
    private CancellationTokenSource? _inspectorPendingRejoin;
    private TaskCompletionSource? _inspectorTextSaveCompletion;
    private TaskCompletionSource<WorkspaceTextSnapshot?>? _inspectorTextWriteReceipt;
    private CancellationTokenSource? _inspectorAutosaveCancellation;
    private FileSystemWatcher? _inspectorWriteAccessWatcher;
    private static readonly TimeSpan InspectorAutosaveDelay = TimeSpan.FromMilliseconds(500);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStartInspectorTextEdit))]
    private bool _canEditInspectorText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStartInspectorTextEdit), nameof(CanReloadInspectorText),
        nameof(CanReopenClosedInspectorTab), nameof(CanSaveInspectorText))]
    private bool _isInspectorTextEditing;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanReloadInspectorText), nameof(CanSaveInspectorText))]
    private bool _isSavingInspectorText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanReloadInspectorText), nameof(CanSaveInspectorText))]
    private bool _isInspectorTextWriteLocked;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanReloadInspectorText))]
    private string _inspectorTextDraft = "";
    [ObservableProperty] private string _inspectorTextSaveStatus = "";
    [ObservableProperty] private bool _hasInspectorTextSaveFailure;

    public bool CanStartInspectorTextEdit => CanEditInspectorText && !IsInspectorTextEditing && IsInspectorSvgSourceEditAllowed;
    public bool CanSaveInspectorText => IsInspectorTextEditing && !IsSavingInspectorText && !IsInspectorTextWriteLocked;

    private InspectorEditKey? CaptureInspectorEditKey() =>
        !IsStaticPreview && CurrentProject is { IsRemote: false } project && ActiveInspectorFile is { } file
            ? new(ActiveThread?.ThreadId ?? project.Id, InspectorWorkingDirectory, file.FullPath)
            : null;

    [RelayCommand]
    private async Task BeginInspectorTextEditAsync()
    {
        if (!CanStartInspectorTextEdit || _inspectorEditCancellation is not null ||
            CaptureInspectorEditKey() is not { } key) return;
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _inspectorEditCancellation = cancel;
        var token = cancel.Token;
        _inspectorEditKey = key;
        if (_inspectorSvgOwner is not null) NotifyInspectorSvg();
        if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
        InspectorTextSaveStatus = "";
        try
        {
            if (_inspectorEditDrafts.TryGetValue(key, out var draft))
            {
                // The newest retained text is already ours. Reveal it immediately
                // in the native editor while its exact earlier receipt is pending,
                // but do not admit a write snapshot or a mutable editor yet.
                var rejoining = draft.OwnSave is { IsCompleted: false };
                var file = ActiveInspectorFile;
                var visit = ComposerDraftVisit;
                bool CurrentEdit() => _inspectorEditCancellation == cancel && !token.IsCancellationRequested &&
                    CaptureInspectorEditKey() == key;
                bool CurrentSurface() => CurrentEdit() && ReferenceEquals(file, ActiveInspectorFile) &&
                    visit == ComposerDraftVisit && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible;
                bool CurrentPending() => CurrentSurface() && _inspectorPendingRejoin == cancel;
                if (rejoining)
                {
                    if (!CurrentSurface())
                    {
                        if (_inspectorEditCancellation == cancel) ResetInspectorTextEdit(keepDraft: true);
                        return;
                    }
                    _inspectorPendingRejoin = cancel;
                    if (!CurrentPending()) return;
                    IsInspectorTextWriteLocked = true;
                    if (!CurrentPending()) return;
                    InspectorTextDraft = draft.Draft;
                    if (!CurrentPending()) return;
                    IsInspectorTextEditing = true;
                    if (!CurrentPending()) return;
                    InspectorTextSaveStatus = GitPublicationText(
                        "正在恢复草稿，等待上一笔保存…", "Restoring draft; waiting for the previous save…");
                    if (!CurrentPending()) return;
                }

                // Never rebase on unrelated bytes from a different editor or
                // process. The existing receipt and actual disk checks decide
                // whether the retired snapshot may become writable.
                var confirmed = draft.OwnSave is { } receipt ? await receipt.WaitAsync(token) : null;
                if (rejoining ? !CurrentPending() : !CurrentEdit()) return;
                var current = await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, token);
                if (rejoining ? !CurrentPending() : !CurrentEdit()) return;
                if (rejoining && InspectorTextDraft != draft.Draft) return;
                if (current is not null && current.Text == draft.Draft)
                {
                    _inspectorEditSnapshot = current;
                    _inspectorEditDrafts.Remove(key);
                }
                else
                    _inspectorEditSnapshot = confirmed is not null && current == confirmed ? confirmed : draft.Snapshot;
                if (rejoining)
                {
                    // Only this still-owned receipt may unlock the already
                    // mounted draft. Do not replace its text on acknowledgement.
                    InspectorTextSaveStatus = "";
                    if (!CurrentPending()) return;
                    _inspectorPendingRejoin = null;
                    IsInspectorTextWriteLocked = false;
                    if (!CurrentSurface())
                    {
                        if (_inspectorEditCancellation == cancel) ResetInspectorTextEdit(keepDraft: true);
                        return;
                    }
                    // The same editor was mounted before a snapshot existed.
                    // Re-enable only its admitted Markdown preview capability.
                    OnPropertyChanged(nameof(CanPreviewInspectorMarkdown));
                    if (!CurrentSurface())
                    {
                        if (_inspectorEditCancellation == cancel) ResetInspectorTextEdit(keepDraft: true);
                        return;
                    }
                    // The editor was mounted before its saved source existed,
                    // so OnIsInspectorTextEditingChanged could not install the
                    // existing clean-file watcher. Only the admitted owner may.
                    RefreshInspectorExternalTextWatch();
                    if (!CurrentSurface())
                    {
                        if (_inspectorEditCancellation == cancel) ResetInspectorTextEdit(keepDraft: true);
                        return;
                    }
                }
                else
                {
                    InspectorTextDraft = draft.Draft;
                    IsInspectorTextEditing = true;
                }
                ScheduleInspectorTextAutosave();
                return;
            }

            var snapshot = await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, cancel.Token);
            if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
            if (snapshot is null)
            {
                InspectorTextSaveStatus = GitPublicationText(
                    "此文件不是可编辑的本地 UTF-8 文本。", "This file is not editable local UTF-8 text.");
                ResetInspectorTextEdit(keepDraft: false);
                return;
            }
            _inspectorEditSnapshot = snapshot;
            InspectorTextDraft = snapshot.Text;
            IsInspectorTextEditing = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            // An interrupted pending admission has no snapshot and must not
            // replace/discard the retained draft or retire a newer editor.
            if (_inspectorPendingRejoin == cancel && _inspectorEditCancellation == cancel)
                ResetInspectorTextEdit(keepDraft: true);
        }
    }

    partial void OnInspectorTextDraftChanged(string value)
    {
        _inspectorTextInputRevision++;
        ScheduleInspectorTextAutosave();
    }

    private void ScheduleInspectorTextAutosave()
    {
        if (!IsInspectorTextEditing || IsSavingInspectorText || _inspectorPendingRejoin is not null ||
            _inspectorEditSnapshot is not { } snapshot || _inspectorEditCancellation is not { } edit) return;
        StopInspectorTextAutosave();
        if (InspectorTextDraft == snapshot.Text)
        {
            if (!HasInspectorTextSaveFailure) InspectorTextSaveStatus = "";
            return;
        }
        var delay = CancellationTokenSource.CreateLinkedTokenSource(edit.Token);
        _inspectorAutosaveCancellation = delay;
        if (!HasInspectorTextSaveFailure)
            InspectorTextSaveStatus = GitPublicationText("待保存…", "Save pending…");
        _ = RunInspectorTextAutosaveAsync(delay);
    }

    private async Task RunInspectorTextAutosaveAsync(CancellationTokenSource owner)
    {
        var token = owner.Token;
        try
        {
            await Task.Delay(InspectorAutosaveDelay, token);
            if (_inspectorAutosaveCancellation != owner || token.IsCancellationRequested) return;
            _inspectorAutosaveCancellation = null;
            await SaveInspectorTextCoreAsync(closeEditor: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_inspectorAutosaveCancellation == owner) _inspectorAutosaveCancellation = null;
            owner.Dispose();
        }
    }

    private void StopInspectorTextAutosave()
    {
        var owner = _inspectorAutosaveCancellation;
        _inspectorAutosaveCancellation = null;
        owner?.Cancel();
        // The scheduled continuation owns disposal.
    }

    [RelayCommand]
    private Task SaveInspectorTextAsync() => SaveInspectorTextCoreAsync(closeEditor: true);

    private async Task SaveInspectorTextCoreAsync(bool closeEditor)
    {
        if (!IsInspectorTextEditing || IsSavingInspectorText || _inspectorPendingRejoin is not null || _inspectorEditKey is not { } key ||
            CaptureInspectorEditKey() != key || _inspectorEditSnapshot is not { } snapshot ||
            _inspectorEditCancellation is not { } cancel) return;
        StopInspectorTextAutosave();
        StopInspectorWriteAccessWatch();
        var submitted = InspectorTextDraft;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inspectorTextSaveCompletion = completion;
        var writeReceipt = new TaskCompletionSource<WorkspaceTextSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _inspectorTextWriteReceipt = writeReceipt;
        IsInspectorTextWriteLocked = closeEditor;
        IsSavingInspectorText = true;
        if (!HasInspectorTextSaveFailure)
            InspectorTextSaveStatus = GitPublicationText("正在保存…", "Saving…");
        var reschedule = false;
        var waitForAccess = false;
        var reachedDisk = false;
        try
        {
            var outcome = await _writeInspectorText(snapshot, submitted, cancel.Token);
            reachedDisk = outcome == WorkspaceTextSaveOutcome.Saved;
            if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
            switch (outcome)
            {
                case WorkspaceTextSaveOutcome.Saved when closeEditor:
                    ResetInspectorTextEdit(keepDraft: false);
                    // Saving refreshes this file without changing which tab owns the close request.
                    ReloadInspectorFilePreview(ActiveInspectorFile);
                    InspectorTextSaveStatus = GitPublicationText("已保存。", "Saved.");
                    break;
                case WorkspaceTextSaveOutcome.Saved:
                    var updated = await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, cancel.Token);
                    if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
                    if (updated is null || updated.Text != submitted)
                    {
                        ReportInspectorTextConflict();
                        break;
                    }
                    _inspectorEditSnapshot = updated;
                    _inspectorEditDrafts.Remove(key);
                    HasInspectorTextSaveFailure = false;
                    reschedule = InspectorTextDraft != submitted;
                    if (!reschedule) InspectorTextSaveStatus = GitPublicationText("已保存。", "Saved.");
                    break;
                case WorkspaceTextSaveOutcome.Changed:
                    ReportInspectorTextConflict();
                    break;
                case WorkspaceTextSaveOutcome.ReadOnly:
                    HasInspectorTextSaveFailure = false;
                    InspectorTextSaveStatus = GitPublicationText(
                        "文件只读，草稿待保存。", "The file is read-only; your draft is pending.");
                    waitForAccess = true;
                    break;
                default:
                    if (!HasInspectorTextSaveFailure)
                    {
                        HasInspectorTextSaveFailure = true;
                        InspectorTextSaveStatus = GitPublicationText(
                            "无法保存此文件，草稿仍待保存。", "Could not save this file. Your draft is still pending.");
                    }
                    break;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            try
            {
                if (_inspectorEditCancellation == cancel)
                {
                    IsSavingInspectorText = false;
                    IsInspectorTextWriteLocked = false;
                    if (reschedule) ScheduleInspectorTextAutosave();
                    else if (waitForAccess) WatchInspectorWriteAccess(snapshot, key, cancel.Token);
                }
            }
            finally
            {
                WorkspaceTextSnapshot? confirmed = null;
                try
                {
                    if (reachedDisk && _inspectorEditDrafts.TryGetValue(key, out var retired) &&
                        retired.OwnSave == writeReceipt.Task)
                    {
                        // The old edit token was retired; the read still has the original
                        // key, bounded path validation, and the application's lifetime.
                        using var verify = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
                        verify.CancelAfter(TimeSpan.FromSeconds(5));
                        var disk = await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, verify.Token);
                        if (disk is not null && disk.Text == submitted && disk.Utf8Bom == snapshot.Utf8Bom)
                            confirmed = disk;
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    if (_inspectorTextWriteReceipt == writeReceipt) _inspectorTextWriteReceipt = null;
                    writeReceipt.TrySetResult(confirmed);
                    if (_inspectorTextSaveCompletion == completion) _inspectorTextSaveCompletion = null;
                    completion.TrySetResult();
                }
            }
        }
    }

    private void WatchInspectorWriteAccess(WorkspaceTextSnapshot snapshot, InspectorEditKey key, CancellationToken token)
    {
        StopInspectorWriteAccessWatch();
        if (token.IsCancellationRequested) return;
        try
        {
            var folder = Path.GetDirectoryName(snapshot.FilePath);
            if (folder is null) return;
            var watch = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.Attributes | NotifyFilters.Security };
            _inspectorWriteAccessWatcher = watch;

            void Probe()
            {
                if (_inspectorWriteAccessWatcher != watch || token.IsCancellationRequested ||
                    !IsInspectorTextEditing || CaptureInspectorEditKey() != key)
                    return;
                try
                {
                    if (File.GetAttributes(snapshot.FilePath).HasFlag(FileAttributes.ReadOnly))
                        return;
                    StopInspectorWriteAccessWatch();
                    ScheduleInspectorTextAutosave();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A later access event or a manual save can retry.
                }
            }

            watch.Changed += (_, args) =>
            {
                if (string.Equals(args.FullPath, snapshot.FilePath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    Dispatcher.UIThread.Post(Probe);
            };
            watch.EnableRaisingEvents = true;
            // The mode can change before the watcher is installed.
            Probe();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StopInspectorWriteAccessWatch();
        }
    }

    private void StopInspectorWriteAccessWatch()
    {
        var watch = _inspectorWriteAccessWatcher;
        _inspectorWriteAccessWatcher = null;
        watch?.Dispose();
    }

    private void ReportInspectorTextConflict()
    {
        HasInspectorTextSaveFailure = false;
        InspectorTextSaveStatus = GitPublicationText(
            "磁盘上的文件已变更，未覆盖。你的草稿仍在编辑器中。",
            "The file changed on disk and was not overwritten. Your draft is still in the editor.");
    }

    [RelayCommand]
    private void DismissInspectorTextSaveFailure()
    {
        if (!HasInspectorTextSaveFailure) return;
        HasInspectorTextSaveFailure = false;
        InspectorTextSaveStatus = IsSavingInspectorText
            ? GitPublicationText("正在保存…", "Saving…")
            : _inspectorEditSnapshot is { } snapshot && InspectorTextDraft != snapshot.Text
                ? GitPublicationText("待保存…", "Save pending…")
                : "";
    }

    internal bool NeedsInspectorCloseFlush => IsInspectorTextEditing &&
        (_inspectorPendingRejoin is not null || IsSavingInspectorText ||
            _inspectorEditSnapshot is { } snapshot && InspectorTextDraft != snapshot.Text);

    internal async Task<bool> FlushInspectorForWindowCloseAsync()
    {
        if (IsOrchestrationClosing || ActiveInspectorFile is not { } file || _inspectorEditKey is not { } key ||
            CaptureInspectorEditKey() != key || _inspectorEditCancellation is not { } editor) return false;
        var visit = ComposerDraftVisit;
        var navigation = _inspectorOpenFileRequest;
        var selection = _threadSelectionRequest;
        bool OwnsClose() => !IsOrchestrationClosing && ComposerDraftVisit == visit &&
            navigation == _inspectorOpenFileRequest && selection == _threadSelectionRequest &&
            ReferenceEquals(file, ActiveInspectorFile) && CaptureInspectorEditKey() == key &&
            (_inspectorEditCancellation is null || _inspectorEditCancellation == editor);

        if (IsSavingInspectorText)
        {
            // Join an earlier write without automatically retrying a failed save.
            if (_inspectorTextSaveCompletion is not { } pending) return false;
            var before = _inspectorEditSnapshot;
            await pending.Task;
            if (!OwnsClose() || IsInspectorTextEditing && ReferenceEquals(before, _inspectorEditSnapshot)) return false;
        }

        if (!await FlushInspectorTextBeforeCloseAsync(file)) return false;
        // A synchronous writer must still unwind the original Closing event first.
        await Task.Yield();
        return OwnsClose() && !NeedsInspectorCloseFlush;
    }

    private async Task<bool> FlushInspectorTextBeforeCloseAsync(InlineFileReference file)
    {
        if (!IsInspectorTextEditing || ActiveInspectorFile?.FullPath != file.FullPath)
            return true;
        // Closing/navigating through the normal save-and-close route must
        // not mistake an unadmitted draft for a clean editor. Cancel remains
        // available to stop waiting without discarding that retained draft.
        if (_inspectorPendingRejoin is not null) return false;
        var key = CaptureInspectorEditKey();
        while (IsSavingInspectorText)
        {
            if (_inspectorTextSaveCompletion is not { } pending) return false;
            await pending.Task;
            if (CaptureInspectorEditKey() != key) return false;
        }
        if (!IsInspectorTextEditing || _inspectorEditSnapshot is not { } snapshot || InspectorTextDraft == snapshot.Text)
            return true;

        await SaveInspectorTextCoreAsync(closeEditor: true);
        // On conflict or failed I/O leave this editor open with its draft
        // and explanatory status, rather than silently discarding the edit.
        return CaptureInspectorEditKey() == key && !IsInspectorTextEditing;
    }

    [RelayCommand]
    private void CancelInspectorTextEdit()
    {
        if (IsSavingInspectorText) return;
        // Cancel a pending rejoin without discarding the newer retained text
        // or claiming the old receipt is a completed save.
        var awaitingReceipt = _inspectorPendingRejoin is not null;
        ResetInspectorTextEdit(keepDraft: awaitingReceipt);
        // Otherwise Cancel discards only unsaved edits; completed saves are now the preview source.
        ReloadInspectorFilePreview(ActiveInspectorFile);
    }

    private void ResetInspectorTextEdit(bool keepDraft)
    {
        StopInspectorTextAutosave();
        StopInspectorWriteAccessWatch();
        if (_inspectorEditKey is { } key)
        {
            if (keepDraft && _inspectorEditSnapshot is { } snapshot && InspectorTextDraft != snapshot.Text)
                _inspectorEditDrafts[key] = new(snapshot, InspectorTextDraft, _inspectorTextWriteReceipt?.Task);
            else if (!keepDraft)
                _inspectorEditDrafts.Remove(key);
        }
        var wasPendingRejoin = _inspectorPendingRejoin is not null;
        _inspectorEditKey = null;
        _inspectorEditSnapshot = null;
        _inspectorPendingRejoin = null;
        _inspectorTextReloadRequest = null;
        _inspectorTextWriteReceipt = null;
        HasInspectorTextSaveFailure = false;
        var cancellation = _inspectorEditCancellation;
        _inspectorEditCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        IsSavingInspectorText = false;
        IsInspectorTextWriteLocked = false;
        IsInspectorTextEditing = false;
        InspectorTextDraft = "";
        if (wasPendingRejoin && _inspectorEditCancellation is null)
            InspectorTextSaveStatus = "";
        if (_inspectorSvgOwner is not null) NotifyInspectorSvg();
    }
}
