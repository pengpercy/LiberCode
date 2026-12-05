using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using LiberCode.Controls;
using LiberCode.Helpers;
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
    private int _findNavigationRevision;
    private IDisposable? _findNavigationTimer;
    private int? _jumpIndex;
    private int _scrollRevision;
    private bool _scrollAnimating;
    private double? _inputScrollTarget;
    private readonly HashSet<Button> _copyingResponses = [];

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
        MessageScroll.AddHandler(PointerPressedEvent, InterruptScrollOnPress, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(PointerWheelChangedEvent, AnimateWheel, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(KeyDownEvent, AnimateScrollKeys, RoutingStrategies.Tunnel);
        Minimap.TurnSelected += SelectMinimapTurn;
        ThreadFindField.AddHandler(KeyDownEvent, HandleFindKeys, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelFindNavigation();
        CancelScroll();
        base.OnDetachedFromVisualTree(e);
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
            CancelFindNavigation();
            CancelScroll();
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
        if (sender is not MainWindowViewModel workspace || !ReferenceEquals(workspace, _workspace)) return;
        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) && _threadId != workspace.ActiveThread?.ThreadId)
            ResetThreadScroll(workspace);
        else if (args.PropertyName == nameof(MainWindowViewModel.ActiveThreadFindHit))
        {
            CancelFindNavigation();
            if (workspace.ActiveThreadFindHit is not { } hit) return;
            var index = FindDisplayedTurn(hit.TurnId);
            if (index >= 0)
                NavigateToFindHit(workspace, index, hit);
        }
    }

    private void CancelFindNavigation()
    {
        _findNavigationRevision++;
        _findNavigationTimer?.Dispose();
        _findNavigationTimer = null;
    }

    private void NavigateToFindHit(MainWindowViewModel workspace, int index, ThreadFindHit hit)
    {
        if (workspace.FindRevealedWorkTurn == hit.TurnId && hit.ProgressIndex is not null)
        {
            // Let the disclosed rows contribute to the scroll extent before aligning the match.
            var revision = _findNavigationRevision;
            var owner = workspace.ActiveThread?.ThreadId;
            _findNavigationTimer = DispatcherTimer.RunOnce(() =>
            {
                if (revision != _findNavigationRevision) return;
                _findNavigationTimer = null;
                if (ReferenceEquals(workspace, _workspace) && workspace.ActiveThread?.ThreadId == owner &&
                    workspace.ActiveThreadFindHit == hit && FindDisplayedTurn(hit.TurnId) is var current && current >= 0)
                    Navigate(current);
            }, TimeSpan.FromMilliseconds(220));
            return;
        }
        Navigate(index);

        void Navigate(int turnIndex) => JumpToIndex(turnIndex,
            hit.IsUser ? "SearchUserMessage" : workspace.ActiveTurns[turnIndex].IsLive ? "StreamingAssistantMessage" : "SearchAssistantMessage",
            occurrence: hit.AttachmentIndex is null ? hit.Occurrence : null,
            progressIndex: hit.ProgressIndex, attachmentIndex: hit.AttachmentIndex);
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
        CancelFindNavigation();
        CancelScroll();
        _threadId = workspace.ActiveThread?.ThreadId;
        _followTail = true;
        _viewportIndex = 0;
        _hasMeasuredTimeline = false;
        RebuildMinimap();
        MessageScroll.Offset = default;
        UpdateScrollButton();
        if (workspace.ActiveTurns.Count > 1)
            JumpToIndex(workspace.ActiveTurns.Count - 1, toEnd: true, animate: false);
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
        if (MessageScroll is null || ScrollLatest is null || args.Source != MessageScroll)
            return;

        if (!_hasMeasuredTimeline)
        {
            _hasMeasuredTimeline = MessageScroll.Viewport.Height > 0;
            _followTail = DistanceToBottom() <= BottomTolerance;
        }
        else if (!_scrollAnimating && _jumpIndex is null)
        {
            if (_followTail && (args.ExtentDelta.Y > 0 || args.ViewportDelta.Y < 0))
                AnimateScroll(() => MessageScroll.ScrollBarMaximum.Y, 165);
            else if (args.OffsetDelta.Y != 0)
                _followTail = DistanceToBottom() <= BottomTolerance;
        }

        UpdateScrollButton();
        if (_syncQueued) return;
        _syncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncQueued = false;
            if (_jumpIndex is null || _scrollAnimating) SyncMinimap();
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
        MinimapPrevious.IsEnabled = MinimapNavigationIndex > 0;
        MinimapNext.IsEnabled = MinimapNavigationIndex + 1 < _minimapRows.Length && DistanceToBottom() > BottomTolerance;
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
        if (sender is not Button { DataContext: ChatTurnViewModel { HasFinalReply: true } turn, Content: SymbolIcon icon } button)
            return;

        args.Handled = true;
        // Copy only the settled body, never its status, time, or adjacent work log.
        // The visible check on a previous copy also guards rapid repeated presses.
        if (icon.IconKey == "CheckIcon" || !_copyingResponses.Add(button)) return;
        var workspace = _workspace;
        var threadId = workspace?.ActiveThread?.ThreadId;
        var text = turn.AssistantMessage;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                if (StillCurrent()) workspace?.ReportResponseCopyResult(successful: false);
                return;
            }

            await clipboard.SetTextAsync(text);
            if (!StillCurrent() || !ReferenceEquals(button.DataContext, turn)) return;
            workspace?.ReportResponseCopyResult(successful: true);
            icon.IconKey = "CheckIcon";
            DispatcherTimer.RunOnce(() => icon.IconKey = "CopyMessageIcon", TimeSpan.FromSeconds(1.2));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or
            System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            Trace.TraceWarning("Unable to copy a chat response: {0}", exception.GetType().Name);
            if (StillCurrent()) workspace?.ReportResponseCopyResult(successful: false);
        }
        finally
        {
            _copyingResponses.Remove(button);
        }

        bool StillCurrent() => workspace is not null && ReferenceEquals(workspace, _workspace) &&
            workspace.ActiveThread?.ThreadId == threadId;
    }

    private bool _confirmingPromptFork;

    private async void ForkToEditPrompt(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn } || _confirmingPromptFork ||
            _workspace is not { } workspace || workspace.ActiveThread is not { } source ||
            !workspace.CanForkForPromptEdit(turn) || TopLevel.GetTopLevel(this) is not MainWindow window)
            return;

        args.Handled = true;
        _confirmingPromptFork = true;
        try
        {
            if (await PreviewDialog.ConfirmAsync(window,
                    "创建新会话并编辑这条消息？只复制此前的对话，不更改原会话或工作区，也不会自动发送。", "创建编辑分叉") &&
                ReferenceEquals(workspace, _workspace) && workspace.ForkForPromptEdit(turn, source.ThreadId) &&
                window.FindControl<Composer>("ChatComposer") is { } editor)
                Dispatcher.UIThread.Post(editor.FocusEditorAtEnd, DispatcherPriority.Input);
        }
        finally { _confirmingPromptFork = false; }
    }

    private void ForkResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn }) return;
        args.Handled = true;
        _workspace?.ForkFromResponse(turn);
    }

    private void ReplyToResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn }) return;
        args.Handled = true;
        if (_workspace?.BeginReply(turn) == true && TopLevel.GetTopLevel(this) is MainWindow window)
            window.FindControl<Composer>("ChatComposer")?.FocusEditor();
    }

    private void RefillPastPrompt(object? sender, RoutedEventArgs args)
    {
        if (sender is FindTextBlock { DataContext: ChatTurnViewModel turn } &&
            _workspace?.BeginEditingPastPrompt(turn) == true &&
            TopLevel.GetTopLevel(this) is MainWindow window && window.FindControl<Composer>("ChatComposer") is { } editor)
            Dispatcher.UIThread.Post(editor.FocusEditorAtEnd, DispatcherPriority.Input);
    }

    private void OpenSentReplySource(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn }) return;
        args.Handled = true;
        _workspace?.OpenReplySourceCommand.Execute(turn.ReplyTo);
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
        args.Handled = true;
        try
        {
            if (attachment.Preview is not null && attachment.TryOpenPreview(out var stream))
            {
                using (stream)
                using (var image = ComposerAttachment.DecodePreview(stream, 960))
                    await Composer.ShowAttachmentImageAsync(owner, attachment.Name, image);
                return;
            }
            if (attachment.ValidatedLocalPath is { } path &&
                await owner.StorageProvider.TryGetFileFromPathAsync(new Uri(path)) is { } file)
            {
                using (file)
                    if (await owner.Launcher.LaunchFileAsync(file)) return;
            }
            _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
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

    private int MinimapNavigationIndex => _jumpIndex is { } row ? MarkerAtOrBefore(row) : _currentMinimapIndex;

    private void PreviousMinimapTurn(object? sender, RoutedEventArgs args) => SelectMinimapTurn(MinimapNavigationIndex - 1);
    private void NextMinimapTurn(object? sender, RoutedEventArgs args) => SelectMinimapTurn(MinimapNavigationIndex + 1);

    private void ForwardMinimapWheel(object? sender, PointerWheelEventArgs args)
    {
        if (args.Delta.Y == 0 || args.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        AnimateWheel(sender, args);
        if (args.Handled) return;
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
        if (index >= 0) JumpToIndex(index, "TurnContent", offset: offset, animate: false);
    }

    private void InterruptScrollOnPress(object? sender, PointerPressedEventArgs args)
    {
        if (!_scrollAnimating && _jumpIndex is null) return;
        CancelScroll();
        _followTail = DistanceToBottom() <= BottomTolerance;
    }

    private void AnimateWheel(object? sender, PointerWheelEventArgs args)
    {
        if (args.Delta.Y == 0 || Math.Abs(args.Delta.X) > Math.Abs(args.Delta.Y) ||
            (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0 || HasNestedVerticalScroll(args.Source)) return;

        // Precise trackpads already send a stream of small movements with native inertia.
        if (args.Delta.Y != Math.Truncate(args.Delta.Y) || DesktopWindowChrome.PrefersReducedMotion())
        {
            CancelScroll();
            _followTail = false;
            return;
        }
        args.Handled = AnimateScrollInput(-args.Delta.Y * 50, 140);
    }

    private void AnimateScrollKeys(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || HasNestedVerticalScroll(args.Source)) return;
        var delta = args.Key switch
        {
            Key.PageUp => -MessageScroll.Viewport.Height,
            Key.PageDown => MessageScroll.Viewport.Height,
            Key.Up when args.Source == MessageScroll => -MessageScroll.SmallChange.Height,
            Key.Down when args.Source == MessageScroll => MessageScroll.SmallChange.Height,
            _ => 0
        };
        if (delta != 0) args.Handled = AnimateScrollInput(delta, 230);
    }

    private bool HasNestedVerticalScroll(object? source) => source is Visual visual &&
        visual.GetSelfAndVisualAncestors().TakeWhile(ancestor => ancestor != MessageScroll && ancestor != this)
            .OfType<ScrollViewer>().Any(scroll => scroll.ScrollBarMaximum.Y > 0);

    private bool AnimateScrollInput(double delta, double duration)
    {
        var target = Math.Clamp((_inputScrollTarget ?? MessageScroll.Offset.Y) + delta, 0, MessageScroll.ScrollBarMaximum.Y);
        if (target == MessageScroll.Offset.Y && !_scrollAnimating && _jumpIndex is null) return false;
        CancelScroll();
        _followTail = false;
        _inputScrollTarget = target;
        AnimateScroll(() => target, duration, () =>
        {
            _inputScrollTarget = null;
            _followTail = DistanceToBottom() <= BottomTolerance;
        });
        return true;
    }

    private void CancelScroll()
    {
        _scrollRevision++;
        _jumpRevision++;
        _scrollAnimating = false;
        _jumpIndex = null;
        _inputScrollTarget = null;
    }

    private void SetScrollOffset(double y) =>
        MessageScroll.Offset = new Vector(MessageScroll.Offset.X, Math.Clamp(y, 0, MessageScroll.ScrollBarMaximum.Y));

    private void AnimateScroll(Func<double> target, double duration, Action? complete = null)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || DesktopWindowChrome.PrefersReducedMotion())
        {
            SetScrollOffset(target());
            complete?.Invoke();
            return;
        }

        var revision = ++_scrollRevision;
        var previousFrame = Stopwatch.GetTimestamp();
        var elapsed = 0.0;
        var previousProgress = 0.0;
        _scrollAnimating = true;
        topLevel.RequestAnimationFrame(Advance);

        void Advance(TimeSpan _)
        {
            if (revision != _scrollRevision) return;
            var now = Stopwatch.GetTimestamp();
            // Measuring a new range can take longer than a frame. Keep that delay from skipping the motion.
            elapsed += Math.Min(Stopwatch.GetElapsedTime(previousFrame, now).TotalMilliseconds, 32);
            previousFrame = now;
            var time = Math.Min(1, elapsed / duration);
            var progress = 1 - Math.Pow(1 - time, 3);
            // Blend from the current offset so new measurements can move a virtualized destination mid-flight.
            var offset = MessageScroll.Offset.Y;
            SetScrollOffset(offset + (target() - offset) * ((progress - previousProgress) / (1 - previousProgress)));
            previousProgress = progress;
            if (progress < 1)
                topLevel.RequestAnimationFrame(Advance);
            else
            {
                _scrollAnimating = false;
                complete?.Invoke();
            }
        }
    }

    private void JumpToIndex(int index, string? targetName = null, bool toEnd = false, int? occurrence = null,
        double offset = 24, int? progressIndex = null, bool animate = true, int? attachmentIndex = null)
    {
        if (_workspace is not { ActiveTurns.Count: > 0 } workspace) return;
        index = Math.Clamp(index, 0, workspace.ActiveTurns.Count - 1);
        CancelScroll();
        _followTail = false;
        _jumpIndex = index;
        var revision = _jumpRevision;

        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _jumpRevision) return;
            if (animate && MessageScroll.Viewport.Height > 0 && !DesktopWindowChrome.PrefersReducedMotion())
            {
                var distance = Math.Abs(Destination() - MessageScroll.Offset.Y);
                var duration = Math.Clamp(220 + 40 * distance / MessageScroll.Viewport.Height, 220, 540);
                AnimateScroll(Destination, duration, () => CompleteJump());
            }
            else
                CompleteJump();
        }, DispatcherPriority.Loaded);

        double Destination() => toEnd ? MessageScroll.ScrollBarMaximum.Y
            : RealizedOffset(out _) ?? EstimateRowOffset(index, offset, workspace.ActiveTurns.Count);

        double? RealizedOffset(out bool unfolding)
        {
            unfolding = false;
            var row = TurnList.ContainerFromIndex(index);
            var target = attachmentIndex is { } card && card < workspace.ActiveTurns[index].MessageAttachments.Count
                ? row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Classes.Contains("sentAttachment") && ReferenceEquals(button.DataContext, workspace.ActiveTurns[index].MessageAttachments[card]))
                : progressIndex is { } note
                ? row?.GetVisualDescendants().OfType<MarkdownBody>()
                    .FirstOrDefault(body => body.DataContext is TurnProgressViewModel progress && progress.Index == note)
                : targetName is null ? row : row?.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(control => control.Name == targetName) ?? row;
            if (target is null) return null;

            var location = target.TranslatePoint(default, MessageScroll);
            if (occurrence is { } indexInMessage)
            {
                if ((target as MarkdownBody ?? target.GetVisualDescendants().OfType<MarkdownBody>().FirstOrDefault())
                    ?.FindOccurrence(indexInMessage) is { } match)
                    location = match.Text.TranslatePoint(match.Bounds.Position, MessageScroll) ?? location;
                else if ((target as FindTextBlock ?? target.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault()) is { } text &&
                         text.FindSpans() is var spans && indexInMessage < spans.Length)
                {
                    var matchBounds = text.BoundsForOffset(spans[indexInMessage].Offset);
                    if (target.GetVisualDescendants().OfType<UserMessageFold>().FirstOrDefault() is { IsCollapsed: true } fold &&
                        matchBounds.Bottom > fold.Bounds.Height)
                    {
                        workspace.ActiveTurns[index].IsUserMessageExpanded = true;
                        unfolding = true;
                    }
                    location = text.TranslatePoint(matchBounds.Position, MessageScroll) ?? location;
                }
            }
            return location is { } point ? MessageScroll.Offset.Y + point.Y - offset : null;
        }

        void CompleteJump(int retry = 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (revision != _jumpRevision || index >= workspace.ActiveTurns.Count) return;
                if (TurnList.ContainerFromIndex(index) is null && retry < 2)
                {
                    // Realize the target if the virtualized extent shifted out from under the animation.
                    TurnList.UpdateLayout();
                    TurnList.ScrollIntoView(index);
                    CompleteJump(retry + 1);
                    return;
                }
                if (toEnd)
                {
                    _followTail = true;
                    MessageScroll.ScrollToEnd();
                }
                else
                {
                    var destination = RealizedOffset(out var unfolding);
                    if (unfolding && retry < 3)
                    {
                        CompleteJump(retry + 1);
                        return;
                    }
                    if (destination is { } y) SetScrollOffset(y);
                }

                _jumpIndex = null;
                UpdateScrollButton();
                SyncMinimap();
            }, DispatcherPriority.Loaded);
        }
    }

    private double EstimateRowOffset(int index, double inset, int count)
    {
        // The panel estimates the size of unmeasured rows. Anchor its estimate to a nearby measured row
        // and recompute after each layout as the viewport approaches the destination.
        var extent = MessageScroll.Extent.Height;
        if (TurnList.ItemsPanelRoot is VirtualizingStackPanel panel &&
            panel.FirstRealizedIndex is >= 0 and var first && panel.LastRealizedIndex is >= 0 and var last)
        {
            var goingUp = index < first;
            var anchorIndex = goingUp ? first : last;
            if (TurnList.ContainerFromIndex(anchorIndex) is { } anchor && anchor.TranslatePoint(default, MessageScroll) is { } location)
            {
                var anchorY = MessageScroll.Offset.Y + location.Y;
                if (goingUp) return anchorY * index / first - inset;
                return anchorY + (extent - anchorY) * (index - last) / Math.Max(1, count - last) - inset;
            }
        }
        return extent * index / Math.Max(1, count) - inset;
    }
}
