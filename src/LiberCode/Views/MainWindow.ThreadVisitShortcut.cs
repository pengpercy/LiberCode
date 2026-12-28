using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // T3's default navigation.back/forward chords are distinct from the
    // configurable adjacent-thread shortcuts and exclude terminal focus.
    // Reuse the visited-route transaction rather than reordering the shelf.
    private bool TryHandleThreadVisitShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (args.Handled || args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            (args.ConsumedModifiers.GetValueOrDefault() & (OperatingSystem.IsMacOS() ?
                KeyModifiers.Meta : KeyModifiers.Control)) != 0)
            return false;
        var back = WorkspaceShortcutKeys.MatchesPrimary(args, "[");
        var forward = WorkspaceShortcutKeys.MatchesPrimary(args, "]");
        if (back == forward || args.Source is not Control { IsFocused: true } source) return false;

        var inputRevision = _terminalThreadNavigationInputRevision;
        var surfaceRevision = _titlebarHistorySurfaceRevision;
        var lostFocus = false;
        if (!OwnsSource() || !workspace.OwnsThreadVisitHistory) return false;
        args.Handled = true;
        source.LostFocus += RetireSource;
        _ = NavigateAsync();
        return true;

        bool OwnsSource()
        {
            if (lostFocus || inputRevision != _terminalThreadNavigationInputRevision ||
                workspace.Settings.MatchesPaletteShortcut(args) ||
                workspace.Settings.MatchesThreadPanelShortcut(args) || workspace.Settings.MatchesUsageOpenShortcut(args) ||
                workspace.Settings.MatchesAlternateNewConversationShortcut(args) ||
                workspace.Settings.ResolveThreadNavigationShortcut(args) != 0 || !workspace.IsLocalShortcutUnclaimed(args) ||
                surfaceRevision != _titlebarHistorySurfaceRevision ||
                !ReferenceEquals(_workspace, workspace) || !ReferenceEquals(DataContext, workspace) ||
                !ReferenceEquals(FocusManager?.GetFocusedElement(), source) || TopLevel.GetTopLevel(source) != this ||
                !source.IsFocused || !source.IsEffectivelyVisible || !source.IsEffectivelyEnabled ||
                IsSidebarShortcutOwnedByTerminal(source) || !IsActive || !IsVisible ||
                workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsModelPickerOpen ||
                workspace.IsComposerMenuOpen || workspace.IsSearchingThreads || workspace.IsThreadFindOpen ||
                workspace.IsCitationCommentOpen || workspace.IsEditingQueuedPrompt || workspace.IsBrowsingComposerHistory ||
                workspace.HasProviderQuestion || workspace.IsAddProjectOpen || workspace.IsViewingNativeAgent ||
                Sidebar.IsSearchFocused || DetailsPopup.IsOpen || DeleteConversationOverlay.IsVisible ||
                _conversationTitleEdit is not null || _commandPalette is { IsVisible: true } ||
                OpenedPopups.Any(popup => popup.IsLightDismissEnabled) || AddPanelButton.Flyout?.IsOpen == true ||
                AppUpdatePill.Flyout?.IsOpen == true)
                return false;

            if (ReferenceEquals(source, ChatComposer.FindControl<TextBox>("MessageInput")))
                return ReferenceEquals(ChatComposer.DataContext, workspace) &&
                    ChatComposer.OwnsThreadNavigationFocus && ChatComposer.HasCollapsedMessageCaret &&
                    workspace.CanWriteMainConversation;

            // Do not borrow other editors, references, or side-chat inputs.
            // Only the ordinary noneditable conversation surfaces are admitted.
            return !source.GetSelfAndVisualAncestors().OfType<TextBox>().Any() &&
                !source.GetSelfAndVisualAncestors().OfType<SelectableTextBlock>().Any(text =>
                    text.SelectionStart != text.SelectionEnd) &&
                (InSurface(Sidebar) || InSurface(Timeline) || InSurface(LeadingToolbarControls));
        }

        bool InSurface(Visual surface) => ReferenceEquals(source, surface) || surface.IsVisualAncestorOf(source);

        void RetireSource(object? sender, RoutedEventArgs change) => lostFocus = true;

        async Task NavigateAsync()
        {
            try { await workspace.NavigateThreadVisitAsync(back ? -1 : 1, OwnsSource); }
            catch (OperationCanceledException) { }
            finally { source.LostFocus -= RetireSource; }
        }
    }
}
