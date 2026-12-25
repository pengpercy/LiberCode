using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private bool TryFocusProjectContentShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        var inputRevision = _terminalThreadNavigationInputRevision;
        bool SurfaceAvailable() => _terminalThreadNavigationInputRevision == inputRevision &&
            ReferenceEquals(_workspace, workspace) &&
            ReferenceEquals(DataContext, workspace) && IsActive && IsVisible &&
            !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
            !workspace.IsComposerMenuOpen && !workspace.IsSearchingThreads && !workspace.IsThreadFindOpen &&
            !workspace.IsCitationCommentOpen && !workspace.IsEditingQueuedPrompt && !workspace.IsBrowsingComposerHistory &&
            !workspace.HasProviderQuestion && !workspace.IsAddProjectOpen && !DeleteConversationOverlay.IsVisible &&
            !Sidebar.IsSearchFocused && !DetailsPopup.IsOpen && _conversationTitleEdit is null &&
            _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) &&
            AddPanelButton.Flyout?.IsOpen != true;

        if (args.Handled || args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            !WorkspaceShortcutKeys.MatchesPrimary(args, "f", shift: true) ||
            (args.ConsumedModifiers.GetValueOrDefault() & (OperatingSystem.IsMacOS() ?
                KeyModifiers.Meta : KeyModifiers.Control)) != 0 ||
            workspace.Settings.MatchesPaletteShortcut(args) ||
            workspace.Settings.MatchesThreadPanelShortcut(args) ||
            workspace.Settings.MatchesAlternateNewConversationShortcut(args) ||
            workspace.Settings.ResolveThreadNavigationShortcut(args) != 0 ||
            !workspace.IsLocalShortcutUnclaimed(args) || !SurfaceAvailable() ||
            args.Source is not TextBox { IsFocused: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } source ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), source) ||
            IsSidebarShortcutOwnedByTerminal(source) ||
            source.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return false;

        var composer = ReferenceEquals(source, ChatComposer.FindControl<TextBox>("MessageInput")) &&
            ChatComposer.OwnsThreadNavigationFocus && workspace.CanWriteMainConversation;
        // Do not steal a selected draft range or another visual's input gesture.
        if (composer && source.SelectionStart != source.SelectionEnd ||
            !composer && !Inspector.OwnsProjectContentShortcutInput(source))
            return false;

        if (!Inspector.TryFocusOwnedProjectContentSearch(workspace, source, SurfaceAvailable)) return false;
        args.Handled = true;
        return true;
    }
}
