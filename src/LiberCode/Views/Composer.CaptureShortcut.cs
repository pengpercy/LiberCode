using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    // Only the held digit's physical release re-arms capture. Modifier
    // release, blur, settings changes and other focus lanes do not. If the
    // platform loses the digit release outside this window, the next matching
    // press is conservatively inert until its release.
    private (PhysicalKey Physical, Key Logical)? _heldCaptureShortcut;

    internal void ReleaseCaptureShortcut(KeyEventArgs args)
    {
        if (_heldCaptureShortcut is { } held &&
            (held.Physical != PhysicalKey.None && args.PhysicalKey != PhysicalKey.None
                ? held.Physical == args.PhysicalKey : held.Logical != Key.None && held.Logical == args.Key))
            _heldCaptureShortcut = null;
    }

    internal bool TryHandleCaptureShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (args.Handled || !ReferenceEquals(DataContext, workspace) || !ReferenceEquals(MessageInput.DataContext, workspace) ||
            TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true, IsVisible: true } window ||
            !ReferenceEquals(window.DataContext, workspace) || !MessageInput.IsFocused ||
            !ReferenceEquals(window.FocusManager?.GetFocusedElement(), MessageInput) ||
            args.Source is not Visual origin || !(ReferenceEquals(origin, MessageInput) || MessageInput.IsVisualAncestorOf(origin)) ||
            !MessageInput.IsEffectivelyVisible || !MessageInput.IsEffectivelyEnabled || ImeOwnsEditorKey(args.Key) ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsModelPickerOpen ||
            workspace.IsComposerMenuOpen || workspace.IsEditingQueuedPrompt || workspace.IsBrowsingComposerHistory ||
            workspace.IsCitationCommentOpen || workspace.HasProviderQuestion || !workspace.CanWriteMainConversation ||
            !workspace.Settings.MatchesComposerCaptureShortcut(args) || workspace.HasConfiguredProjectShortcut(args))
            return false;
        args.Handled = true;
        if (_heldCaptureShortcut is not null) return true;
        _heldCaptureShortcut = (args.PhysicalKey, args.Key);
        if (workspace.CanStartComposerCaptureShortcut && workspace.CaptureComposerScreenshotCommand.CanExecute(null))
            workspace.CaptureComposerScreenshotCommand.Execute(null);
        return true;
    }
}
