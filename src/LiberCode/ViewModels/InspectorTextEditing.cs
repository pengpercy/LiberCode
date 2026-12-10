using Avalonia.Threading;
using LiberCode.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorEditKey(string Owner, string Root, string Path);
    private sealed record InspectorEditDraft(WorkspaceTextSnapshot Snapshot, string Draft);

    private readonly Dictionary<InspectorEditKey, InspectorEditDraft> _inspectorEditDrafts = [];
    private InspectorEditKey? _inspectorEditKey;
    private WorkspaceTextSnapshot? _inspectorEditSnapshot;
    private Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>>
        _writeInspectorText = WorkspaceTextEdit.SaveAsync;
    private CancellationTokenSource? _inspectorEditCancellation;
    private TaskCompletionSource? _inspectorTextSaveCompletion;
    private CancellationTokenSource? _inspectorAutosaveCancellation;
    private FileSystemWatcher? _inspectorWriteAccessWatcher;
    private static readonly TimeSpan InspectorAutosaveDelay = TimeSpan.FromMilliseconds(500);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStartInspectorTextEdit))]
    private bool _canEditInspectorText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStartInspectorTextEdit))]
    private bool _isInspectorTextEditing;
    [ObservableProperty] private bool _isSavingInspectorText;
    [ObservableProperty] private string _inspectorTextDraft = "";
    [ObservableProperty] private string _inspectorTextSaveStatus = "";

    public bool CanStartInspectorTextEdit => CanEditInspectorText && !IsInspectorTextEditing;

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
        _inspectorEditKey = key;
        InspectorTextSaveStatus = "";
        try
        {
            if (_inspectorEditDrafts.TryGetValue(key, out var draft))
            {
                // A write may already have reached the file before this editor was retired.
                // Only adopt the current snapshot when it has exactly the retained draft.
                var current = await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, cancel.Token);
                if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
                if (current is not null && current.Text == draft.Draft)
                {
                    _inspectorEditSnapshot = current;
                    _inspectorEditDrafts.Remove(key);
                }
                else
                    _inspectorEditSnapshot = draft.Snapshot;
                InspectorTextDraft = draft.Draft;
                IsInspectorTextEditing = true;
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
    }

    partial void OnInspectorTextDraftChanged(string value) => ScheduleInspectorTextAutosave();

    private void ScheduleInspectorTextAutosave()
    {
        if (!IsInspectorTextEditing || IsSavingInspectorText ||
            _inspectorEditSnapshot is not { } snapshot || _inspectorEditCancellation is not { } edit) return;
        StopInspectorTextAutosave();
        if (InspectorTextDraft == snapshot.Text)
        {
            InspectorTextSaveStatus = "";
            return;
        }
        var delay = CancellationTokenSource.CreateLinkedTokenSource(edit.Token);
        _inspectorAutosaveCancellation = delay;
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
        if (!IsInspectorTextEditing || IsSavingInspectorText || _inspectorEditKey is not { } key ||
            CaptureInspectorEditKey() != key || _inspectorEditSnapshot is not { } snapshot ||
            _inspectorEditCancellation is not { } cancel) return;
        StopInspectorTextAutosave();
        StopInspectorWriteAccessWatch();
        var submitted = InspectorTextDraft;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inspectorTextSaveCompletion = completion;
        IsSavingInspectorText = true;
        InspectorTextSaveStatus = "";
        var reschedule = false;
        var waitForAccess = false;
        try
        {
            var outcome = await _writeInspectorText(snapshot, submitted, cancel.Token);
            if (_inspectorEditCancellation != cancel || CaptureInspectorEditKey() != key) return;
            switch (outcome)
            {
                case WorkspaceTextSaveOutcome.Saved when closeEditor:
                    ResetInspectorTextEdit(keepDraft: false);
                    OnActiveInspectorFileChanged(ActiveInspectorFile);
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
                    InspectorTextSaveStatus = GitPublicationText("已保存。", "Saved.");
                    reschedule = InspectorTextDraft != submitted;
                    break;
                case WorkspaceTextSaveOutcome.Changed:
                    ReportInspectorTextConflict();
                    break;
                case WorkspaceTextSaveOutcome.ReadOnly:
                    InspectorTextSaveStatus = GitPublicationText(
                        "文件只读，草稿待保存。", "The file is read-only; your draft is pending.");
                    waitForAccess = true;
                    break;
                default:
                    InspectorTextSaveStatus = GitPublicationText("无法保存此文件。", "Could not save this file.");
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
                    if (reschedule) ScheduleInspectorTextAutosave();
                    else if (waitForAccess) WatchInspectorWriteAccess(snapshot, key, cancel.Token);
                }
            }
            finally
            {
                if (_inspectorTextSaveCompletion == completion) _inspectorTextSaveCompletion = null;
                completion.TrySetResult();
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

    private void ReportInspectorTextConflict() => InspectorTextSaveStatus = GitPublicationText(
        "磁盘上的文件已变更，未覆盖。你的草稿仍在编辑器中。",
        "The file changed on disk and was not overwritten. Your draft is still in the editor.");

    private async Task<bool> FlushInspectorTextBeforeCloseAsync(InlineFileReference file)
    {
        if (!IsInspectorTextEditing || ActiveInspectorFile?.FullPath != file.FullPath)
            return true;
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
        ResetInspectorTextEdit(keepDraft: false);
        // Cancel discards only unsaved edits; any completed autosave is now the preview source.
        ReloadInspectorFilePreview(ActiveInspectorFile);
    }

    private void ResetInspectorTextEdit(bool keepDraft)
    {
        StopInspectorTextAutosave();
        StopInspectorWriteAccessWatch();
        if (_inspectorEditKey is { } key)
        {
            if (keepDraft && _inspectorEditSnapshot is { } snapshot && InspectorTextDraft != snapshot.Text)
                _inspectorEditDrafts[key] = new(snapshot, InspectorTextDraft);
            else if (!keepDraft)
                _inspectorEditDrafts.Remove(key);
        }
        _inspectorEditKey = null;
        _inspectorEditSnapshot = null;
        var cancellation = _inspectorEditCancellation;
        _inspectorEditCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        IsSavingInspectorText = false;
        IsInspectorTextEditing = false;
        InspectorTextDraft = "";
    }
}
