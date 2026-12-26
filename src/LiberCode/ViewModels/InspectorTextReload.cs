using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private object? _inspectorTextReloadRequest;
    private long _inspectorTextInputRevision;
    public long InspectorTextReloadVersion { get; private set; }

    public bool CanReloadInspectorText => _inspectorTextReloadRequest is null && IsInspectorTextEditing &&
        _inspectorPendingRejoin is null && !IsSavingInspectorText && _inspectorEditSnapshot is { } snapshot &&
        InspectorTextDraft == snapshot.Text;

    [RelayCommand]
    private Task ReloadInspectorTextFromDiskAsync() => ReloadInspectorTextAsync();

    private async Task ReloadInspectorTextAsync(Func<bool>? observesCurrentEditor = null)
    {
        if (observesCurrentEditor?.Invoke() == false || !CanReloadInspectorText || _inspectorEditKey is not { } key || CaptureInspectorEditKey() != key ||
            _inspectorEditSnapshot is not { } saved || _inspectorEditCancellation is not { } visit)
            return;
        var revision = _inspectorTextInputRevision;
        var request = new object();
        _inspectorTextReloadRequest = request;
        OnPropertyChanged(nameof(CanReloadInspectorText));
        var token = visit.Token;
        try
        {
            using var deadline = observesCurrentEditor is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline?.CancelAfter(TimeSpan.FromSeconds(2));
            var current = observesCurrentEditor is null
                ? await WorkspaceTextEdit.ReadAsync(key.Path, key.Root, token)
                : await WorkspaceTextEdit.ReadObservedAsync(saved, deadline!.Token);
            if (!ReferenceEquals(_inspectorTextReloadRequest, request) || !ReferenceEquals(_inspectorEditCancellation, visit) ||
                token.IsCancellationRequested || CaptureInspectorEditKey() != key || !IsInspectorTextEditing ||
                IsSavingInspectorText || _inspectorTextInputRevision != revision || InspectorTextDraft != saved.Text ||
                !ReferenceEquals(_inspectorEditSnapshot, saved) || observesCurrentEditor?.Invoke() == false) return;
            if (observesCurrentEditor is not null &&
                (current is null || current.Identity != saved.Identity || current.Digest == saved.Digest)) return;
            if (current is null)
            {
                InspectorTextSaveStatus = GitPublicationText("无法重新读取此文件。", "Could not reload this file.");
                return;
            }

            StopInspectorTextAutosave();
            StopInspectorWriteAccessWatch();
            var replaced = current.Identity != saved.Identity;
            if (replaced) _taskFileGeneration++;
            _inspectorEditSnapshot = current;
            _inspectorEditDrafts.Remove(key);
            HasInspectorTextSaveFailure = false;
            if (current.Text != saved.Text)
            {
                // Alert the view before assigning the externally loaded text:
                // this is a new disk baseline, not an Undo-able user edit.
                InspectorTextReloadVersion++;
                OnPropertyChanged(nameof(InspectorTextReloadVersion));
                InspectorTextDraft = current.Text;
            }
            else if (replaced && CanPreviewInspectorMarkdown)
            {
                // The bytes can be identical after replacement. Rebind the preview
                // without treating the same text as a user edit or an undo reset.
                OnPropertyChanged(nameof(InspectorTextDraft));
            }
            InspectorTextSaveStatus = GitPublicationText("已从磁盘重新加载。", "Reloaded from disk.");
        }
        catch (OperationCanceledException) when (observesCurrentEditor is not null || token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_inspectorTextReloadRequest, request))
            {
                _inspectorTextReloadRequest = null;
                OnPropertyChanged(nameof(CanReloadInspectorText));
            }
        }
    }
}
