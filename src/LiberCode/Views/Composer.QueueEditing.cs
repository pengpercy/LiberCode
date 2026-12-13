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
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Key != Key.Enter || args.KeyModifiers != (primary | KeyModifiers.Shift) ||
            DataContext is not MainWindowViewModel { IsOverlayOpen: false, IsModelPickerOpen: false } workspace ||
            !(QueuedEditInput.IsKeyboardFocusWithin && !QueueImeOwnsKey(args.Key) ||
                MessageInput.IsKeyboardFocusWithin && !ImeOwnsEditorKey(args.Key))) return;
        if (!_guideChordHeld && !workspace.TryGuideQueuedHeadShortcut(repeat: false)) return;
        _guideChordHeld = true;
        args.Handled = true;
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

    private async void EditQueueItem(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: QueuedPrompt prompt } ||
            DataContext is not MainWindowViewModel { IsEditingQueuedPrompt: false, ActiveThread: { } thread } workspace)
            return;

        ICommand command = workspace.EditQueuedPromptCommand;
        if (!command.CanExecute(prompt)) return;
        if (command is IAsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync(prompt);
        else command.Execute(prompt);

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(DataContext, workspace) || workspace.ActiveThread?.ThreadId != thread.ThreadId)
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
