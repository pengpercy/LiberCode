using System.ComponentModel;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private MainWindowViewModel? _undoWorkspace;
    private string? _undoOwnerId;
    private bool _undoScopeResetPending;
    private long _draftUndoScopeRevision;

    private void ObserveDraftUndoScope()
    {
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) BindDraftUndoScope(DataContext as MainWindowViewModel);
        };
        AttachedToVisualTree += (_, _) => BindDraftUndoScope(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) => BindDraftUndoScope(null);
    }

    private void BindDraftUndoScope(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(_undoWorkspace, workspace)) return;
        if (_undoWorkspace is not null) _undoWorkspace.PropertyChanged -= OnDraftUndoOwnerChanged;
        _undoWorkspace = workspace;
        _undoOwnerId = workspace?.ComposerContextId;
        if (workspace is not null) workspace.PropertyChanged += OnDraftUndoOwnerChanged;
        ResetDraftUndoScopeAfterBinding();
    }

    private void OnDraftUndoOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_undoWorkspace is not { } workspace ||
            e.PropertyName is not (nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)) ||
            workspace.ComposerContextId == _undoOwnerId) return;

        _undoOwnerId = workspace.ComposerContextId;
        ResetDraftUndoScopeAfterBinding();
    }

    private void ResetDraftUndoScopeAfterBinding()
    {
        _draftUndoScopeRevision++;
        _capturedContext = null;
        if (_undoScopeResetPending || !MessageInput.IsUndoEnabled) return;

        // One TextBox serves several drafts. Discard native undo/redo even if
        // both drafts have the same text and no Text change is observed.
        // Keep undo disabled through the pending binding updates so swapping
        // the visible draft cannot become an undoable edit in the new owner.
        MessageInput.IsUndoEnabled = false;
        _undoScopeResetPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _undoScopeResetPending = false;
            MessageInput.IsUndoEnabled = true;
        }, DispatcherPriority.Loaded);
    }
}
