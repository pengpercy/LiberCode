using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // Picker, project bindings, terminal and text composition have first refusal.
    private bool TryCycleWorkspaceFocus(MainWindowViewModel workspace, KeyEventArgs args)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((args.KeyModifiers & ~(primary | KeyModifiers.Shift)) != 0 ||
            args.Source is not InputElement source || !CanCycleWorkspaceFocus(workspace, source) ||
            !workspace.IsLocalShortcutUnclaimed(args) || workspace.Settings.MatchesThreadPanelShortcut(args))
            return false;

        return CycleWorkspaceFocus(workspace, source, (args.KeyModifiers & KeyModifiers.Shift) != 0,
            args.KeyModifiers == KeyModifiers.None);
    }

    private bool CanCycleWorkspaceFocusOwner(MainWindowViewModel workspace) =>
        IsActive && IsVisible && !workspace.IsSettingsOpen && !workspace.IsOverlayOpen &&
        !workspace.IsModelPickerOpen && !workspace.IsComposerMenuOpen && _conversationTitleEdit is null &&
        _commandPalette is not { IsVisible: true } && !DetailsPopup.IsOpen &&
        !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);

    private bool CanCycleWorkspaceFocus(MainWindowViewModel workspace, InputElement source) =>
        source.IsFocused && ReferenceEquals(FocusManager?.GetFocusedElement(), source) &&
        CanCycleWorkspaceFocusOwner(workspace);

    private void CycleWorkspaceFocusAfterPalette(MainWindowViewModel workspace, Control? previous,
        string? context, long visit, int direction)
    {
        // The explicit selection is delivered only after the native focus trap
        // closes. It owns its opening region, not a newer conversation or an
        // independently focused control. Never synthesize a function key.
        bool Owns() => direction is 1 or -1 && ReferenceEquals(_workspace, workspace) &&
            ReferenceEquals(DataContext, workspace) && workspace.ComposerContextId == context &&
            workspace.ComposerDraftVisit == visit &&
            _commandPalette is null && !DeleteConversationOverlay.IsVisible &&
            CanCycleWorkspaceFocusOwner(workspace);

        bool PriorOwns() => Owns() &&
            previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } &&
            previous.IsAttachedToVisualTree() && TopLevel.GetTopLevel(previous) == this &&
            !IsSidebarShortcutOwnedByTerminal(previous) && !HasPriorFocusPreedit(previous);

        if (!PriorOwns() || previous is null) return;
        var current = FocusManager?.GetFocusedElement();
        if (current is not null && !ReferenceEquals(current, previous)) return;
        // Some native modal returns leave the owner temporarily unfocused.
        // Restore only the exact original control, never overwrite a new one.
        if (!previous.IsFocused && !previous.Focus()) return;
        // Native focus can synchronously commit a different route or establish
        // composition on the original editor. Repeat the exact owner and IME
        // checks before a directional move so the composing editor wins.
        if (!PriorOwns() || !CanCycleWorkspaceFocus(workspace, previous)) return;
        CycleWorkspaceFocus(workspace, previous, direction < 0, direction > 0);
    }

    private static bool HasPriorFocusPreedit(Control previous)
    {
        if (previous is TextPresenter { PreeditText: { Length: > 0 } }) return true;
        // Only the originating text control owns this guard, not unrelated
        // inputs elsewhere in the workspace or the retired modal's search box.
        var editor = previous as TextBox ?? previous.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        return editor?.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 }) == true;
    }

    private bool CycleWorkspaceFocus(MainWindowViewModel workspace, InputElement source, bool reverse, bool plainForward)
    {
        if (plainForward && ReferenceEquals(source, Inspector.FocusedSideReply) &&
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
