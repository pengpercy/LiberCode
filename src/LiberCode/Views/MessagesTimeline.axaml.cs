using System.ComponentModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using LiberCode.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline : UserControl
{
    private void OpenMessageSender(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ChatTurnViewModel turn } &&
            turn.Record.Execution?.SenderThreadId is { } threadId)
            _workspace?.OpenMessageSender(threadId);
    }

    private const double BottomTolerance = 14;
    private MainWindowViewModel? _workspace;
    private string? _threadId;
    private bool _followTail;
    private bool _hasMeasuredTimeline;
    private int _viewportIndex;
    private int _currentMinimapIndex = -1;
    private int[] _minimapRows = [];
    private bool _rebuildMinimapQueued;
    private bool _syncQueued;
    private int _jumpRevision;
    private int? _jumpIndex;

    private void TurnsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_rebuildMinimapQueued) return;
        _rebuildMinimapQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildMinimapQueued = false;
            RebuildMinimap();
            if (_jumpIndex is null) SyncMinimap();
        }, DispatcherPriority.Render);
    }

    private void RebuildMinimap()
    {
        var turns = _workspace?.ActiveTurns;
        var rows = new List<int>();
        var prompts = new List<ChatTurnViewModel>();
        // Row indices stay distinct from marker indices. Status-only rows still belong to the timeline.
        if (turns is not null)
            for (var row = 0; row < turns.Count; row++)
                if (turns[row].HasMinimapPrompt)
                {
                    rows.Add(row);
                    prompts.Add(turns[row]);
                }
        _minimapRows = rows.ToArray();
        Minimap.SetTurns(prompts);
        UpdateMinimapHeight();
    }

    private void UpdateMinimapHeight()
    {
        MinimapArea.IsVisible = _minimapRows.Length >= 2 && Bounds.Height >= 80;
        if (!MinimapArea.IsVisible) return;
        var height = MessageScroll.Bounds.Height > 0 ? MessageScroll.Bounds.Height : Bounds.Height;
        var railHeight = Math.Min((_minimapRows.Length - 1) * TimelineMinimapRail.ItemSpacing, Math.Max(64, height - 236));
        Minimap.Height = railHeight + 2;
    }

    private void OpenHistoricalAgent(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AgentRunRow row })
            _workspace?.OpenAgentRun(row, inMainPane: false);
    }

    public MessagesTimeline()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SetWorkspace(DataContext as MainWindowViewModel);
        SizeChanged += (_, _) => UpdateMinimapHeight();
        MessageScroll.SizeChanged += (_, _) => UpdateMinimapHeight();
        MessageScroll.AddHandler(PointerPressedEvent, FindTextBlock.DismissSelectionOnBackgroundPress, RoutingStrategies.Tunnel);
        Minimap.TurnSelected += SelectMinimapTurn;
        ThreadFindField.AddHandler(KeyDownEvent, HandleFindKeys, RoutingStrategies.Tunnel);
    }

    private void SetWorkspace(MainWindowViewModel? workspace)
    {
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= WorkspaceChanged;
            _workspace.ActiveTurns.CollectionChanged -= TurnsChanged;
            _workspace.ThreadFindFocusRequested -= FocusFind;
            _workspace.AssistantMessageRequested -= ScrollToResponse;
            _workspace.ThreadFindViewportIndex = null;
        }
        _workspace = workspace;
        if (workspace is null)
        {
            _jumpIndex = null;
            _jumpRevision++;
            RebuildMinimap();
        }
        if (workspace is not null)
        {
            workspace.PropertyChanged += WorkspaceChanged;
            workspace.ActiveTurns.CollectionChanged += TurnsChanged;
            workspace.ThreadFindFocusRequested += FocusFind;
            workspace.AssistantMessageRequested += ScrollToResponse;
            workspace.ThreadFindViewportIndex = () => _viewportIndex;
            ResetThreadScroll(workspace);
        }
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainWindowViewModel workspace) return;
        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) && _threadId != workspace.ActiveThread?.ThreadId)
            ResetThreadScroll(workspace);
        else if (args.PropertyName == nameof(MainWindowViewModel.ActiveThreadFindHit) && workspace.ActiveThreadFindHit is { } hit)
        {
            var index = FindDisplayedTurn(hit.TurnId);
            if (index >= 0)
                NavigateToFindHit(workspace, index, hit);
        }
    }

    private void NavigateToFindHit(MainWindowViewModel workspace, int index, ThreadFindHit hit)
    {
        if (workspace.FindRevealedWorkTurn == hit.TurnId && hit.ProgressIndex is not null)
        {
            // Let the disclosed rows contribute to the scroll extent before aligning the match.
            DispatcherTimer.RunOnce(() =>
            {
                if (workspace == _workspace && workspace.ActiveThreadFindHit == hit && FindDisplayedTurn(hit.TurnId) is var current && current >= 0)
                    Navigate(current);
            }, TimeSpan.FromMilliseconds(220));
            return;
        }
        Navigate(index);

        void Navigate(int turnIndex) => JumpToIndex(turnIndex,
            hit.IsUser ? "SearchUserMessage" : workspace.ActiveTurns[turnIndex].IsLive ? "StreamingAssistantMessage" : "SearchAssistantMessage",
            occurrence: hit.Occurrence, progressIndex: hit.ProgressIndex);
    }

    internal bool IsFindFocused => ThreadFindField.IsFocused;
    internal bool IsFindComposing => ThreadFindField.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    private void FocusFind() => Dispatcher.UIThread.Post(() =>
    {
        if (_workspace?.IsThreadFindOpen == true)
        {
            ThreadFindField.Focus();
            ThreadFindField.SelectAll();
        }
    }, DispatcherPriority.Loaded);

    private void HandleFindKeys(object? sender, KeyEventArgs args)
    {
        if (IsFindComposing || args.Key != Key.Enter ||
            args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        _workspace?.MoveThreadFindCommand.Execute(args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        args.Handled = true;
    }

    private void PreviousSearchMatch(object? sender, RoutedEventArgs args) => _workspace?.MoveThreadFindCommand.Execute(-1);
    private void NextSearchMatch(object? sender, RoutedEventArgs args) => _workspace?.MoveThreadFindCommand.Execute(1);

    private void ResetThreadScroll(MainWindowViewModel workspace)
    {
        _threadId = workspace.ActiveThread?.ThreadId;
        _followTail = true;
        _jumpRevision++;
        _jumpIndex = null;
        _viewportIndex = 0;
        _hasMeasuredTimeline = false;
        RebuildMinimap();
        MessageScroll.Offset = default;
        UpdateScrollButton();
        if (workspace.ActiveTurns.Count > 1)
            JumpToIndex(workspace.ActiveTurns.Count - 1, toEnd: true);
    }

    private int FindDisplayedTurn(string turnId)
    {
        if (_workspace is not { } workspace) return -1;
        for (var i = 0; i < workspace.ActiveTurns.Count; i++)
            if (workspace.ActiveTurns[i].Record.TurnId == turnId) return i;
        return -1;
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
        if (_syncQueued) return;
        _syncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncQueued = false;
            if (_jumpIndex is null) SyncMinimap();
        }, DispatcherPriority.Render);
    }

    private void SyncMinimap()
    {
        var first = int.MaxValue;
        var last = -1;
        var firstAtInset = int.MaxValue;
        // Inspect only realized rows so scrolling does not scan or lay out the whole conversation.
        foreach (var row in TurnList.GetRealizedContainers())
        {
            var index = TurnList.IndexFromContainer(row);
            if (index < 0 || row.TranslatePoint(default, MessageScroll) is not { } location ||
                location.Y >= MessageScroll.Viewport.Height || location.Y + row.Bounds.Height <= 0) continue;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
            if (location.Y + row.Bounds.Height > 24) firstAtInset = Math.Min(firstAtInset, index);
        }
        if (last < 0)
        {
            SetMinimapViewport(-1, -1, -1);
            return;
        }

        _viewportIndex = firstAtInset != int.MaxValue ? firstAtInset : first;
        var firstMarker = MarkerAtOrBefore(first);
        var lastMarker = MarkerAtOrBefore(last);
        var current = MarkerAtOrBefore(_viewportIndex);
        if ((current < 0 || _minimapRows[current] < _viewportIndex) && current + 1 <= lastMarker)
            current++;
        SetMinimapViewport(current, Math.Max(0, firstMarker), lastMarker);
    }

    private int MarkerAtOrBefore(int row)
    {
        var index = Array.BinarySearch(_minimapRows, row);
        return index >= 0 ? index : ~index - 1;
    }

    private void SetMinimapViewport(int current, int first, int last)
    {
        _currentMinimapIndex = current;
        Minimap.SetViewport(current, first, last);
        MinimapPrevious.IsEnabled = current > 0;
        MinimapNext.IsEnabled = current + 1 < _minimapRows.Length && DistanceToBottom() > BottomTolerance;
    }

    private double DistanceToBottom() => MessageScroll.Extent.Height - MessageScroll.Viewport.Height - MessageScroll.Offset.Y;

    private void UpdateScrollButton() => ScrollLatest.IsVisible = DistanceToBottom() > BottomTolerance;

    private void ScrollToLatest(object? sender, RoutedEventArgs args)
    {
        if (_workspace is { ActiveTurns.Count: > 0 } workspace)
            JumpToIndex(workspace.ActiveTurns.Count - 1, toEnd: true);
    }

    private async void CopyResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn, Content: SymbolIcon icon } ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(turn.AssistantMessage);
        icon.IconKey = "CheckIcon";
        DispatcherTimer.RunOnce(() => icon.IconKey = "CopyMessageIcon", TimeSpan.FromSeconds(1.2));
    }

    private void ForkResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ChatTurnViewModel turn }) _workspace?.ForkFromResponse(turn);
    }

    private void ReplyToResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ChatTurnViewModel turn } && _workspace?.BeginReply(turn) == true &&
            TopLevel.GetTopLevel(this) is MainWindow window)
            window.FindControl<Composer>("ChatComposer")?.FocusEditor();
    }

    private void OpenSentReplySource(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ChatTurnViewModel turn }) _workspace?.OpenReplySourceCommand.Execute(turn.ReplyTo);
    }

    private void ScrollToResponse(string turnId)
    {
        var index = FindDisplayedTurn(turnId);
        if (index >= 0) JumpToIndex(index, "SearchAssistantMessage");
    }

    private async void OpenMessageAttachment(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SentAttachmentViewModel attachment } || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        try
        {
            if (attachment.Preview is not null)
            {
                using var stream = File.OpenRead(attachment.FilePath);
                using var image = ComposerAttachment.DecodePreview(stream, 960);
                await Composer.ShowAttachmentImageAsync(owner, attachment.Name, image);
            }
            else if (await owner.StorageProvider.TryGetFileFromPathAsync(new Uri(attachment.FilePath)) is { } file)
            {
                using (file)
                    await owner.Launcher.LaunchFileAsync(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
        }
    }

    private void SelectMinimapTurn(int index)
    {
        if (index >= 0 && index < _minimapRows.Length)
            JumpToIndex(_minimapRows[index], "SearchUserMessage");
    }

    private void PreviousMinimapTurn(object? sender, RoutedEventArgs args) => SelectMinimapTurn(_currentMinimapIndex - 1);
    private void NextMinimapTurn(object? sender, RoutedEventArgs args) => SelectMinimapTurn(_currentMinimapIndex + 1);

    private void ForwardMinimapWheel(object? sender, PointerWheelEventArgs args)
    {
        if (args.Delta.Y == 0 || args.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (MessageScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault() is not { } viewport) return;
        // Use the same platform scroll handler and wheel deltas as the main timeline, including trackpad input.
        viewport.RaiseEvent(new PointerWheelEventArgs(viewport, args.Pointer, this, args.GetPosition(this),
            args.Timestamp, args.GetCurrentPoint(this).Properties, args.KeyModifiers, args.Delta));
        args.Handled = true;
    }

    private void LoadEarlierTurns(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel oldest } button || _workspace is not { } workspace)
            return;

        var content = button.GetVisualParent()?.GetVisualDescendants().OfType<StackPanel>()
            .FirstOrDefault(panel => panel.Name == "TurnContent");
        var offset = content?.TranslatePoint(default, MessageScroll)?.Y ?? 24;
        _followTail = false;
        var inserted = workspace.LoadEarlierHistory();
        if (inserted == 0) return;
        // Keep the first previously visible turn in place as the new page is inserted above it.
        var index = FindDisplayedTurn(oldest.Record.TurnId);
        if (index >= 0) JumpToIndex(index, "TurnContent", offset: offset);
    }

    private void JumpToIndex(int index, string? targetName = null, bool toEnd = false, int? occurrence = null,
        double offset = 24, int? progressIndex = null)
    {
        if (_workspace is not { ActiveTurns.Count: > 0 } workspace) return;
        index = Math.Clamp(index, 0, workspace.ActiveTurns.Count - 1);
        _followTail = false;
        _viewportIndex = index;
        _jumpIndex = index;
        var revision = ++_jumpRevision;

        // Avalonia realizes a distant container before we can position a child inside it.
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _jumpRevision) return;
            if (TurnList.ContainerFromIndex(index) is null)
            {
                // A freshly swapped ItemsSource can still have a pending anchor from the old list.
                TurnList.UpdateLayout();
                TurnList.ScrollIntoView(index);
            }
            CompleteJump();
        }, DispatcherPriority.Loaded);

        void CompleteJump(int retry = 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (revision != _jumpRevision) return;
                var row = TurnList.ContainerFromIndex(index);
                if (row is null && retry < 2)
                {
                    if (index == 0) MessageScroll.ScrollToHome();
                    TurnList.ScrollIntoView(index);
                    CompleteJump(retry + 1);
                    return;
                }
                var target = progressIndex is { } note
                    ? row?.GetVisualDescendants().OfType<MarkdownBody>()
                        .FirstOrDefault(body => body.DataContext is TurnProgressViewModel progress && progress.Index == note)
                    : targetName is null ? row : row?.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(control => control.Name == targetName) ?? row;
                if (toEnd)
                {
                    _followTail = true;
                    MessageScroll.ScrollToEnd();
                }
                else if (target is not null)
                {
                    var location = target.TranslatePoint(default, MessageScroll);
                    if (occurrence is { } indexInMessage)
                    {
                        if ((target as MarkdownBody ?? target.GetVisualDescendants().OfType<MarkdownBody>().FirstOrDefault())
                            ?.FindOccurrence(indexInMessage) is { } match)
                            location = match.Text.TranslatePoint(match.Bounds.Position, MessageScroll) ?? location;
                        else if ((target as FindTextBlock ?? target.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault()) is { } text &&
                                 text.FindOffsets() is var offsets && indexInMessage < offsets.Length)
                        {
                            var matchBounds = text.BoundsForOffset(offsets[indexInMessage]);
                            if (target.GetVisualDescendants().OfType<UserMessageFold>().FirstOrDefault() is { IsCollapsed: true } fold &&
                                matchBounds.Bottom > fold.Bounds.Height)
                            {
                                workspace.ActiveTurns[index].IsUserMessageExpanded = true;
                                CompleteJump(retry + 1);
                                return;
                            }
                            location = text.TranslatePoint(matchBounds.Position, MessageScroll) ?? location;
                        }
                    }
                    if (location is { } point)
                        MessageScroll.Offset = new Vector(0, Math.Clamp(MessageScroll.Offset.Y + point.Y - offset, 0, MessageScroll.ScrollBarMaximum.Y));
                }

                _jumpIndex = null;
                UpdateScrollButton();
                SyncMinimap();
            }, DispatcherPriority.Loaded);
        }
    }
}
