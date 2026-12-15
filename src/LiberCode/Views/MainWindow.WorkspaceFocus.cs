using Avalonia.Controls;
using Avalonia.Input;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // Picker, project bindings, terminal and text composition have first refusal.
    private bool TryCycleWorkspaceFocus(MainWindowViewModel workspace, KeyEventArgs args)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((args.KeyModifiers & ~(primary | KeyModifiers.Shift)) != 0 ||
            args.Source is not InputElement { IsFocused: true } source ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), source) ||
            !IsActive || !IsVisible || workspace.IsSettingsOpen || workspace.IsOverlayOpen ||
            workspace.IsModelPickerOpen || workspace.IsComposerMenuOpen || _conversationTitleEdit is not null ||
            _commandPalette is { IsVisible: true } || DetailsPopup.IsOpen ||
            OpenedPopups.Any(popup => popup.IsLightDismissEnabled) ||
            !workspace.IsLocalShortcutUnclaimed(args) || workspace.Settings.MatchesThreadPanelShortcut(args))
            return false;

        if (args.KeyModifiers == KeyModifiers.None && ReferenceEquals(source, Inspector.FocusedSideReply) &&
            TryFocusSideReplyActions(workspace)) return true;

        // The inspector header is earlier in the visual tree than the sidebar.
        // Traverse logical regions instead. Skip closing panes even during animation.
        var chat = !(workspace.IsRightPanelOpen && workspace.IsRightPanelMaximized);
        (bool Current, Control? Target)[] areas =
        [
            (Sidebar.IsKeyboardFocusWithin,
                workspace.IsSidebarOpen ? Sidebar.FindControl<Button>("NewConversationButton") : null),
            // Never activate or scroll to a message action on entering an empty conversation.
            (Timeline.IsKeyboardFocusWithin,
                chat && !workspace.IsProjectDraftOpen ? Timeline.FindControl<ScrollViewer>("MessageScroll") : null),
            (ChatComposer.IsKeyboardFocusWithin,
                chat && workspace.CanWriteMainConversation && !workspace.IsEditingQueuedPrompt
                    ? ChatComposer.FindControl<TextBox>("MessageInput") : null),
            (DetailsPane.IsKeyboardFocusWithin,
                chat && workspace.ShowInlineThreadDetails && DetailsPane.Child is ThreadDetails details
                    ? details.FindControl<Button>("EditorDropdownButton") : null),
            (Inspector.IsKeyboardFocusWithin || TrailingToolbar.IsKeyboardFocusWithin,
                workspace.IsRightPanelOpen ? AddPanelButton : null)
        ];

        var current = Array.FindIndex(areas, region => region.Current);
        var reverse = (args.KeyModifiers & KeyModifiers.Shift) != 0;
        var index = current < 0 && reverse ? 0 : current;
        for (var i = 0; i < areas.Length; i++)
        {
            index = (index + (reverse ? -1 : 1) + areas.Length) % areas.Length;
            if (index == current) return true; // No other stop: leave the current control alone.
            if (areas[index].Target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } target &&
                target.Bounds.Width > 0 && target.Bounds.Height > 0 && FocusRegion(target))
                return true;
        }
        return false;

        bool FocusRegion(Control target)
        {
            // Avalonia normally clears a TextBox selection on blur. Preserve a parked
            // main draft selection only for this user's synchronous workspace cycle.
            if (source is not TextBox { ClearSelectionOnLostFocus: true } editor ||
                !ReferenceEquals(editor, ChatComposer.FindControl<TextBox>("MessageInput")) ||
                editor.SelectionStart == editor.SelectionEnd)
                return target.Focus(NavigationMethod.Directional);

            editor.SetCurrentValue(TextBox.ClearSelectionOnLostFocusProperty, false);
            try { return target.Focus(NavigationMethod.Directional); }
            finally { editor.SetCurrentValue(TextBox.ClearSelectionOnLostFocusProperty, true); }
        }
    }
}
