using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed record ConversationTitleEdit(MainWindowViewModel Workspace, string ThreadId, string Original);
    private ConversationTitleEdit? _conversationTitleEdit;

    private void WireConversationTitleRename()
    {
        ConversationTitleButton.AddHandler(PointerPressedEvent, BeginConversationTitleRenameFromPointer, RoutingStrategies.Tunnel);
        ConversationTitleButton.KeyDown += (_, args) =>
        {
            if (args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None)
                args.Handled = BeginConversationTitleRename();
        };
        ConversationTitleEditor.LostFocus += (_, _) => FinishConversationTitleRename(commit: true, focusHeader: false);
        Closing += (_, _) => FinishConversationTitleRename(commit: false, focusHeader: false);
    }

    private bool TryHandleConversationTitleRenameKey(KeyEventArgs args)
    {
        if (_conversationTitleEdit is null || !ConversationTitleEditor.IsKeyboardFocusWithin ||
            args.KeyModifiers != KeyModifiers.None || args.Key is not (Key.Enter or Key.Escape))
            return false;
        args.Handled = true;
        FinishConversationTitleRename(commit: args.Key == Key.Enter, focusHeader: true);
        return true;
    }

    private void BeginConversationTitleRenameFromPointer(object? sender, PointerPressedEventArgs args)
    {
        if (args.ClickCount == 2 && args.GetCurrentPoint(ConversationTitleButton).Properties.IsLeftButtonPressed &&
            args.KeyModifiers == KeyModifiers.None)
            args.Handled = BeginConversationTitleRename();
    }

    private bool BeginConversationTitleRename()
    {
        if (_conversationTitleEdit is not null || _workspace is not { CanWriteMainConversation: true, IsOverlayOpen: false,
            IsModelPickerOpen: false, ActiveThread: { } thread } workspace) return false;
        _conversationTitleEdit = new(workspace, thread.ThreadId, thread.Title);
        ConversationTitleEditor.Text = thread.Title;
        ConversationTitleEditor.IsVisible = true;
        ConversationTitleEditor.Focus();
        ConversationTitleEditor.SelectAll();
        ConversationTitleButton.IsVisible = false;
        return true;
    }

    private void CancelConversationTitleRenameIfOwnerChanged(MainWindowViewModel workspace)
    {
        if (_conversationTitleEdit is { } edit && (!ReferenceEquals(edit.Workspace, workspace) ||
            workspace.ActiveThread?.ThreadId != edit.ThreadId))
            FinishConversationTitleRename(commit: false, focusHeader: false);
    }

    private void FinishConversationTitleRename(bool commit, bool focusHeader)
    {
        if (_conversationTitleEdit is not { } edit) return;
        _conversationTitleEdit = null; // Hiding the editor can synchronously raise LostFocus.
        var text = ConversationTitleEditor.Text?.Trim();
        var stillOwns = ReferenceEquals(edit.Workspace, _workspace) && edit.Workspace.CanWriteMainConversation &&
            edit.Workspace.ActiveThread?.ThreadId == edit.ThreadId;
        ConversationTitleButton.IsVisible = true;
        ConversationTitleEditor.IsVisible = false;
        if (!stillOwns) return;
        if (commit && text is { Length: > 0 } && !string.Equals(text, edit.Original.Trim(), StringComparison.Ordinal) &&
            edit.Workspace.ActiveThread is { } current)
            edit.Workspace.RenameThread(current, text);
        if (focusHeader && _conversationTitleEdit is null && ReferenceEquals(edit.Workspace, _workspace) &&
            _workspace?.ActiveThread?.ThreadId == edit.ThreadId && ConversationTitleButton.IsEffectivelyVisible)
            ConversationTitleButton.Focus();
    }
}
