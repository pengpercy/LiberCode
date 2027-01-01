using LiberCode.Core.Preview;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using LiberCode.Controls;
using LiberCode.Helpers;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline : UserControl
{
    // The count binding rechecks a mounted row on local additions/removals.
    // Always resolve the exact identity again on click, never a sender title.
    public static IMultiValueConverter CanOpenSender { get; } = new SenderAvailability();

    private sealed class SenderAvailability : IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            values is [true, ChatTurnRecord { Execution.SenderThreadId: { } id }, IReadOnlyList<ThreadRecord> threads, int] &&
            threads.Any(thread => thread.ThreadId == id);
    }

    private void OpenMessageSender(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ChatTurnViewModel { IsUserMessageDisclosureOpen: true } turn } &&
            turn.Record.Execution?.SenderThreadId is { } threadId && _workspace?.ActiveTurns.Contains(turn) == true)
            _workspace.OpenMessageSender(threadId);
    }

    private const double BottomTolerance = 14;
    private MainWindowViewModel? _workspace;
    private string? _threadId;
    private readonly TimelineFollowPolicy _follow = new();
    private bool _hasMeasuredTimeline;
    private bool _attachedView;
    private string? _openingThreadId;
    private int _conversationPresentation;
    private readonly Transitions _conversationFade = [new DoubleTransition
    {
        Property = OpacityProperty,
        Duration = TimeSpan.FromMilliseconds(110)
    }];
    private string? _observedLiveTail;
    private ChatTurnViewModel? _anchoredTurn;
    private Border? _anchorSpacer;
    private TimelineViewportPosition? _lastStablePosition;
    private sealed record WidthReadingAnchor(long Visit, long Navigation, int ScrollRevision, string RowKey,
        ChatTurnViewModel Turn, double Width, double Height, double Fraction);
    private WidthReadingAnchor? _widthReadingSample;
    private WidthReadingAnchor? _pendingWidthReading;
    private bool _repairingFreePosition;
    private long _lastUserNavigation;
    private double? _passiveOffset;
    private int _viewportIndex;
    private int _currentMinimapIndex = -1;
    private int[] _minimapRows = [];
    private long _rebuildMinimapVisit = -1;
    private long _syncVisit = -1;
    private (long Visit, object Identity, bool AtTop)? _earlierPrefetchRequest;
    private (long Visit, object Identity)? _newerPrefetchRequest;
    private int _jumpRevision;
    private int _findNavigationRevision;
    private IDisposable? _findNavigationTimer;
    private ProviderTurnPlanView? _findRevealedPlan;
    private (string TurnId, string? PlanItemId)? _findRevealedPlanKey;
    private int? _jumpIndex;
    private bool _jumpIsThreadFind;
    private int _scrollRevision;
    private bool _scrollAnimating;
    private double? _inputScrollTarget;
    private sealed record WorkDisclosureAnchor(long Visit, string RowKey, double HeaderYWithinList, double InitialOffset,
        string? HeaderName, string? PlanItemId, TurnActivityGroupViewModel? Group)
    {
        public double RepairedOffset { get; set; } = InitialOffset;
        public bool RestoreRequested { get; set; }
        public long CapturedAt { get; } = Stopwatch.GetTimestamp();
        public double CapturedViewportY { get; init; }
        public double CapturedHeight { get; init; }
        public bool PlanArranged { get; set; }
        public bool PlanAligned { get; set; }
        public int AlignedSamples { get; set; }
    }
    private WorkDisclosureAnchor? _workDisclosureAnchor;
    private IDisposable? _workDisclosureEnd;
    internal Func<Action, TimeSpan, IDisposable> ScheduleWorkDisclosureAnchor { get; set; } =
        static (action, delay) => DispatcherTimer.RunOnce(action, delay);
    private bool _repairingWorkDisclosure;
    private const int MaxPassiveOffsetsPerFrame = 3;
    private int _passiveOffsetsInFrame;
    private bool _passiveOffsetResetPosted;
    private WorkDisclosureAnchor? _pendingWorkDisclosureOffset;
    internal Action<Action> SchedulePassiveOffsetBudgetReset { get; set; } =
        static reset => Dispatcher.UIThread.Post(reset, DispatcherPriority.Background);
    private readonly HashSet<Button> _copyingResponses = [];
    private readonly HashSet<(string RowKey, string PlanItemId)> _manuallyExpandedPlans = [];

    private void TurnsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        ObserveAssistantProgressTail();
        var visit = _follow.Visit;
        if (!OwnsViewport(visit) || _rebuildMinimapVisit == visit) return;
        _rebuildMinimapVisit = visit;
        Dispatcher.UIThread.Post(() =>
        {
            if (_rebuildMinimapVisit == visit) _rebuildMinimapVisit = -1;
            if (!OwnsViewport(visit)) return;
            RefreshInterruptedWorkFolds();
            RebuildMinimap();
            ObserveNewLiveTurn();
            UpdateScrollButton();
            if (_jumpIndex is null) SyncMinimap();
        }, DispatcherPriority.Render);
    }

    private void ObserveNewLiveTurn()
    {
        var tail = _workspace?.ActiveTurns.LastOrDefault();
        if (_queuedTimelineAnchor is { } pending && !ReferenceEquals(tail, pending.Turn))
            ClearQueuedTimelineAnchor();
        if (tail is not { IsLive: true, HasMinimapPrompt: true }) return;
        var key = RowKey(tail);
        if (key == _observedLiveTail) return;
        _observedLiveTail = key;
        if (tail.LocalQueuedTimelineRunStarted is { } started && OwnsLocalQueuedTimeline())
        {
            if (!started)
            {
                ObservePendingQueuedTimelineTail(tail);
                return;
            }
            // Preparation can finish before the collection's first frame.
            // The newly appended live row may take the normal anchor then.
            if (_workspace?.IsThreadFindOpen == true) return;
        }
        TryAnchorLiveTail(tail, key);
    }

    private void TryAnchorLiveTail(ChatTurnViewModel tail, string key)
    {
        if (_jumpIndex is not null || tail.VisibleActivities.Count > 0) return;
        // A direct local follow-up with a proven prior started root keeps
        // normal end-following, without framing its prompt at the top.
        // Queued starts and uncertain/first/forked routes retain their
        // existing anchor policy, as does explicit free-scroll navigation.
        if (_workspace is { IsThreadFindOpen: false } workspace && OwnsViewport(_follow.Visit) &&
            ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), tail) &&
            workspace.OwnsLocalDirectFollowUpTimeline(tail)) return;
        var index = FindRowKey(key);
        if (index < 0 || !_follow.TryAnchor(key)) return;

        _anchoredTurn = tail;
        tail.PropertyChanged += AnchoredTurnChanged;
        SetAnchorSpacer(Math.Max(0, MessageScroll.Viewport.Height));
        JumpToIndex(index, "SearchUserMessage", preserveFollowMode: true, animatedAnchor: true);
    }

    private void AnchoredTurnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, _anchoredTurn) || _anchoredTurn is not { } turn ||
            args.PropertyName is not (nameof(ChatTurnViewModel.IsLive) or nameof(ChatTurnViewModel.PresentedWorkRows))) return;
        if (turn.IsLive && turn.VisibleActivities.Count == 0) return;
        var followEnd = turn.IsLive || IsAtLogicalEnd();
        if (!_follow.ReleaseAnchor(RowKey(turn), followEnd)) return;
        ResetAnchor();
        if (followEnd && _workspace is { ActiveTurns.Count: > 0 } workspace)
            JumpToIndex(workspace.ActiveTurns.Count - 1, toEnd: true, animate: false);
    }

    private void ResetAnchor()
    {
        ClearQueuedTimelineAnchor();
        if (_anchoredTurn is not null) _anchoredTurn.PropertyChanged -= AnchoredTurnChanged;
        _anchoredTurn = null;
        SetAnchorSpacer(0);
    }

    private void SetAnchorSpacer(double height)
    {
        if (_anchorSpacer is not null) _anchorSpacer.Height = height;
    }

    private bool OwnsViewport(long visit) => _attachedView && _openingThreadId is null && _workspace is not null &&
        _follow.Owns(visit, _workspace.ActiveThread?.ThreadId);

    internal long? LiveMarkdownDisclosureVisit(ChatTurnViewModel turn)
    {
        var visit = _follow.Visit;
        return OwnsViewport(visit) && _workspace!.ActiveTurns.Any(candidate => ReferenceEquals(candidate, turn))
            ? visit : null;
    }

    private static string RowKey(ChatTurnViewModel turn) =>
        turn.Record.Execution?.ApplicationRunId ?? turn.Record.TurnId;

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
        MinimapArea.IsVisible = _openingThreadId is null && _minimapRows.Length >= 2 && Bounds.Height >= 80;
        if (!MinimapArea.IsVisible) return;
        var height = MessageScroll.Bounds.Height > 0 ? MessageScroll.Bounds.Height : Bounds.Height;
        var railHeight = Math.Min((_minimapRows.Length - 1) * TimelineMinimapRail.ItemSpacing, Math.Max(64, height - 236));
        Minimap.Height = railHeight + 2;
    }

    private void OpenHistoricalAgent(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: HistoricalAgentCard card })
            _workspace?.OpenAgentRun(card.Row, inMainPane: false);
    }

    public MessagesTimeline()
    {
        InitializeComponent();
        if (TurnList.Parent is Grid lane)
        {
            _anchorSpacer = new Border { Height = 0, IsHitTestVisible = false };
            Grid.SetRow(_anchorSpacer, lane.RowDefinitions.Count);
            lane.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            lane.Children.Add(_anchorSpacer);
        }
        DataContextChanged += (_, _) => SetWorkspace(DataContext as MainWindowViewModel);
        SizeChanged += (_, _) => UpdateMinimapHeight();
        MessageScroll.SizeChanged += (_, _) => UpdateMinimapHeight();
        MessageScroll.LayoutUpdated += (_, _) => KeepWorkDisclosureHeader();
        MessageScroll.AddHandler(PointerPressedEvent, FindTextBlock.DismissSelectionOnBackgroundPress, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(PointerPressedEvent, InterruptScrollOnPress, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(PointerPressedEvent, FocusTimelineForQuestionTyping, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(PointerWheelChangedEvent, AnimateWheel, RoutingStrategies.Tunnel);
        MessageScroll.AddHandler(KeyDownEvent, AnimateScrollKeys, RoutingStrategies.Tunnel);
        Minimap.TurnSelected += SelectMinimapTurn;
        ThreadFindField.AddHandler(KeyDownEvent, HandleFindKeys, RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachedView = true;
        ObserveCitationFocusWindow(TopLevel.GetTopLevel(this) as Window);
        if (_workspace is { } workspace) ResetThreadScroll(workspace);
        ObserveAssistantProgressTail();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attachedView = false;
        ClearInterruptedWorkFolds();
        ObserveCitationFocusWindow(null);
        ObserveAssistantProgressTail();
        CancelOwnedAttachmentPreview();
        CancelConversationOpening();
        _follow.Open(null);
        ClearFindPlanReveal();
        CancelFindNavigation();
        CancelScroll();
        ResetAnchor();
        base.OnDetachedFromVisualTree(e);
    }

    private void SetWorkspace(MainWindowViewModel? workspace)
    {
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= WorkspaceChanged;
            _workspace.SidebarConversationOpening -= BeginConversationOpening;
            _workspace.ActiveTurns.CollectionChanged -= TurnsChanged;
            _workspace.ThreadFindFocusRequested -= FocusFind;
            _workspace.AssistantMessageRequested -= ScrollToResponse;
            _workspace.ActivityReplySourceRequested -= ScrollToActivityReply;
            _workspace.ThreadFindViewportIndex = null;
            _workspace.ThreadFindViewportOccurrence = null;
        }
        if (!ReferenceEquals(_workspace, workspace))
        {
            ResetAssistantProgressAnnouncements();
            ClearInterruptedWorkFolds();
            CancelOwnedAttachmentPreview();
            CancelConversationOpening();
            ClearFindPlanReveal();
            _follow.Clear();
        }
        _workspace = workspace;
        if (workspace is null)
        {
            CancelFindNavigation();
            CancelScroll();
            ResetAnchor();
            RebuildMinimap();
        }
        if (workspace is not null)
        {
            workspace.PropertyChanged += WorkspaceChanged;
            workspace.SidebarConversationOpening += BeginConversationOpening;
            workspace.ActiveTurns.CollectionChanged += TurnsChanged;
            workspace.ThreadFindFocusRequested += FocusFind;
            workspace.AssistantMessageRequested += ScrollToResponse;
            workspace.ActivityReplySourceRequested += ScrollToActivityReply;
            workspace.ThreadFindViewportIndex = () => _viewportIndex;
            workspace.ThreadFindViewportOccurrence = FindMountedViewportOccurrence;
            ResetThreadScroll(workspace);
        }
        ObserveAssistantProgressTail();
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainWindowViewModel workspace || !ReferenceEquals(workspace, _workspace)) return;
        if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit))
        {
            ObserveAssistantProgressTail();
            RefreshInterruptedWorkFolds();
        }
        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) &&
            (_openingThreadId is not null || _threadId != workspace.ActiveThread?.ThreadId))
        {
            if (_openingThreadId is { } opening && opening == workspace.ActiveThread?.ThreadId) return;
            CancelConversationOpening();
            ResetThreadScroll(workspace);
        }
        else if (args.PropertyName == nameof(MainWindowViewModel.IsThreadFindOpen))
        {
            if (workspace.IsThreadFindOpen)
            {
                PresentOpeningConversation();
                // Opening Find means reading history, not following new output.
                // Do not interrupt a thread's pending initial restoration.
                if (_jumpIndex is null && _follow.Mode != TimelineFollowMode.FreeScrolling)
                    ReleaseForNavigation();
            }
            else
            {
                ClearFindPlanReveal();
                CancelFindNavigation();
                if (_jumpIsThreadFind) CancelScroll();
            }
        }
        else if (args.PropertyName == nameof(MainWindowViewModel.ActiveThreadFindHit))
        {
            CancelFindNavigation();
            if (_jumpIsThreadFind) CancelScroll();
            var hit = workspace.ActiveThreadFindHit;
            if (hit?.PlanActivityIndex is null || hit.IsPlanTitle || _findRevealedPlanKey != (hit.TurnId, hit.PlanItemId))
                ClearFindPlanReveal();
            if (hit is null || workspace.ReanchoringThreadFindInPlace) return;
            var index = FindDisplayedTurn(hit.TurnId);
            if (index >= 0)
                NavigateToFindHit(workspace, index, hit);
        }
    }

    private void ClearFindPlanReveal()
    {
        _findRevealedPlan?.ClearFindReveal();
        _findRevealedPlan = null;
        _findRevealedPlanKey = null;
    }

    private void BeginConversationOpening(string threadId)
    {
        if (!_attachedView || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } root) return;

        CancelOwnedAttachmentPreview();
        ClearQueuedTimelineAnchor();
        _openingThreadId = threadId;
        _workspace?.DeferTimelineHistoryForOpening(threadId);
        var presentation = ++_conversationPresentation;
        MessageScroll.Transitions = null;
        MessageScroll.Opacity = 0;
        MessageScroll.IsHitTestVisible = false;
        // Seed a tall hidden extent while the skeleton is shown so MessageScroll's
        // offset can start past the end of any target thread, letting VirtualizingStackPanel
        // land directly on the latest turn without realizing intermediate rows first.
        var remembered = _follow.Peek(threadId);
        var openingAtEnd = remembered is null || remembered.AtEnd;
        ConversationOpeningExtent.Height = openingAtEnd
            ? Math.Max(50_000, TurnList.IsVisible ? TurnList.Bounds.Height : ConversationOpeningExtent.Height)
            : 0;
        TurnList.IsVisible = false;
        ConversationOpening.Classes.Set("skeletonPulse", !DesktopWindowChrome.PrefersReducedMotion());
        ConversationOpening.IsVisible = true;
        ScrollLatest.IsVisible = false;
        UpdateMinimapHeight();

        // Give the new selection and skeleton a frame before committing and measuring the transcript.
        root.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() =>
            {
                if (presentation == _conversationPresentation) PresentOpeningConversation();
            }, DispatcherPriority.Background));
    }

    private void PresentOpeningConversation()
    {
        if (_openingThreadId is not { } threadId || _workspace is not { } workspace ||
            workspace.ActiveThread?.ThreadId != threadId) return;

        _openingThreadId = null;
        var presentation = ++_conversationPresentation;
        workspace.CommitDeferredTimelineHistory();
        var remembered = _follow.Peek(threadId);
        if (remembered is null || remembered.AtEnd)
            ApplyPassiveOffset(MessageScroll.ScrollBarMaximum.Y);
        ConversationOpeningExtent.Height = 0;
        TurnList.IsVisible = true;
        ResetThreadScroll(workspace);
        Dispatcher.UIThread.Post(() =>
        {
            if (presentation != _conversationPresentation) return;
            ConversationOpening.Classes.Set("skeletonPulse", false);
            ConversationOpening.IsVisible = false;
            MessageScroll.IsHitTestVisible = true;
            if (!DesktopWindowChrome.PrefersReducedMotion())
            {
                MessageScroll.Opacity = 0.7;
                MessageScroll.Transitions = _conversationFade;
            }
            MessageScroll.Opacity = 1;
        }, DispatcherPriority.Loaded);
    }

    private void CancelConversationOpening()
    {
        _workspace?.CommitDeferredTimelineHistory();
        if (!ConversationOpening.IsVisible) return;
        _openingThreadId = null;
        _conversationPresentation++;
        ConversationOpeningExtent.Height = 0;
        TurnList.IsVisible = true;
        ConversationOpening.Classes.Set("skeletonPulse", false);
        ConversationOpening.IsVisible = false;
        MessageScroll.IsHitTestVisible = true;
        MessageScroll.Opacity = 1;
    }

    private void CancelFindNavigation()
    {
        _findNavigationRevision++;
        _findNavigationTimer?.Dispose();
        _findNavigationTimer = null;
    }

    private async void OpenScheduledPromptTask(object? sender, RoutedEventArgs args)
    {
        if ((sender as Control)?.DataContext is ChatTurnViewModel turn && _workspace is { } owner)
            await owner.OpenScheduledPromptTaskAsync(turn);
    }

    private void NavigateToFindHit(MainWindowViewModel workspace, int index, ThreadFindHit hit)
    {
        if (hit.IsUser && index >= 0 && index < workspace.ActiveTurns.Count &&
            workspace.ActiveTurns[index] is { HasScheduledPrompt: true } scheduled &&
            scheduled.Record.TurnId == hit.TurnId)
            scheduled.IsScheduledPromptExpanded = true;
        if (workspace.FindRevealedWorkTurn == hit.TurnId && (hit.ProgressIndex is not null || hit.PlanActivityIndex is not null))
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
            progressIndex: hit.ProgressIndex, attachmentIndex: hit.AttachmentIndex,
            planActivityIndex: hit.PlanActivityIndex, planItemId: hit.PlanItemId, nativeSteerIndex: hit.NativeSteerIndex,
            threadFind: true, planTitle: hit.IsPlanTitle);
    }

    internal bool OwnsQuestionTypingFocus => MessageScroll.IsFocused && !IsFindFocused && !IsFindComposing;

    private void FocusTimelineForQuestionTyping(object? sender, PointerPressedEventArgs args)
    {
        if (_workspace is not { ProviderQuestion: not null, IsThreadFindOpen: false, IsOverlayOpen: false } ||
            args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.GetCurrentPoint(MessageScroll).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            args.Source is not Visual source ||
            source.GetSelfAndVisualAncestors().TakeWhile(ancestor => ancestor != MessageScroll).Any(ancestor =>
                ancestor is Button or TextBox or SelectableTextBlock or ScrollBar or MenuItem or ToggleSwitch))
            return;
        MessageScroll.Focus(NavigationMethod.Pointer);
    }

    internal bool IsFindFocused => ThreadFindField.IsFocused;
    internal bool IsFindComposing => ThreadFindField.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    private void FocusFind()
    {
        var visit = _follow.Visit;
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsViewport(visit) || _workspace?.IsThreadFindOpen != true) return;
            ThreadFindField.Focus();
            ThreadFindField.SelectAll();
        }, DispatcherPriority.Loaded);
    }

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
        CancelOwnedAttachmentPreview();
        ClearFindPlanReveal();
        CancelFindNavigation();
        CancelScroll();
        var nextThreadId = workspace.ActiveThread?.ThreadId;
        if (_threadId != nextThreadId) _manuallyExpandedPlans.Clear();
        _threadId = nextThreadId;
        var position = _follow.Open(_threadId);
        if (_attachedView)
        {
            var footnoteVisit = _follow.Visit;
            Dispatcher.UIThread.Post(() =>
            {
                if (!OwnsViewport(footnoteVisit)) return;
                // Only currently realized bodies can acquire this new visit.
                // Any prior render remains retired; it cannot rebind on click.
                foreach (var body in TurnList.GetVisualDescendants().OfType<MarkdownBody>())
                {
                    body.RefreshSettledFootnoteOwner();
                    body.RefreshSettledPlainPreProjection();
                }
            }, DispatcherPriority.Loaded);
        }
        RefreshInterruptedWorkFolds();
        ResetAnchor();
        _viewportIndex = 0;
        _hasMeasuredTimeline = false;
        _lastStablePosition = null;
        ClearWidthReading();
        _lastUserNavigation = 0;
        Minimap.ResetInteraction();
        var tail = workspace.ActiveTurns.LastOrDefault();
        _observedLiveTail = tail is { IsLive: true } ? RowKey(tail) : null;
        if (tail is { IsLive: true, HasMinimapPrompt: true, LocalQueuedTimelineRunStarted: false })
            ObservePendingQueuedTimelineTail(tail);
        RebuildMinimap();
        UpdateScrollButton();
        if (!_attachedView || workspace.ActiveTurns.Count == 0)
        {
            MessageScroll.Offset = default;
            return;
        }
        if (position is null || position.AtEnd)
        {
            if (workspace.HasNewerHistory) workspace.RestoreLatestHistory();
            // Preserve the existing offset through the collection reset. Follow
            // the end of the new extent without first realizing a keyed jump.
            var visit = _follow.Visit;
            var revision = _scrollRevision;
            ApplyPassiveOffset(MessageScroll.ScrollBarMaximum.Y);
            Dispatcher.UIThread.Post(() =>
            {
                if (!OwnsViewport(visit) || _scrollRevision != revision || _follow.Mode != TimelineFollowMode.FollowingEnd)
                    return;
                ApplyPassiveOffset(MessageScroll.ScrollBarMaximum.Y);
                UpdateScrollButton();
                SyncMinimap();
            }, DispatcherPriority.Loaded);
            return;
        }

        MessageScroll.Offset = default;
        var index = FindRowKey(position.RowKey);
        if (index < 0 && workspace.LoadEarlierHistory(position.TurnId) > 0)
            index = FindRowKey(position.RowKey);
        if (index >= 0) JumpToIndex(index, offset: position.RowY, animate: false);
        else
        {
            var visit = _follow.Visit;
            var scrollRevision = _scrollRevision;
            Dispatcher.UIThread.Post(() =>
            {
                if (OwnsViewport(visit) && _scrollRevision == scrollRevision && _follow.Mode == TimelineFollowMode.FreeScrolling)
                    ApplyPassiveOffset(position.ScrollOffset);
            }, DispatcherPriority.Loaded);
        }
    }

    private int FindRowKey(string rowKey)
    {
        if (_workspace is not { } workspace) return -1;
        for (var i = 0; i < workspace.ActiveTurns.Count; i++)
            if (string.Equals(RowKey(workspace.ActiveTurns[i]), rowKey, StringComparison.Ordinal)) return i;
        return -1;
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
        var visit = _follow.Visit;
        if (MessageScroll is null || ScrollLatest is null || args.Source != MessageScroll || !OwnsViewport(visit)) return;

        var layoutChanged = args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0 || args.ViewportDelta.X != 0;
        var offsetChanged = args.OffsetDelta.Y != 0;
        if (offsetChanged) Minimap.DismissPointerTooltipOnScroll();
        var passive = _passiveOffset is { } expected && Math.Abs(expected - MessageScroll.Offset.Y) <= 1;
        if (offsetChanged) _passiveOffset = null;
        var hadMeasuredTimeline = _hasMeasuredTimeline;
        if (!hadMeasuredTimeline) _hasMeasuredTimeline = MessageScroll.Viewport.Height > 0;
        if (_workDisclosureAnchor is not null)
        {
            // Reflow and virtualization can alter offset independently of a
            // wheel gesture. The manual click owns the viewport briefly.
            if (layoutChanged || !passive && offsetChanged) KeepWorkDisclosureHeader();
        }
        else if (!_scrollAnimating && _jumpIndex is null)
        {
            // A virtualization pass can acknowledge our last offset and change
            // the measured end in the same notification. Follow the new layout
            // before treating the notification as a passive offset echo.
            if (hadMeasuredTimeline && !passive && layoutChanged && TryQueueWidthReadingRepair())
            {
                // Width-induced reflow may publish a fresh offset with a fresh extent.
                // The owned reading row, not history prefetch, owns this passive change.
            }
            else if (hadMeasuredTimeline && !passive && args.OffsetDelta.Y < 0 &&
                _lastStablePosition is not null && _follow.Mode != TimelineFollowMode.AnchoringNewTurn &&
                _workspace is { HasEarlierHistory: true, HasNewerHistory: false } && NearEarlierHistoryBoundary())
            {
                // Native virtualization reports an offset and new realized extent
                // together. A measured upward departure inside the prefetch zone
                // still belongs to this viewport, rather than to live-tail repair.
                ApplyUserOffset();
                QueueEarlierHistoryPrefetch();
            }
            // Raw offsets only count as navigation when not mixed with passive reflow.
            // The animated wheel and paging keys queue on their owned completion.
            else if (hadMeasuredTimeline && !passive && !layoutChanged && args.OffsetDelta.Y > 0 &&
                _lastStablePosition is not null && _follow.Mode != TimelineFollowMode.AnchoringNewTurn &&
                _workspace is { HasNewerHistory: true } && NearNewerHistoryBoundary())
            {
                ApplyUserOffset();
                QueueNewerHistoryPrefetch();
            }
            else if (_follow.Mode == TimelineFollowMode.FollowingEnd && layoutChanged &&
                _workspace?.HasRetainedTimelineReplyHistory != true && _workspace?.HasNewerHistory != true)
                ApplyPassiveOffset(MessageScroll.ScrollBarMaximum.Y);
            else if (hadMeasuredTimeline && !passive && offsetChanged && !layoutChanged && _follow.Mode != TimelineFollowMode.AnchoringNewTurn)
            {
                ApplyUserOffset();
                if (args.OffsetDelta.Y > 0) _earlierPrefetchRequest = null;
                else _newerPrefetchRequest = null;
            }
            else if (!passive && layoutChanged && _follow.Mode == TimelineFollowMode.FreeScrolling)
                RestoreFreeViewportAnchor();
        }

        UpdateScrollButton();
        if (_syncVisit == visit) return;
        _syncVisit = visit;
        Dispatcher.UIThread.Post(() =>
        {
            if (_syncVisit == visit) _syncVisit = -1;
            if (OwnsViewport(visit) && (_jumpIndex is null || _scrollAnimating)) SyncMinimap();
        }, DispatcherPriority.Render);
    }

    private bool IsAtLogicalEnd() => _workspace?.HasRetainedTimelineReplyHistory != true &&
        _workspace?.HasNewerHistory != true && DistanceToBottom() <= BottomTolerance;

    private void ApplyUserOffset()
    {
        ClearWidthReading();
        _follow.UserOffsetChanged(IsAtLogicalEnd());
        ResetAnchor();
        _lastUserNavigation = Stopwatch.GetTimestamp();
    }

    private void ApplyPassiveOffset(double target, WorkDisclosureAnchor? disclosure = null)
    {
        if (!double.IsFinite(target)) return;
        var max = MessageScroll.ScrollBarMaximum.Y;
        var y = Math.Clamp(target, 0, double.IsFinite(max) && max > 0 ? max : 0);
        if (Math.Abs(y - MessageScroll.Offset.Y) <= 0.5) return;
        // VirtualizingStackPanel can oscillate between realized and estimated
        // heights across a viewport boundary. Bound synchronous scroll repairs
        // within one render cycle so LayoutUpdated cannot trigger Avalonia's
        // infinite-layout-loop crash.
        if (_passiveOffsetsInFrame >= MaxPassiveOffsetsPerFrame)
        {
            if (disclosure is not null) _pendingWorkDisclosureOffset = disclosure;
            return;
        }
        _passiveOffsetsInFrame++;
        if (!_passiveOffsetResetPosted)
        {
            _passiveOffsetResetPosted = true;
            SchedulePassiveOffsetBudgetReset(() =>
            {
                _passiveOffsetsInFrame = 0;
                _passiveOffsetResetPosted = false;
                var pending = _pendingWorkDisclosureOffset;
                _pendingWorkDisclosureOffset = null;
                if (pending is not null && ReferenceEquals(pending, _workDisclosureAnchor) && OwnsViewport(pending.Visit))
                    KeepWorkDisclosureHeader();
            });
        }
        _passiveOffset = y;
        SetScrollOffset(y);
    }

    private void RestoreFreeViewportAnchor()
    {
        if (_repairingFreePosition || _lastStablePosition is not { AtEnd: false } remembered ||
            _lastUserNavigation != 0 && Stopwatch.GetElapsedTime(_lastUserNavigation) < TimeSpan.FromMilliseconds(240))
            return;
        var index = FindRowKey(remembered.RowKey);
        if (index < 0 || TurnList.ContainerFromIndex(index) is not { } row ||
            row.TranslatePoint(default, MessageScroll) is not { } point) return;
        _repairingFreePosition = true;
        try { ApplyPassiveOffset(MessageScroll.Offset.Y + point.Y - remembered.RowY); }
        finally { _repairingFreePosition = false; }
    }

    private void ClearWidthReading()
    {
        _widthReadingSample = null;
        _pendingWidthReading = null;
    }

    private bool OwnsWidthReading(WidthReadingAnchor anchor) =>
        OwnsViewport(anchor.Visit) && _follow.Mode == TimelineFollowMode.FreeScrolling &&
        _lastUserNavigation == anchor.Navigation && _scrollRevision == anchor.ScrollRevision &&
        !_scrollAnimating && _jumpIndex is null && _workDisclosureAnchor is null && !anchor.Turn.IsLive;

    private bool TryQueueWidthReadingRepair()
    {
        if (_widthReadingSample is not { } sample || !OwnsWidthReading(sample) ||
            _lastUserNavigation != 0 && Stopwatch.GetElapsedTime(_lastUserNavigation) < TimeSpan.FromMilliseconds(240) ||
            !TurnList.IsArrangeValid || !double.IsFinite(TurnList.Bounds.Width) ||
            TurnList.Bounds.Width <= 0 || Math.Abs(TurnList.Bounds.Width - sample.Width) <= 1)
            return false;
        if (ReferenceEquals(_pendingWidthReading, sample)) return true;
        _pendingWidthReading = sample;

        // The container bounds and Offset must be from the same settled layout.
        // One additional pass covers viewport and row measurements arriving separately.
        Dispatcher.UIThread.Post(() => Repair(remaining: 1), DispatcherPriority.Background);
        return true;

        void Repair(int remaining)
        {
            if (!ReferenceEquals(_pendingWidthReading, sample)) return;
            if (OwnsWidthReading(sample) && TurnList.IsArrangeValid && Math.Abs(TurnList.Bounds.Width - sample.Width) > 1 &&
                _workspace is { } workspace)
            {
                var index = FindRowKey(sample.RowKey);
                if (index >= 0 && index < workspace.ActiveTurns.Count &&
                    ReferenceEquals(workspace.ActiveTurns[index], sample.Turn) &&
                    TurnList.ContainerFromIndex(index) is { IsArrangeValid: true } row &&
                    ReferenceEquals(row.DataContext, sample.Turn) && row.TranslatePoint(default, MessageScroll) is { } point &&
                    double.IsFinite(point.Y) && double.IsFinite(row.Bounds.Height) && row.Bounds.Height > 0 &&
                    Math.Abs(row.Bounds.Height - sample.Height) > 1)
                {
                    ClearWidthReading();
                    var offset = MessageScroll.Offset.Y;
                    ApplyPassiveOffset(offset + point.Y + sample.Fraction * row.Bounds.Height -
                        TimelineFollowPolicy.NewTurnInset);
                    if (Math.Abs(MessageScroll.Offset.Y - offset) <= 0.5 && OwnsWidthReading(sample))
                        SyncMinimap();
                    return;
                }
                if (remaining > 0)
                {
                    Dispatcher.UIThread.Post(() => Repair(remaining - 1), DispatcherPriority.Background);
                    return;
                }
            }
            var restorePixels = OwnsWidthReading(sample);
            ClearWidthReading();
            if (restorePixels)
            {
                var offset = MessageScroll.Offset.Y;
                RestoreFreeViewportAnchor();
                if (Math.Abs(MessageScroll.Offset.Y - offset) <= 0.5 && OwnsWidthReading(sample))
                    SyncMinimap();
            }
        }
    }

    private void RememberWidthReading(ChatTurnViewModel turn, Control row, double y)
    {
        if (_pendingWidthReading is not null) return;
        var width = TurnList.Bounds.Width;
        var height = row.Bounds.Height;
        var depth = TimelineFollowPolicy.NewTurnInset - y;
        _widthReadingSample = _follow.Mode == TimelineFollowMode.FreeScrolling && !IsAtLogicalEnd() &&
            !turn.IsLive && _workDisclosureAnchor is null && row.IsArrangeValid && TurnList.IsArrangeValid &&
            ReferenceEquals(row.DataContext, turn) && y < 0 && depth > 0 && depth < height &&
            double.IsFinite(height) && double.IsFinite(width) && width > 0
            ? new(_follow.Visit, _lastUserNavigation, _scrollRevision, RowKey(turn), turn, width, height, depth / height)
            : null;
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
            if (_pendingWidthReading is null) _widthReadingSample = null;
            SetMinimapViewport(-1, -1, -1);
            return;
        }

        _viewportIndex = firstAtInset != int.MaxValue ? firstAtInset : first;
        var firstMarker = MarkerAtOrBefore(first);
        var lastMarker = MarkerAtOrBefore(last);
        if (_jumpIndex is null && !_scrollAnimating && _workspace is { } workspace &&
            _viewportIndex < workspace.ActiveTurns.Count && TurnList.ContainerFromIndex(_viewportIndex) is { } cursor &&
            cursor.TranslatePoint(default, MessageScroll) is { } cursorLocation)
        {
            var active = workspace.ActiveTurns[_viewportIndex];
            if (_pendingWidthReading is null)
            {
                _lastStablePosition = new(RowKey(active), active.Record.TurnId, cursorLocation.Y, MessageScroll.Offset.Y,
                    _follow.Mode == TimelineFollowMode.FollowingEnd || IsAtLogicalEnd());
                _follow.Remember(_follow.Visit, _lastStablePosition);
            }
            RememberWidthReading(active, cursor, cursorLocation.Y);
        }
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
        MinimapNext.IsEnabled = MinimapNavigationIndex + 1 < _minimapRows.Length && DistanceToBottom() > 1;
    }

    private double DistanceToBottom() => MessageScroll.Extent.Height - MessageScroll.Viewport.Height - MessageScroll.Offset.Y;

    private void UpdateScrollButton() => ScrollLatest.IsVisible = _openingThreadId is null && !IsAtLogicalEnd();

    private void ScrollToLatest(object? sender, RoutedEventArgs args)
    {
        if (_workspace is { } workspace)
        {
            if (workspace.HasNewerHistory || workspace.HasRetainedTimelineReplyHistory) workspace.RestoreLatestHistory();
            if (workspace.ActiveTurns.Count > 0) JumpToIndex(workspace.ActiveTurns.Count - 1, toEnd: true);
        }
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

    private async void PreviewGitCheckpoint(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel turn } || _workspace is not { } workspace) return;
        args.Handled = true;
        await workspace.PreviewGitCheckpointAsync(turn);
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
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                DataContext: ChatTurnViewModel turn } button || !TurnList.IsVisualAncestorOf(button) ||
            _workspace is not { } workspace || !OwnsViewport(_follow.Visit)) return;
        args.Handled = true;
        workspace.OpenSentTimelineReplySource(turn, ReleaseForNavigation);
    }

    private Window? _citationFocusWindow;
    private long _citationFocusRevision;
    private sealed record CitationResponseFocus(ChatTurnViewModel Owner, string Text, Window Window,
        IInputElement? StartingFocus, long FocusRevision);

    private void ObserveCitationFocusWindow(Window? window)
    {
        if (_citationFocusWindow is { } previous)
        {
            previous.RemoveHandler(GotFocusEvent, OnCitationWindowFocusChanged);
            previous.RemoveHandler(LostFocusEvent, OnCitationWindowFocusChanged);
            previous.Deactivated -= OnCitationWindowDeactivated;
        }

        _citationFocusWindow = window;
        _citationFocusRevision++;
        if (window is null) return;
        window.AddHandler(GotFocusEvent, OnCitationWindowFocusChanged,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(LostFocusEvent, OnCitationWindowFocusChanged,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        window.Deactivated += OnCitationWindowDeactivated;
    }

    private void OnCitationWindowFocusChanged(object? sender, FocusChangedEventArgs args) => _citationFocusRevision++;
    private void OnCitationWindowDeactivated(object? sender, EventArgs args) => _citationFocusRevision++;

    private void ScrollToResponse(string turnId)
    {
        var index = FindDisplayedTurn(turnId);
        if (index < 0) return;
        var focus = _workspace is { } workspace &&
            workspace.ActiveTurns[index] is { IsLive: false, HasFinalReply: true } owner &&
            owner.Record.TurnId == turnId && _citationFocusWindow is { IsActive: true } window
            ? new CitationResponseFocus(owner, owner.AssistantDisplayMarkdown, window,
                window.FocusManager?.GetFocusedElement(), _citationFocusRevision)
            : null;
        // An accessibility jump must not wait for an animation frame, even at zero scroll distance.
        JumpToIndex(index, "SearchAssistantMessage", animate: focus is null, responseFocus: focus);
    }

    private void InitializeSentAttachment(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SentAttachmentViewModel attachment } button)
            return;
        button.Classes.Set("markdownAttachmentPreview", attachment.IsMarkdownPreviewCandidate);
        button.Classes.Set("sqliteAttachmentPreview", attachment.BlocksOriginalSqliteOpen);
        button.Classes.Set("mermaidAttachmentPreview", attachment.BlocksOriginalMermaidOpen);
        if (attachment.IsMarkdownPreviewCandidate || attachment.BlocksOriginalSqliteOpen || attachment.BlocksOriginalMermaidOpen || attachment.Preview is null ||
            attachment.BlocksOriginalVectorOpen || button.ContextMenu is not null) return;
        ChatImageInteraction.Attach(button,
            () => attachment.TryOpenPreview(out var stream) ? stream : null,
            () => attachment.ValidatedLocalPath,
            () => attachment.Name);
        if (button.ContextMenu is { } menu) AddSentMessageGalleryAction(button, menu);
    }

    private sealed record SentMessageGalleryOffer(MainWindowViewModel Workspace, Window Owner, ChatTurnViewModel Turn,
        int Selected, ImagePreviewWindow.ViewedFrame[] Frames, Func<bool> Current);

    private void AddSentMessageGalleryAction(Button button, ContextMenu menu)
    {
        var browse = new MenuItem { Name = "BrowseSentMessageImages" };
        menu.Items.Add(browse);
        SentMessageGalleryOffer? offered = null;
        menu.Opening += (_, _) =>
        {
            browse.Header = UiText.IsEnglish ? "Browse images in this message…" : "浏览此消息中的图片…";
            offered = CaptureSentMessageGallery(button);
            browse.IsVisible = browse.IsEnabled = offered is not null;
        };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen) offered = null;
        });
        browse.Click += async (_, args) =>
        {
            if (offered is not { } receipt || _sentMessageGalleryLifetime is not null || !receipt.Current()) return;
            offered = null;
            args.Handled = true;
            using var lifetime = new CancellationTokenSource();
            _sentMessageGalleryLifetime = lifetime;
            receipt.Turn.PropertyChanged += TurnChanged;
            receipt.Workspace.PropertyChanged += WorkspaceChanged;
            button.DetachedFromVisualTree += ButtonDetached;
            button.DataContextChanged += ButtonRebound;
            try
            {
                if (receipt.Current())
                    await ImagePreviewWindow.ShowViewedGalleryAsync(receipt.Owner, receipt.Frames, receipt.Selected, lifetime.Token);
            }
            finally
            {
                button.DataContextChanged -= ButtonRebound;
                button.DetachedFromVisualTree -= ButtonDetached;
                receipt.Workspace.PropertyChanged -= WorkspaceChanged;
                receipt.Turn.PropertyChanged -= TurnChanged;
                _sentMessageGalleryLifetime = null;
            }

            void TurnChanged(object? sender, PropertyChangedEventArgs changed)
            {
                if ((changed.PropertyName is nameof(ChatTurnViewModel.MessageAttachments) or nameof(ChatTurnViewModel.Record) or
                     nameof(ChatTurnViewModel.HasPendingUserAttachments) or null) && !receipt.Current())
                    lifetime.Cancel();
            }

            void WorkspaceChanged(object? sender, PropertyChangedEventArgs changed)
            {
                if ((changed.PropertyName is nameof(MainWindowViewModel.ActiveThread) or
                     nameof(MainWindowViewModel.ComposerDraftVisit) or null) && !receipt.Current())
                    lifetime.Cancel();
            }

            void ButtonDetached(object? sender, VisualTreeAttachmentEventArgs detached) => lifetime.Cancel();
            void ButtonRebound(object? sender, EventArgs changed)
            {
                if (!receipt.Current()) lifetime.Cancel();
            }
        };
    }

    private SentMessageGalleryOffer? CaptureSentMessageGallery(Button button)
    {
        if (_sentMessageGalleryLifetime is not null || _workspace is not { ActiveThread: { } thread } workspace ||
            button.DataContext is not SentAttachmentViewModel selected || !button.Classes.Contains("sentAttachment") ||
            TopLevel.GetTopLevel(this) is not Window owner ||
            button.GetVisualAncestors().OfType<ItemsControl>().FirstOrDefault(list => list.Name == "SentMessageAttachmentList")
                is not { DataContext: ChatTurnViewModel turn } attachmentList ||
            turn.MessageAttachments is not { Count: >= 2 and <= 32 } cards ||
            !turn.HasUserBubble || turn.HasPendingUserAttachments || turn.Record.IsInherited ||
            !ReferenceEquals(attachmentList.ItemsSource, cards))
            return null;

        var visit = _follow.Visit;
        var draftVisit = workspace.ComposerDraftVisit;
        var members = new List<(Button Button, SentAttachmentViewModel Card, Bitmap Preview)>();
        var frames = new List<ImagePreviewWindow.ViewedFrame>();
        var index = -1;
        var mounted = new Dictionary<SentAttachmentViewModel, Button>(ReferenceEqualityComparer.Instance);
        foreach (var cardButton in attachmentList.GetVisualDescendants().OfType<Button>())
        {
            if (cardButton.Classes.Contains("sentAttachment") && cardButton.IsEffectivelyVisible &&
                cardButton.DataContext is SentAttachmentViewModel card && !mounted.TryAdd(card, cardButton))
                return null;
        }
        foreach (var card in cards)
        {
            if (!mounted.TryGetValue(card, out var cardButton) || !card.IsImage || card.IsGenerated ||
                card.BlocksOriginalVectorOpen || card.CachedPreview is not { } preview) continue;
            if (ReferenceEquals(card, selected) && ReferenceEquals(cardButton, button)) index = frames.Count;
            members.Add((cardButton, card, preview));
            frames.Add(new(card.Name, preview));
        }

        bool Current() => OwnsViewport(visit) && ReferenceEquals(_workspace, workspace) &&
            ReferenceEquals(workspace.ActiveThread, thread) && workspace.ComposerDraftVisit == draftVisit &&
            workspace.ActiveTurns.Any(candidate => ReferenceEquals(candidate, turn)) &&
            ReferenceEquals(turn.MessageAttachments, cards) && turn.HasUserBubble && !turn.HasPendingUserAttachments &&
            !turn.Record.IsInherited &&
            ReferenceEquals(attachmentList.DataContext, turn) && ReferenceEquals(attachmentList.ItemsSource, cards) &&
            owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            this.IsVisualAncestorOf(attachmentList) &&
            members.All(member => attachmentList.IsVisualAncestorOf(member.Button) && member.Button.IsEffectivelyVisible &&
                ReferenceEquals(member.Button.DataContext, member.Card) &&
                ReferenceEquals(member.Card.CachedPreview, member.Preview));

        return index >= 0 && frames.Count >= 2 && Current() ? new(workspace, owner, turn, index, frames.ToArray(), Current) : null;
    }

    private void InitializeGeneratedImage(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SentAttachmentViewModel attachment } button || button.ContextMenu is not null)
            return;
        ChatImageInteraction.Attach(button,
            () => attachment.TryOpenPreview(out var stream) ? stream : null,
            () => attachment.ValidatedLocalPath,
            () => attachment.Name);
    }

    private CancellationTokenSource? _sentMessageGalleryLifetime;
    private int _ownedAttachmentPreviewRequest;
    private CancellationTokenSource? _sqliteAttachmentRead;
    private SqliteAttachmentPreviewWindow? _sqliteAttachmentWindow;
    private MermaidAttachmentPreviewWindow? _mermaidAttachmentWindow;

    private void CancelOwnedAttachmentPreview()
    {
        _sentMessageGalleryLifetime?.Cancel();
        _sqliteAttachmentRead?.Cancel();
        if (_mermaidAttachmentWindow is { } diagram)
        {
            _mermaidAttachmentWindow = null;
            diagram.Close();
        }
        if (_sqliteAttachmentWindow is { } preview)
        {
            _sqliteAttachmentWindow = null;
            preview.Close();
        }
    }

    private async void OpenMessageAttachment(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SentAttachmentViewModel attachment } button ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;
        args.Handled = true;
        try
        {
            if (attachment.BlocksOriginalSqliteOpen)
            {
                CancelOwnedAttachmentPreview();
                var request = ++_ownedAttachmentPreviewRequest;
                var visit = _follow.Visit;
                using var cancellation = new CancellationTokenSource();
                _sqliteAttachmentRead = cancellation;
                try
                {
                    var token = cancellation.Token;
                    var tables = await Task.Run(() => attachment.ReadOwnedSqlitePreview(token), token);
                    if (token.IsCancellationRequested || request != _ownedAttachmentPreviewRequest ||
                        !OwnsViewport(visit) || !owner.IsVisible || !button.IsEffectivelyVisible ||
                        !ReferenceEquals(button.DataContext, attachment) || TopLevel.GetTopLevel(button) != owner)
                        return;
                    if (tables is null)
                    {
                        _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
                        return;
                    }
                    var preview = new SqliteAttachmentPreviewWindow(attachment.Name, tables);
                    _sqliteAttachmentWindow = preview;
                    try { await preview.ShowDialog(owner); }
                    finally
                    {
                        if (ReferenceEquals(_sqliteAttachmentWindow, preview)) _sqliteAttachmentWindow = null;
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                finally
                {
                    if (ReferenceEquals(_sqliteAttachmentRead, cancellation)) _sqliteAttachmentRead = null;
                }
                return;
            }
            if (attachment.BlocksOriginalMermaidOpen)
            {
                if (_mermaidAttachmentWindow is { IsVisible: true }) return;
                var request = ++_ownedAttachmentPreviewRequest;
                var visit = _follow.Visit;
                var payload = await Task.Run(() =>
                {
                    var text = attachment.ReadOwnedMermaid();
                    return (Text: text, Graph: text is null ? null : ManagedMermaidFlowchart.Parse(text));
                });
                if (request != _ownedAttachmentPreviewRequest || !OwnsViewport(visit) || !owner.IsVisible ||
                    !button.IsEffectivelyVisible || !ReferenceEquals(button.DataContext, attachment) || TopLevel.GetTopLevel(button) != owner)
                    return;
                if (payload.Text is not { } literal)
                {
                    _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
                    return;
                }
                var preview = new MermaidAttachmentPreviewWindow(attachment.Name, literal, payload.Graph);
                _mermaidAttachmentWindow = preview;
                try { await preview.ShowDialog(owner); }
                finally { if (ReferenceEquals(_mermaidAttachmentWindow, preview)) _mermaidAttachmentWindow = null; }
                return;
            }
            if (attachment.IsMarkdownPreviewCandidate)
            {
                var request = ++_ownedAttachmentPreviewRequest;
                var thread = _workspace?.ActiveThread?.ThreadId;
                var text = await Task.Run(attachment.ReadOwnedMarkdown);
                if (request != _ownedAttachmentPreviewRequest || !owner.IsVisible || !button.IsEffectivelyVisible ||
                    !ReferenceEquals(button.DataContext, attachment) || TopLevel.GetTopLevel(button) != owner ||
                    _workspace?.ActiveThread?.ThreadId != thread ||
                    owner.OwnedWindows.Any(child => child is MarkdownAttachmentPreviewWindow { IsVisible: true }))
                    return;
                if (text is not null)
                    await new MarkdownAttachmentPreviewWindow(attachment.Name, text).ShowDialog(owner);
                else
                    _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
                return;
            }
            if (attachment.BlocksOriginalVectorOpen)
            {
                using var svg = attachment.IsSvgPreviewCandidate ? attachment.DecodeSvgPreview(960) : null;
                if (svg is not null)
                    await ImagePreviewWindow.ShowAsync(owner, svg, attachment.Name, () => null, () => null, readOnly: true);
                else
                    _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
                return;
            }
            if (attachment.Preview is not null && attachment.TryOpenPreview(out var stream))
            {
                using (stream)
                using (var image = NativeRasterPreview.Decode(stream, int.MaxValue))
                    await ImagePreviewWindow.ShowAsync(owner, image, attachment.Name,
                        () => attachment.TryOpenPreview(out var s) ? s : null,
                        () => attachment.ValidatedLocalPath);
                return;
            }
            if (!attachment.IsGenerated && attachment.ValidatedLocalPath is { } path &&
                await owner.StorageProvider.TryGetFileFromPathAsync(new Uri(path)) is { } file)
            {
                using (file)
                    if (await owner.Launcher.LaunchFileAsync(file)) return;
            }
            _workspace?.ShowInspectorFeedback(UiText.T("无法读取附件或图片。"));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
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

    private void QueueEarlierHistoryPrefetch(bool atTop = false, AdaptiveEarlierWheel? adaptive = null)
    {
        var visit = _follow.Visit;
        // An already admitted ordinary request needs no adaptive evidence.
        if (adaptive is not null && (atTop || NearEarlierHistoryBoundary() || !CanUseAdaptiveEarlierWheel(adaptive)))
        {
            RetireAdaptiveEarlierWheel(adaptive);
            adaptive = null;
        }
        if (_earlierPrefetchRequest?.Visit == visit || !MayPrefetchEarlier(visit, atTop, adaptive) ||
            _workspace is not { } workspace || workspace.ActiveTurns.FirstOrDefault() is not { } leading)
        {
            if (adaptive is not null) RetireAdaptiveEarlierWheel(adaptive);
            return;
        }

        var identity = new object();
        _earlierPrefetchRequest = (visit, identity, atTop);
        var revision = _scrollRevision;
        var requestedOffset = MessageScroll.Offset.Y;
        // ScrollChanged can arrive during arrange. Project at most one page
        // outside layout, and never apply it to a new thread or a moved boundary.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_earlierPrefetchRequest?.Identity, identity))
            {
                if (adaptive is not null) RetireAdaptiveEarlierWheel(adaptive);
                return;
            }
            _earlierPrefetchRequest = null;
            var admitted = MayPrefetchEarlier(visit, atTop, adaptive);
            if (adaptive is not null) RetireAdaptiveEarlierWheel(adaptive);
            if (revision != _scrollRevision || MessageScroll.Offset.Y > requestedOffset + 0.5 ||
                !admitted || !ReferenceEquals(workspace, _workspace) ||
                !ReferenceEquals(leading, workspace.ActiveTurns.FirstOrDefault())) return;

            var index = int.MaxValue;
            var viewportY = 0.0;
            foreach (var row in TurnList.GetRealizedContainers())
            {
                var candidate = TurnList.IndexFromContainer(row);
                if (candidate < 0 || candidate >= workspace.ActiveTurns.Count || candidate >= index ||
                    row.TranslatePoint(default, MessageScroll) is not { } location ||
                    location.Y + row.Bounds.Height <= 0 || location.Y >= MessageScroll.Viewport.Height)
                    continue;
                index = candidate;
                viewportY = location.Y;
            }
            if (index == int.MaxValue) return;
            var anchor = RowKey(workspace.ActiveTurns[index]);
            if (workspace.LoadEarlierHistory() > 0 && FindRowKey(anchor) is >= 0 and var newIndex)
                JumpToIndex(newIndex, offset: viewportY, animate: false);
        }, DispatcherPriority.Loaded);
    }

    private void QueueNewerHistoryPrefetch()
    {
        var visit = _follow.Visit;
        if (_newerPrefetchRequest?.Visit == visit || !MayPrefetchNewer(visit) ||
            _workspace is not { } workspace || workspace.ActiveTurns.LastOrDefault() is not { } trailing)
            return;

        var identity = new object();
        _newerPrefetchRequest = (visit, identity);
        var revision = _scrollRevision;
        var requestedOffset = MessageScroll.Offset.Y;
        // A layout or a projection change never owns a request on its own.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_newerPrefetchRequest?.Identity, identity)) return;
            _newerPrefetchRequest = null;
            if (revision != _scrollRevision || MessageScroll.Offset.Y < requestedOffset - 0.5 || !MayPrefetchNewer(visit) ||
                !ReferenceEquals(workspace, _workspace) ||
                !ReferenceEquals(trailing, workspace.ActiveTurns.LastOrDefault())) return;

            var index = int.MaxValue;
            var viewportY = 0.0;
            foreach (var row in TurnList.GetRealizedContainers())
            {
                var candidate = TurnList.IndexFromContainer(row);
                if (candidate < 0 || candidate >= workspace.ActiveTurns.Count || candidate >= index ||
                    row.TranslatePoint(default, MessageScroll) is not { } location ||
                    location.Y + row.Bounds.Height <= 0 || location.Y >= MessageScroll.Viewport.Height)
                    continue;
                index = candidate;
                viewportY = location.Y;
            }
            if (index == int.MaxValue) return;
            var anchor = RowKey(workspace.ActiveTurns[index]);
            if (workspace.LoadNewerHistory(index) > 0 && FindRowKey(anchor) is >= 0 and var newIndex && newIndex != index)
                JumpToIndex(newIndex, offset: viewportY, animate: false, preserveFollowMode: true);
        }, DispatcherPriority.Loaded);
    }

    private bool MayPrefetchNewer(long visit) =>
        OwnsViewport(visit) && _workspace is { HasNewerHistory: true } && !_scrollAnimating &&
        _jumpIndex is null && _workDisclosureAnchor is null && _follow.Mode == TimelineFollowMode.FreeScrolling &&
        NearNewerHistoryBoundary();

    private bool NearNewerHistoryBoundary()
    {
        var maximum = MessageScroll.ScrollBarMaximum.Y;
        var viewport = MessageScroll.Viewport.Height;
        return viewport > 0 && maximum > 0 && MessageScroll.Offset.Y > 0 &&
            maximum - MessageScroll.Offset.Y <= Math.Min(Math.Max(700, 1.25 * viewport), 0.65 * maximum);
    }

    private bool MayPrefetchEarlier(long visit, bool atTop, AdaptiveEarlierWheel? adaptive = null)
    {
        if (!OwnsViewport(visit) || _workspace is not { HasEarlierHistory: true, HasNewerHistory: false } || _scrollAnimating ||
            _jumpIndex is not null || _workDisclosureAnchor is not null || _follow.Mode != TimelineFollowMode.FreeScrolling)
            return false;
        return atTop ? IsRestingAtEarlierBoundary() :
            NearEarlierHistoryBoundary() || adaptive is not null && CanUseAdaptiveEarlierWheel(adaptive);
    }

    private bool IsRestingAtEarlierBoundary() =>
        MessageScroll.Viewport.Height > 0 && MessageScroll.ScrollBarMaximum.Y > 0 && MessageScroll.Offset.Y == 0;

    private bool TryPrefetchOnWheelAtTop()
    {
        var visit = _follow.Visit;
        if (!IsRestingAtEarlierBoundary() || _scrollAnimating || _jumpIndex is not null || !OwnsViewport(visit) ||
            _workspace is not { HasEarlierHistory: true, HasNewerHistory: false }) return false;
        // Clamped wheels do not raise ScrollChanged. One explicit burst may
        // request the page, but passive offsets and repeated queued events cannot.
        if (_earlierPrefetchRequest is { AtTop: true } pending && pending.Visit == visit) return true;
        ReleaseForNavigation();
        _earlierPrefetchRequest = null;
        QueueEarlierHistoryPrefetch(atTop: true);
        return _earlierPrefetchRequest is { AtTop: true };
    }

    private bool NearEarlierHistoryBoundary()
    {
        var maximum = MessageScroll.ScrollBarMaximum.Y;
        var viewport = MessageScroll.Viewport.Height;
        // A passive position at the top wall is not a gesture; its explicit
        // wheel has a separate admission path. Avoid short live-tail lists.
        return viewport > 0 && maximum > 0 && MessageScroll.Offset.Y > 0 &&
            MessageScroll.Offset.Y <= Math.Min(Math.Max(700, 1.25 * viewport), 0.65 * maximum);
    }

    private void LoadSkippedTurnsClick(object? sender, RoutedEventArgs args)
    {
        var visit = _follow.Visit;
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                DataContext: ChatTurnViewModel next, Tag: { } receipt } button || !TurnList.IsVisualAncestorOf(button) ||
            _workspace is not { } workspace || !OwnsViewport(visit) ||
            !ReferenceEquals(receipt, next.SkippedHistoryBefore) ||
            button.GetVisualParent()?.GetVisualDescendants().OfType<StackPanel>()
                .FirstOrDefault(panel => panel.Name == "TurnContent" && ReferenceEquals(panel.DataContext, next)) is not { } content ||
            content.TranslatePoint(default, MessageScroll) is not { } at)
            return;

        var anchor = RowKey(next);
        args.Handled = true;
        ReleaseForNavigation();
        if (workspace.TryLoadSkippedTurns(next, receipt) && OwnsViewport(visit) &&
            ReferenceEquals(workspace, _workspace) && FindRowKey(anchor) is >= 0 and var index)
            JumpToIndex(index, "TurnContent", offset: at.Y, animate: false, preserveFollowMode: true);
    }

    private void LoadEarlierTurns(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel oldest } button || _workspace is not { } workspace)
            return;

        var content = button.GetVisualParent()?.GetVisualDescendants().OfType<StackPanel>()
            .FirstOrDefault(panel => panel.Name == "TurnContent");
        var offset = content?.TranslatePoint(default, MessageScroll)?.Y ?? 24;
        ReleaseForNavigation();
        var inserted = workspace.LoadEarlierHistory();
        if (inserted == 0) return;
        // Keep the first previously visible turn in place as the new page is inserted above it.
        var index = FindDisplayedTurn(oldest.Record.TurnId);
        if (index >= 0) JumpToIndex(index, "TurnContent", offset: offset, animate: false);
    }

    private void InterruptScrollOnPress(object? sender, PointerPressedEventArgs args)
    {
        if (!_scrollAnimating && _jumpIndex is null && args.Pointer.Type == PointerType.Mouse &&
            !(args.Source is Visual source && source.GetSelfAndVisualAncestors().Any(ancestor => ancestor is ScrollBar))) return;
        ReleaseForNavigation();
    }

    private void AnimateWheel(object? sender, PointerWheelEventArgs args)
    {
        // A second wheel cannot borrow the previous isolated sample.
        RetireAdaptiveEarlierWheel();
        if (args.Delta.Y == 0 || Math.Abs(args.Delta.X) > Math.Abs(args.Delta.Y) ||
            (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0 ||
            NestedScrollOwnsWheel(args.Source, args.Delta.Y)) return;

        if (args.Delta.Y < 0) _earlierPrefetchRequest = null;
        else
        {
            _newerPrefetchRequest = null;
            if (TryPrefetchOnWheelAtTop())
            {
                args.Handled = true;
                return;
            }
        }
        // Precise trackpads already send a stream of small movements with native inertia.
        if (args.Delta.Y != Math.Truncate(args.Delta.Y) || DesktopWindowChrome.PrefersReducedMotion())
        {
            if (args.Delta.Y < 0 && _follow.Mode != TimelineFollowMode.AnchoringNewTurn && IsAtLogicalEnd())
                _follow.UserOffsetChanged(atEnd: true);
            else
                ReleaseForNavigation();
            return;
        }
        args.Handled = AnimateScrollInput(-args.Delta.Y * 50, 140,
            measureEarlierWheel: args.Delta.Y > 0 && IsPlainEarlierWheelSource(sender, args.Source));
    }

    internal bool NavigatePageFromComposer(Key key) =>
        IsEffectivelyVisible && MessageScroll.Viewport.Height > 0 && (key switch
        {
            Key.PageUp => AnimateScrollInput(-MessageScroll.Viewport.Height, 230),
            Key.PageDown => AnimateScrollInput(MessageScroll.Viewport.Height, 230),
            _ => false
        });

    private void AnimateScrollKeys(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || HasNestedVerticalScroll(args.Source)) return;
        if (args.Source == MessageScroll && args.Key is Key.Home or Key.End) ReleaseForNavigation();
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

    private bool NestedScrollOwnsWheel(object? source, double deltaY)
    {
        if (source is not Visual visual) return false;
        foreach (var scroll in visual.GetSelfAndVisualAncestors()
            .TakeWhile(ancestor => ancestor != MessageScroll && ancestor != this).OfType<ScrollViewer>())
        {
            if (scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) continue;
            if (!scroll.IsScrollChainingEnabled) return true;
            var canMove = deltaY > 0 ? scroll.Offset.Y > 0 : scroll.Offset.Y < scroll.ScrollBarMaximum.Y;
            if (scroll.ScrollBarMaximum.Y > 0 && canMove) return true;
        }

        // At the edge in this direction every nested surface has yielded. Use
        // the usual timeline wheel path, including release of disclosure repair.
        return false;
    }

    private bool AnimateScrollInput(double delta, double duration, bool measureEarlierWheel = false)
    {
        measureEarlierWheel = measureEarlierWheel && delta < 0 && _inputScrollTarget is null &&
            !_scrollAnimating && _jumpIndex is null && _workDisclosureAnchor is null && _earlierPrefetchRequest is null;
        var target = Math.Clamp((_inputScrollTarget ?? MessageScroll.Offset.Y) + delta, 0, MessageScroll.ScrollBarMaximum.Y);
        if (target == MessageScroll.Offset.Y && !_scrollAnimating && _jumpIndex is null)
        {
            if (delta > 0 && _follow.Mode != TimelineFollowMode.AnchoringNewTurn && IsAtLogicalEnd())
                _follow.UserOffsetChanged(atEnd: true);
            else if (delta > 0) QueueNewerHistoryPrefetch();
            return false;
        }
        ReleaseForNavigation();
        _inputScrollTarget = target;
        AnimateScroll(() => target, duration, () =>
        {
            _inputScrollTarget = null;
            var adaptive = FinishAdaptiveEarlierWheel();
            ApplyUserOffset();
            if (delta < 0) QueueEarlierHistoryPrefetch(adaptive: adaptive);
            else if (delta > 0) QueueNewerHistoryPrefetch();
        }, measureEarlierWheel);
        return true;
    }

    internal void OnUserWorkDisclosureToggle(ChatTurnViewModel turn, Button header, bool liveAggregate = false)
    {
        var group = header.DataContext as TurnActivityGroupViewModel;
        // Toggling the aggregate or expanding a nested group in the live tail
        // is not navigation when the user is already following the end.
        if ((liveAggregate || group is { IsExpanded: false }) && turn.IsLive &&
            _workspace is { ActiveThread: not null } workspace &&
            ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), turn) &&
            (liveAggregate || turn.PresentedWorkRows.Any(row => ReferenceEquals(row, group))) &&
            OwnsViewport(_follow.Visit) && header.IsEffectivelyVisible &&
            header.TranslatePoint(default, TurnList) is not null &&
            _follow.Mode == TimelineFollowMode.FollowingEnd && IsAtLogicalEnd() &&
            !_scrollAnimating && _jumpIndex is null && _workDisclosureAnchor is null)
            return;

        AnchorTranscriptDisclosure(turn, header, header.Name, planItemId: null, group: group);
    }

    private (string RowKey, string PlanItemId)? PlanDisclosureKey(ProviderTurnPlanView card)
    {
        if (card.DataContext is not ProviderTurnPlan plan ||
            card.GetVisualAncestors().OfType<TurnWorkLogView>().FirstOrDefault()?.DataContext is not ChatTurnViewModel owner ||
            _workspace is not { } workspace || !workspace.ActiveTurns.Any(turn => ReferenceEquals(turn, owner)))
            return null;
        return (RowKey(owner), plan.ItemId);
    }

    internal bool IsManualPlanDisclosureExpanded(ProviderTurnPlanView card) =>
        PlanDisclosureKey(card) is { } key && _manuallyExpandedPlans.Contains(key);

    internal void RememberManualPlanDisclosure(ProviderTurnPlanView card, bool expanded)
    {
        if (PlanDisclosureKey(card) is not { } key) return;
        if (expanded) _manuallyExpandedPlans.Add(key);
        else _manuallyExpandedPlans.Remove(key);
    }

    internal void OnUserPlanDisclosureToggle(ProviderTurnPlanView planView, Button header)
    {
        if (planView.DataContext is not ProviderTurnPlan plan) return;
        var owner = planView.GetVisualAncestors().OfType<TurnWorkLogView>().FirstOrDefault()?.DataContext as ChatTurnViewModel;
        // The plan button is below its body and moves when the body unfolds.
        // Pin the card top, not that moving button, so expansion grows downward.
        if (owner is not null && header.IsEffectivelyVisible)
            AnchorTranscriptDisclosure(owner, planView, headerName: null, plan.ItemId);
    }

    private void AnchorTranscriptDisclosure(ChatTurnViewModel turn, Visual header, string? headerName, string? planItemId,
        TurnActivityGroupViewModel? group = null)
    {
        var visit = _follow.Visit;
        if (!OwnsViewport(visit) || (string.IsNullOrEmpty(headerName) && planItemId is null && group is null) ||
            header.TranslatePoint(default, TurnList) is not { } point) return;

        // Keep the clicked header, not the first visible row. The virtual
        // list may recycle the actual button as it estimates new heights.
        var anchor = new WorkDisclosureAnchor(visit, RowKey(turn), point.Y, MessageScroll.Offset.Y, headerName, planItemId, group)
        {
            CapturedViewportY = header.TranslatePoint(default, MessageScroll)?.Y ?? double.NaN,
            CapturedHeight = header.Bounds.Height
        };
        ReleaseForNavigation();
        _workDisclosureAnchor = anchor;
        _workDisclosureEnd = ScheduleWorkDisclosureAnchor(Finish, TimeSpan.FromMilliseconds(90));

        void Finish()
        {
            if (!ReferenceEquals(anchor, _workDisclosureAnchor)) return;
            var hadRestore = anchor.RestoreRequested;
            KeepWorkDisclosureHeader();
            if (anchor.PlanItemId is not null)
            {
                // Plan text can publish a new extent and a passive offset on
                // different render passes. Keep the exact card through that
                // reflow, and release promptly on real user navigation.
                var age = Stopwatch.GetElapsedTime(anchor.CapturedAt);
                anchor.AlignedSamples = anchor.PlanAligned ? anchor.AlignedSamples + 1 : 0;
                if (age < TimeSpan.FromMilliseconds(720) &&
                    (age < TimeSpan.FromMilliseconds(420) || anchor.AlignedSamples < 2))
                    _workDisclosureEnd = ScheduleWorkDisclosureAnchor(Finish, TimeSpan.FromMilliseconds(32));
                else End();
                return;
            }
            // A long virtual list can evict the clicked row while measuring the
            // expanded placeholder. Give one keyed realization pass time to
            // arrange the same row instead of ending with its stale offset.
            if (hadRestore || anchor.RestoreRequested)
                _workDisclosureEnd = ScheduleWorkDisclosureAnchor(End, TimeSpan.FromMilliseconds(180));
            else End();
        }

        void End()
        {
            if (!ReferenceEquals(anchor, _workDisclosureAnchor)) return;
            KeepWorkDisclosureHeader();
            ClearWorkDisclosureAnchor();
            if (OwnsViewport(visit)) SyncMinimap();
        }
    }

    private void KeepWorkDisclosureHeader()
    {
        if (_repairingWorkDisclosure || _workDisclosureAnchor is not { } anchor || !OwnsViewport(anchor.Visit)) return;
        var index = FindRowKey(anchor.RowKey);
        anchor.PlanAligned = false;
        if (index < 0) return;
        if (TurnList.ContainerFromIndex(index) is { } container)
        {
            Visual? header = anchor.PlanItemId is { } planId
                ? container.GetVisualDescendants().OfType<ProviderTurnPlanView>()
                    .FirstOrDefault(card => card.IsEffectivelyVisible && card.DataContext is ProviderTurnPlan plan && plan.ItemId == planId)
                : container.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => button.IsEffectivelyVisible && (anchor.Group is { } owner
                        ? button.Classes.Contains("workGroupHeader") && ReferenceEquals(button.DataContext, owner)
                        : button.Name == anchor.HeaderName));
            if (header?.TranslatePoint(default, TurnList) is { } current)
            {
                anchor.RepairedOffset = anchor.InitialOffset + current.Y - anchor.HeaderYWithinList;
                if (anchor.PlanItemId is not null)
                {
                    anchor.PlanArranged |= Math.Abs(header.Bounds.Height - anchor.CapturedHeight) > 0.5;
                    anchor.PlanAligned = anchor.PlanArranged &&
                        header.TranslatePoint(default, MessageScroll) is { } inViewport &&
                        Math.Abs(inViewport.Y - anchor.CapturedViewportY) <= 1.5;
                }
            }
        }

        else if (!anchor.RestoreRequested)
        {
            anchor.RestoreRequested = true;
            // Never force layout recursively from LayoutUpdated or reuse an
            // index from a previous thread visit or an interrupted gesture.
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(anchor, _workDisclosureAnchor) || !OwnsViewport(anchor.Visit)) return;
                var current = FindRowKey(anchor.RowKey);
                if (current >= 0 && TurnList.ContainerFromIndex(current) is null)
                    TurnList.ScrollIntoView(current);
            }, DispatcherPriority.Loaded);
        }

        // The native scroll presenter can set Offset before arranging its child to that
        // offset, and the virtual panel may recycle the clicked row on the next layout.
        // Derive one absolute target from list-space coordinates, never from a mixture
        // of a new Offset and an old viewport transform. When the row is temporarily
        // unrealized, use the last target for this visit until layout has it again.
        _repairingWorkDisclosure = true;
        try { ApplyPassiveOffset(anchor.RepairedOffset, anchor); }
        finally { _repairingWorkDisclosure = false; }
    }

    private void ClearWorkDisclosureAnchor()
    {
        _workDisclosureAnchor = null;
        _pendingWorkDisclosureOffset = null;
        _workDisclosureEnd?.Dispose();
        _workDisclosureEnd = null;
    }

    private void ReleaseForNavigation()
    {
        CancelFindNavigation();
        CancelScroll();
        _follow.Navigate(atEnd: IsAtLogicalEnd());
        _lastUserNavigation = Stopwatch.GetTimestamp();
        ResetAnchor();
    }

    private void CancelScroll()
    {
        RetireAdaptiveEarlierWheel();
        ClearWidthReading();
        _newerPrefetchRequest = null;
        ClearWorkDisclosureAnchor();
        _scrollRevision++;
        _jumpRevision++;
        _scrollAnimating = false;
        _jumpIndex = null;
        _jumpIsThreadFind = false;
        _inputScrollTarget = null;
        _passiveOffset = null;
    }

    private void SetScrollOffset(double y) =>
        MessageScroll.Offset = new Vector(MessageScroll.Offset.X, Math.Clamp(y, 0, MessageScroll.ScrollBarMaximum.Y));

    private void AnimateScroll(Func<double> target, double duration, Action? complete = null,
        bool measureEarlierWheel = false)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || DesktopWindowChrome.PrefersReducedMotion())
        {
            SetScrollOffset(target());
            complete?.Invoke();
            return;
        }

        var revision = ++_scrollRevision;
        var visit = _follow.Visit;
        var previousFrame = Stopwatch.GetTimestamp();
        var elapsed = 0.0;
        var previousProgress = 0.0;
        _scrollAnimating = true;
        if (measureEarlierWheel) BeginAdaptiveEarlierWheel(visit, revision);
        topLevel.RequestAnimationFrame(Advance);

        void Advance(TimeSpan _)
        {
            if (revision != _scrollRevision || !OwnsViewport(visit)) return;
            var now = Stopwatch.GetTimestamp();
            // Measuring a new range can take longer than a frame. Keep that delay from skipping the motion.
            elapsed += Math.Min(Stopwatch.GetElapsedTime(previousFrame, now).TotalMilliseconds, 32);
            previousFrame = now;
            var time = Math.Min(1, elapsed / duration);
            var progress = 1 - Math.Pow(1 - time, 3);
            // Blend from the current offset so new measurements can move a virtualized destination mid-flight.
            var offset = MessageScroll.Offset.Y;
            SetMeasuredAnimationOffset(offset + (target() - offset) * ((progress - previousProgress) / (1 - previousProgress)), revision);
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
        double offset = TimelineFollowPolicy.NewTurnInset, int? progressIndex = null, bool animate = true,
        int? attachmentIndex = null, bool preserveFollowMode = false, bool animatedAnchor = false,
        int? planActivityIndex = null, string? planItemId = null, int? nativeSteerIndex = null, bool threadFind = false,
        string? workActivityId = null, bool planTitle = false, CitationResponseFocus? responseFocus = null)
    {
        PresentOpeningConversation();
        if (_workspace is not { ActiveTurns.Count: > 0 } workspace) return;
        index = Math.Clamp(index, 0, workspace.ActiveTurns.Count - 1);
        var rowKey = RowKey(workspace.ActiveTurns[index]);
        if (preserveFollowMode) CancelScroll();
        else ReleaseForNavigation();
        if (toEnd) _follow.FollowEnd();
        _jumpIndex = index;
        _jumpIsThreadFind = threadFind;
        var revision = _jumpRevision;
        var visit = _follow.Visit;

        int OwnedIndex()
        {
            if (revision != _jumpRevision || !OwnsViewport(visit)) return -1;
            var current = FindRowKey(rowKey);
            if (current < 0)
            {
                _jumpIndex = null;
                _jumpIsThreadFind = false;
                if (_follow.ReleaseAnchor(rowKey, followEnd: false)) ResetAnchor();
                return -1;
            }
            _jumpIndex = current;
            return current;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (OwnedIndex() < 0) return;
            if (animate && MessageScroll.Viewport.Height > 0 && !DesktopWindowChrome.PrefersReducedMotion())
            {
                var distance = Math.Abs(Destination() - MessageScroll.Offset.Y);
                var duration = Math.Clamp(220 + 40 * distance / MessageScroll.Viewport.Height, 220, 540);
                AnimateScroll(Destination, duration, () => CompleteJump());
            }
            else
                CompleteJump();
        }, DispatcherPriority.Loaded);

        double Destination()
        {
            var current = OwnedIndex();
            if (current < 0) return MessageScroll.Offset.Y;
            return toEnd ? MessageScroll.ScrollBarMaximum.Y : RealizedOffset(current, out _) ??
                EstimateRowOffset(current, offset, workspace.ActiveTurns.Count);
        }

        double? RealizedOffset(int current, out bool unfolding)
        {
            unfolding = false;
            var vm = workspace.ActiveTurns[current];
            var row = TurnList.ContainerFromIndex(current);
            var planOwner = planActivityIndex is { } plan && plan >= 0 && plan < vm.VisibleActivities.Count
                ? vm.VisibleActivities[plan] : null;
            if (planItemId is not null && planOwner?.Item.Id != planItemId)
                planOwner = vm.VisibleActivities.FirstOrDefault(item => item.Item.Id == planItemId);
            var target = workActivityId is { } stepId
                ? LocateWorkCitationTarget(vm, row, stepId)
                : attachmentIndex is { } card && card >= 0 && card < vm.MessageAttachments.Count
                ? row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Classes.Contains("sentAttachment") && ReferenceEquals(button.DataContext, vm.MessageAttachments[card]))
                : progressIndex is { } note
                ? row?.GetVisualDescendants().OfType<MarkdownBody>()
                    .FirstOrDefault(body => body.DataContext is TurnProgressViewModel progress && progress.Index == note)
                : planActivityIndex is not null
                ? planOwner is not null ? row?.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(block =>
                    block.Name == (planTitle ? "ProposalTitle" : "SearchPlanProposal") && block.IsEffectivelyVisible &&
                    (ReferenceEquals(block.DataContext, planOwner.Item.Plan) ||
                    block.GetVisualAncestors().OfType<Control>().Any(parent => ReferenceEquals(parent.DataContext, planOwner)))) : null
                : nativeSteerIndex is { } steer && steer >= 0
                ? row?.GetVisualDescendants().OfType<FindTextBlock>().Where(block => block.Name == "SearchNativeSteer" && block.IsEffectivelyVisible).Skip(steer).FirstOrDefault()
                : targetName is null ? row : row?.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(control => control.Name == targetName) ?? row;
            if (target is null) return null;

            var location = target.TranslatePoint(default, MessageScroll);
            if (occurrence is { } indexInMessage)
            {
                if ((target as MarkdownBody ?? target.GetVisualDescendants().OfType<MarkdownBody>().FirstOrDefault())
                    ?.FindOccurrence(indexInMessage) is { } match)
                    location = match.Text.TranslatePoint(match.Bounds.Position, MessageScroll) ?? location;
                else
                {
                    var userFold = target.Name == "SearchUserMessage"
                        ? target.GetVisualDescendants().OfType<UserMessageFold>().FirstOrDefault() : null;
                    var text = userFold is not null ? userFold.Child as FindTextBlock :
                        target as FindTextBlock ?? target.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault();
                    if (text?.Name == "SearchPlanProposal" &&
                        text.FindAncestorOfType<ProviderTurnPlanView>() is { } planView &&
                        planView.RevealFindOccurrence(indexInMessage))
                    {
                        if (!ReferenceEquals(_findRevealedPlan, planView))
                            ClearFindPlanReveal();
                        _findRevealedPlan = planView;
                        _findRevealedPlanKey = (vm.Record.TurnId, planItemId);
                        unfolding = true;
                    }
                    else if (text is not null && text.FindSpans() is var spans && indexInMessage >= 0 && indexInMessage < spans.Length)
                    {
                        var matchBounds = text.BoundsForOffset(spans[indexInMessage].Offset);
                        if (userFold is { IsCollapsed: true } && matchBounds.Bottom > userFold.Bounds.Height)
                        {
                            vm.SetFindUserMessageRevealed(true);
                            unfolding = true;
                        }
                        location = text.TranslatePoint(matchBounds.Position, MessageScroll) ?? location;
                    }
                }
            }
            return location is { } point ? MessageScroll.Offset.Y + point.Y - offset : null;
        }

        void CompleteJump(int retry = 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var current = OwnedIndex();
                if (current < 0) return;
                if (TurnList.ContainerFromIndex(current) is null && retry < 2)
                {
                    // Realize the exact keyed target if a prepend moved its index.
                    TurnList.UpdateLayout();
                    TurnList.ScrollIntoView(current);
                    CompleteJump(retry + 1);
                    return;
                }
                if (toEnd)
                {
                    _follow.FollowEnd();
                    MessageScroll.ScrollToEnd();
                }
                else
                {
                    var destination = RealizedOffset(current, out var unfolding);
                    if ((unfolding || destination is null && (planActivityIndex is not null || nativeSteerIndex is not null || workActivityId is not null)) && retry < 5)
                    {
                        CompleteJump(retry + 1);
                        return;
                    }
                    if (destination is null && workActivityId is not null)
                        workspace.AttachmentFeedback = UiText.T("找不到被引用的工具步骤。");
                    if (destination is { } y)
                    {
                        SetScrollOffset(y);
                        if (animatedAnchor && _follow.Mode == TimelineFollowMode.AnchoringNewTurn && _anchorSpacer is { } spacer)
                        {
                            var normalMaximum = Math.Max(0, MessageScroll.ScrollBarMaximum.Y - spacer.Height);
                            SetAnchorSpacer(Math.Clamp(y - normalMaximum, 0, MessageScroll.Viewport.Height));
                        }
                    }
                }

                _jumpIndex = null;
                _jumpIsThreadFind = false;
                UpdateScrollButton();
                SyncMinimap();

                if (responseFocus is { } request)
                    Dispatcher.UIThread.Post(() =>
                    {
                        var responseIndex = FindRowKey(rowKey);
                        if (revision != _jumpRevision || !OwnsViewport(visit) || responseIndex < 0 ||
                            !ReferenceEquals(workspace.ActiveTurns[responseIndex], request.Owner) ||
                            request.Owner.IsLive || request.Owner.AssistantDisplayMarkdown != request.Text ||
                            !ReferenceEquals(_citationFocusWindow, request.Window) ||
                            !ReferenceEquals(TopLevel.GetTopLevel(this), request.Window) ||
                            !request.Window.IsActive || request.FocusRevision != _citationFocusRevision ||
                            request.Window.FocusManager is not { } manager ||
                            !ReferenceEquals(manager.GetFocusedElement(), request.StartingFocus)) return;

                        var target = TurnList.ContainerFromIndex(responseIndex)?.GetVisualDescendants()
                            .OfType<CitationResponseTarget>().FirstOrDefault(candidate =>
                                candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled &&
                                ReferenceEquals(candidate.DataContext, request.Owner));
                        if (target?.TranslatePoint(default, MessageScroll) is { } location &&
                            location.Y < MessageScroll.Viewport.Height && location.Y + target.Bounds.Height > 0)
                            target.FocusCitation();
                    }, DispatcherPriority.Input);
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

    private void StageCodexAsyncChoice(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: string option } button || _workspace is not { } workspace ||
            button.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(panel => panel.Classes.Contains("codexAsyncQuestion"))
                ?.DataContext is not CodexAsyncQuestionCard card) return;
        args.Handled = true;
        if (workspace.TryStageCodexAsyncChoice(card, option) && TopLevel.GetTopLevel(this) is MainWindow window)
            window.FindControl<Composer>("ChatComposer")?.FocusEditorAtEnd();
    }
}
