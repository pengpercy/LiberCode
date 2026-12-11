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
    private void ConfigureQueueEditor() =>
        QueueEditPanel.AddHandler(KeyDownEvent, HandleQueueEditorKey, RoutingStrategies.Tunnel);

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
