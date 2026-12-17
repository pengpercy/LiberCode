using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private readonly HashSet<(string Project, string Thread, string Turn, string? Run, int Ordinal)> _hiddenFailures = [];
    private readonly Queue<(string Project, string Thread, string Turn, string? Run, int Ordinal)> _hiddenFailureOrder = [];
    private const int MaximumDismissedFailureNotices = 256;

    private bool TryOwnFailedNotice(StackPanel panel,
        out (string Project, string Thread, string Turn, string? Run, int Ordinal) key)
    {
        key = default;
        if (!_attachedView || _workspace is not { ActiveThread: { } thread, IsImportedPreview: false, IsScheduledWorker: false } workspace ||
            TopLevel.GetTopLevel(this) is not MainWindow window || !ReferenceEquals(window.DataContext, workspace) ||
            !ReferenceEquals(TopLevel.GetTopLevel(panel), window) || !this.IsVisualAncestorOf(panel) ||
            panel.DataContext is not TimelineNotice { CanDismissFailure: true, DurableOrdinal: { } ordinal } notice ||
            panel.GetVisualAncestors().OfType<Control>().Select(control => control.DataContext)
                .OfType<ChatTurnViewModel>().FirstOrDefault() is not { IsLive: false } turn ||
            !workspace.ActiveTurns.Any(active => ReferenceEquals(active, turn)) ||
            !workspace.Projects.Any(project => project.Id == thread.ProjectId && !project.IsArchived && !project.IsRemote) ||
            turn.Record.Notices is not { } notices || (uint)ordinal >= (uint)notices.Count ||
            !ReferenceEquals(notices[ordinal], notice.Notice))
            return false;

        key = (thread.ProjectId, thread.ThreadId, turn.Record.TurnId, turn.Record.Execution?.ApplicationRunId, ordinal);
        return true;
    }

    private void FailureNoticeLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not StackPanel panel) return;
        RefreshDismissedFailure(panel);
        // Template rows may load before inherited item ownership is ready.
        // Resolve it once again after layout; never carry a stale key forward.
        Dispatcher.UIThread.Post(() =>
        {
            if (this.IsVisualAncestorOf(panel)) RefreshDismissedFailure(panel);
        }, DispatcherPriority.Loaded);
    }

    private void FailureNoticeContextChanged(object? sender, EventArgs e)
    {
        if (sender is StackPanel panel) RefreshDismissedFailure(panel);
    }

    private void RefreshDismissedFailure(StackPanel panel)
    {
        // Recycled or non-owned rows must not inherit stale visibility or
        // advertise a dismissal action their current owner cannot perform.
        var owned = TryOwnFailedNotice(panel, out var key);
        if (panel.Children.OfType<StackPanel>().SelectMany(actions => actions.Children.OfType<Button>())
                .FirstOrDefault(button => button.Name == "DismissTurnFailureNotice") is { } dismiss)
            dismiss.IsVisible = owned;
        panel.IsVisible = !owned || !_hiddenFailures.Contains(key);
    }

    private void DismissFailureNotice(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEffectivelyVisible: true } button || !OwnsViewport(_follow.Visit) ||
            button.GetVisualAncestors().OfType<StackPanel>()
                .FirstOrDefault(panel => panel.Name == "DurableTurnNoticeRow" && panel.IsEffectivelyVisible) is not { } row ||
            !ReferenceEquals(button.DataContext, row.DataContext) || !TryOwnFailedNotice(row, out var key))
            return;

        if (_hiddenFailures.Add(key))
        {
            _hiddenFailureOrder.Enqueue(key);
            if (_hiddenFailureOrder.Count > MaximumDismissedFailureNotices)
                _hiddenFailures.Remove(_hiddenFailureOrder.Dequeue());
        }
        e.Handled = true;
        row.IsVisible = false;
    }
}
