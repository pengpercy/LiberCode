using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private bool _guideChordHeld;
    private KeyModifiers _heldQueueGuideModifiers;

    private void ConfigureQueueEditor()
    {
        QueueEditPanel.AddHandler(KeyDownEvent, HandleQueueEditorKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, HandleQueueGuideKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, args) => { if (args.Key == Key.Enter) _guideChordHeld = false; },
            RoutingStrategies.Tunnel, handledEventsToo: true);
        MessageInput.LostFocus += (_, _) => _guideChordHeld = false;
        QueuedEditInput.LostFocus += (_, _) => _guideChordHeld = false;
    }

    private void HandleQueueGuideKey(object? sender, KeyEventArgs args)
    {
        var actionFocused = args.Key == Key.Enter && QueueActionOwnsKey(args);
        // Avalonia Button activates on Enter regardless of its modifiers.
        // A modified Enter on a queue action belongs to the shortcut layer,
        // even when no safe guide is possible; never turn it into a row click.
        if (actionFocused && args.KeyModifiers != KeyModifiers.None) args.Handled = true;
        if (DataContext is not MainWindowViewModel { IsOverlayOpen: false, IsModelPickerOpen: false } workspace)
            return;

        // T3 edits the newest queued item from the start of the ordinary composer.
        // This is an explicit edit gesture, never a request to send or clear the draft.
        if (args.Key == Key.Up && args.KeyModifiers == KeyModifiers.Alt &&
            MessageInput.IsKeyboardFocusWithin && MessageInput.CaretIndex == 0 &&
            MessageInput.SelectionStart == MessageInput.SelectionEnd && !ImeOwnsEditorKey(args.Key) &&
            !workspace.IsComposerMenuOpen && !workspace.IsBrowsingComposerHistory && workspace.CanWriteMainConversation &&
            !workspace.IsEditingQueuedPrompt && !workspace.HasProviderQuestion && !workspace.IsRecordingVoice &&
            workspace.ActiveThread is { } thread &&
            workspace.QueuedPrompts.LastOrDefault() is { CanEdit: true, NeedsReview: false, NeedsContentReview: false } edit &&
            workspace.EditQueuedPromptCommand.CanExecute(edit))
        {
            args.Handled = true;
            workspace.IsQueueExpanded = true;
            _ = EditQueueItemAsync(workspace, thread.ThreadId, edit);
            return;
        }

        if (args.Key != Key.Enter) return;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var normalEditor = MessageInput.IsKeyboardFocusWithin && !ImeOwnsEditorKey(args.Key);
        var queueEditor = QueuedEditInput.IsKeyboardFocusWithin && !QueueImeOwnsKey(args.Key);
        var establishedChord = args.KeyModifiers == (primary | KeyModifiers.Shift) && (normalEditor || queueEditor);
        // Ctrl+Enter is distinct from Cmd+Enter on macOS. Elsewhere it may
        // already send a nonempty draft, so only claim it for the empty editor.
        // Reservation can temporarily make CanSteer false. An already-owned
        // physical key must not fall through to the composer on auto-repeat.
        if (_guideChordHeld && args.KeyModifiers == _heldQueueGuideModifiers &&
            (normalEditor || queueEditor || actionFocused))
        {
            args.Handled = true;
            return;
        }
        var safeGuide = workspace is { CanSteer: true, IsComposerMenuOpen: false, IsBrowsingComposerHistory: false,
                IsEditingQueuedPrompt: false, HasProviderQuestion: false, HasPendingPreviewAction: false,
                IsRecordingVoice: false, IsActiveThreadStopping: false };
        var actionChord = actionFocused && safeGuide &&
            (args.KeyModifiers == KeyModifiers.Control || args.KeyModifiers == (primary | KeyModifiers.Shift));
        var t3Chord = args.KeyModifiers == KeyModifiers.Control && normalEditor && safeGuide &&
            (OperatingSystem.IsMacOS() ||
             (string.IsNullOrWhiteSpace(MessageInput.Text) && string.IsNullOrWhiteSpace(workspace.ComposerText) &&
              workspace.Attachments.Count == 0 && !workspace.HasReplyDraft));
        if (!establishedChord && !t3Chord && !actionChord) return;
        if (!_guideChordHeld && !workspace.TryGuideQueuedHeadShortcut(repeat: false)) return;
        _guideChordHeld = true;
        _heldQueueGuideModifiers = args.KeyModifiers;
        args.Handled = true;
    }

    private bool QueueActionOwnsKey(KeyEventArgs args)
    {
        if (args.Key != Key.Enter || args.Source is not Avalonia.Visual source) return false;
        var button = source as Button ?? source.GetVisualAncestors().OfType<Button>().FirstOrDefault();
        return button is { DataContext: QueuedPrompt, IsKeyboardFocusWithin: true } && this.IsVisualAncestorOf(button);
    }

    private bool QueueImeOwnsKey(Key key) =>
        key is Key.ImeProcessed or Key.DeadCharProcessed ||
        QueuedEditInput.IsKeyboardFocusWithin && QueuedEditInput.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 });

    private bool DeferQueuedEditKey(KeyEventArgs args) =>
        QueueEditPanel.IsKeyboardFocusWithin && (args.Key is Key.Enter or Key.Escape || QueueImeOwnsKey(args.Key));

    private void HandleQueueEditorKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.S && args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            !QueueImeOwnsKey(args.Key) && QueuedEditInput.IsKeyboardFocusWithin &&
            DataContext is MainWindowViewModel { IsEditingQueuedPrompt: true } editing)
        {
            args.Handled = true;
            if (editing.TryStashQueuedPromptEdit()) FocusEditorAtEnd();
            return;
        }
        // Let the native ComboBox dismiss its own popup before Escape can
        // cancel the containing queue edit.
        if (QueuedEditRoutePicker.IsDropDownOpen) return;
        if (args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None || QueueImeOwnsKey(args.Key) ||
            DataContext is not MainWindowViewModel { IsEditingQueuedPrompt: true } workspace ||
            !workspace.CancelQueuedPromptEditCommand.CanExecute(null))
            return;

        workspace.CancelQueuedPromptEditCommand.Execute(null);
        args.Handled = true;
        FocusEditor();
    }

    private void SaveQueuedEdit(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button ||
            !ReferenceEquals(args.Source, button) || !QueueEditPanel.IsVisualAncestorOf(button) ||
            DataContext is not MainWindowViewModel { IsEditingQueuedPrompt: true, ActiveThread: { } thread } workspace ||
            TopLevel.GetTopLevel(button) is not Window window ||
            !ReferenceEquals(window, TopLevel.GetTopLevel(this)))
            return;

        var visit = workspace.ComposerDraftVisit;
        var mainDraft = workspace.ComposerText;
        var selection = (MessageInput.CaretIndex, MessageInput.SelectionStart, MessageInput.SelectionEnd);
        args.Handled = true;
        if (!workspace.TrySaveQueuedPromptEdit()) return;

        // Saving hides the old editor and can detach its button. Wait for the
        // binding update, but never reclaim focus from a new view or user action.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(DataContext, workspace) || !ReferenceEquals(TopLevel.GetTopLevel(this), window) ||
                !window.IsActive || workspace.ActiveThread?.ThreadId != thread.ThreadId ||
                workspace.ComposerDraftVisit != visit || workspace.IsEditingQueuedPrompt ||
                workspace.IsOverlayOpen || workspace.IsModelPickerOpen || workspace.IsComposerMenuOpen ||
                !workspace.CanWriteMainConversation || !MessageInput.IsEffectivelyVisible ||
                !MessageInput.IsEffectivelyEnabled || workspace.ComposerText != mainDraft ||
                (MessageInput.Text ?? "") != mainDraft || ImeOwnsEditorKey(Key.None))
                return;
            var focused = window.FocusManager?.GetFocusedElement();
            if (focused is not null && !ReferenceEquals(focused, button) && !ReferenceEquals(focused, window) &&
                !ReferenceEquals(focused, MessageInput) &&
                (focused is not Avalonia.Visual visual || !QueueEditPanel.IsVisualAncestorOf(visual)))
                return;
            if (ReferenceEquals(focused, MessageInput) &&
                selection != (MessageInput.CaretIndex, MessageInput.SelectionStart, MessageInput.SelectionEnd))
                return;
            FocusEditorAtEnd();
        }, DispatcherPriority.Loaded);
    }

    private async void EditQueueItem(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: QueuedPrompt prompt } ||
            DataContext is not MainWindowViewModel { IsEditingQueuedPrompt: false, ActiveThread: { } thread } workspace)
            return;

        await EditQueueItemAsync(workspace, thread.ThreadId, prompt);
    }

    private async Task EditQueueItemAsync(MainWindowViewModel workspace, string threadId, QueuedPrompt prompt)
    {
        ICommand command = workspace.EditQueuedPromptCommand;
        if (!command.CanExecute(prompt)) return;
        if (command is IAsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync(prompt);
        else command.Execute(prompt);

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(DataContext, workspace) || workspace.ActiveThread?.ThreadId != threadId)
                return;
            if (!workspace.IsEditingQueuedPrompt)
            {
                // Recovery requiring content/receipt review moves into the main
                // draft via the existing atomic recovery path, but never sends.
                if ((prompt.NeedsReview || prompt.NeedsContentReview) &&
                    workspace.QueuedPrompts.All(item => item.Id != prompt.Id))
                    FocusEditorAtEnd();
                return;
            }
            if (!QueuedEditInput.Focus()) return;
            var end = QueuedEditInput.Text?.Length ?? 0;
            QueuedEditInput.CaretIndex = end;
            QueuedEditInput.SelectionStart = end;
            QueuedEditInput.SelectionEnd = end;
        }, DispatcherPriority.Loaded);
    }
}
