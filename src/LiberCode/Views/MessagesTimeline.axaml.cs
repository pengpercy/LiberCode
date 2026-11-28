using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline : UserControl
{
    private const double BottomTolerance = 14;
    private MainWindowViewModel? _workspace;
    private string? _threadId;
    private bool _followTail;
    private bool _hasMeasuredTimeline;

    public MessagesTimeline()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SetWorkspace(DataContext as MainWindowViewModel);
    }

    private void SetWorkspace(MainWindowViewModel? workspace)
    {
        if (_workspace is not null)
            _workspace.PropertyChanged -= WorkspaceChanged;
        _workspace = workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged += WorkspaceChanged;
            ResetThreadScroll(workspace);
        }
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) && sender is MainWindowViewModel workspace &&
            _threadId != workspace.ActiveThread?.ThreadId)
            ResetThreadScroll(workspace);
    }

    private void ResetThreadScroll(MainWindowViewModel workspace)
    {
        _threadId = workspace.ActiveThread?.ThreadId;
        _followTail = false;
        _hasMeasuredTimeline = false;
        MessageScroll.Offset = default;
        UpdateScrollButton();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs args)
    {
        if (MessageScroll is null || ScrollLatest is null)
            return;

        if (!_hasMeasuredTimeline)
        {
            _hasMeasuredTimeline = MessageScroll.Viewport.Height > 0;
            _followTail = DistanceToBottom() <= BottomTolerance;
        }
        else if (_followTail && (args.ExtentDelta.Y > 0 || args.ViewportDelta.Y < 0))
            Dispatcher.UIThread.Post(() =>
            {
                if (_followTail)
                    MessageScroll.ScrollToEnd();
            }, DispatcherPriority.Loaded);
        else if (args.OffsetDelta.Y != 0)
            _followTail = DistanceToBottom() <= BottomTolerance;

        UpdateScrollButton();
    }

    private double DistanceToBottom() => MessageScroll.Extent.Height - MessageScroll.Viewport.Height - MessageScroll.Offset.Y;

    private void UpdateScrollButton() => ScrollLatest.IsVisible = DistanceToBottom() > BottomTolerance;

    private void ScrollToLatest(object? sender, RoutedEventArgs args)
    {
        _followTail = true;
        MessageScroll.ScrollToEnd();
        UpdateScrollButton();
    }

    private void JumpToTurn(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn } ||
            _workspace is not { } workspace)
            return;

        var index = workspace.ActiveTurns.IndexOf(turn);
        if (index < 0 || TurnList.ContainerFromIndex(index) is not { } container ||
            container.TranslatePoint(default, MessageScroll) is not { } location)
            return;

        _followTail = false;
        MessageScroll.Offset = new Vector(0, Math.Clamp(MessageScroll.Offset.Y + location.Y - 12, 0, MessageScroll.ScrollBarMaximum.Y));
    }
}
