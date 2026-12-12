using Avalonia.Controls;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private bool _inspectorEditUndoResetPending;

    private void ObserveInspectorEditUndo(string? property)
    {
        if (property != nameof(MainWindowViewModel.InspectorTextReloadVersion) || _inspectorEditUndoResetPending ||
            this.FindControl<TextBox>("InspectorTextEditor") is not { IsUndoEnabled: true } editor)
            return;

        // The same editor stays mounted during a reload. Discard just this
        // history before the disk text is bound; normal editing and saving
        // do not dispatch a reload boundary and keep their Undo/Redo state.
        _inspectorEditUndoResetPending = true;
        editor.IsUndoEnabled = false;
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorEditUndoResetPending = false;
            editor.IsUndoEnabled = true;
        }, DispatcherPriority.Loaded);
    }
}
