using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Controls;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class PullRequestSummaryCommentView : UserControl
{
    private PullRequestCommentItem? _comment;
    private bool _expanded = true;
    private string? _excerpt;
    private MainWindowViewModel? _draftWorkspace;
    private long _draftMountRevision;
    private sealed record DraftGesture(MainWindowViewModel Workspace,
        MainWindowViewModel.PrIssueCommentDraftScope Scope, PullRequestCommentItem Comment,
        RightPanelTabs Panel, MainWindow Window, long Revision, IPointer? Pointer, Key? Key);
    private DraftGesture? _draftGesture;
    private bool _draftPointerReleased;
    private bool _draftActionRefreshQueued;
    private Key? _draftHeldKey;

    private void RetireDraftGesture()
    {
        _draftGesture = null;
        _draftPointerReleased = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateDraftWorkspace();
        RefreshDraftAction();
        QueueDraftActionRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ++_draftMountRevision;
        RetireDraftGesture();
        _draftHeldKey = null;
        SetDraftWorkspace(null);
        if (AddPrIssueCommentToDraft is { } button) button.IsVisible = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateDraftWorkspace()
    {
        var panel = this.FindAncestorOfType<RightPanelTabs>();
        SetDraftWorkspace(this.IsAttachedToVisualTree() && panel is not null &&
            TopLevel.GetTopLevel(this) is MainWindow window &&
            ReferenceEquals(window.FindControl<RightPanelTabs>("Inspector"), panel) &&
            ReferenceEquals(window.DataContext, panel.DataContext) ? panel.DataContext as MainWindowViewModel : null);
    }

    private void SetDraftWorkspace(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(workspace, _draftWorkspace)) return;
        ++_draftMountRevision;
        RetireDraftGesture();
        if (_draftWorkspace is { } previous) previous.PropertyChanged -= DraftWorkspaceChanged;
        _draftWorkspace = workspace;
        if (workspace is not null) workspace.PropertyChanged += DraftWorkspaceChanged;
    }

    private void DraftWorkspaceChanged(object? sender, PropertyChangedEventArgs change)
    {
        // Do not scan every comment on streaming text or clock notifications.
        if (change.PropertyName is nameof(MainWindowViewModel.SelectedPullRequest) or
            nameof(MainWindowViewModel.ActiveThread) or MainWindowViewModel.PrCommentDraftProjectPropertyName or
            nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.IsConversationWindowForeground) or
            nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.ActiveRightPanelTab) or
            nameof(MainWindowViewModel.IsPrSummarySubTab) or nameof(MainWindowViewModel.IsPrCommentsExpanded) or
            nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsSettingsOpen) or
            nameof(MainWindowViewModel.IsModelPickerOpen) or nameof(MainWindowViewModel.IsComposerMenuOpen) or
            nameof(MainWindowViewModel.IsCitationCommentOpen) or nameof(MainWindowViewModel.HasProviderQuestion) or
            nameof(MainWindowViewModel.HasPendingPreviewAction) or nameof(MainWindowViewModel.IsThreadFindOpen) or
            nameof(MainWindowViewModel.IsEditingQueuedPrompt) or nameof(MainWindowViewModel.IsBrowsingComposerHistory) or
            nameof(MainWindowViewModel.IsAttachmentImporting) or nameof(MainWindowViewModel.IsComposerMediaActive) or
            nameof(MainWindowViewModel.IsActiveThreadRunning) or nameof(MainWindowViewModel.IsActiveThreadSettling) or
            nameof(MainWindowViewModel.IsRightPanelMaximized) or nameof(MainWindowViewModel.IsViewingNativeAgent) or
            nameof(MainWindowViewModel.CanWriteMainConversation) or nameof(MainWindowViewModel.InspectorGitHubStatus))
        {
            ++_draftMountRevision;
            RetireDraftGesture();
            RefreshDraftAction();
            QueueDraftActionRefresh();
        }
    }

    private void RefreshDraftAction()
    {
        if (AddPrIssueCommentToDraft is { } button)
            button.IsVisible = _expanded && _comment is { } item && ReferenceEquals(item, DataContext) &&
                _draftWorkspace?.CapturePrIssueCommentDraftScope(item) is not null && MatchesRenderedLiteralComment(item);
    }

    private void QueueDraftActionRefresh()
    {
        if (_draftActionRefreshQueued) return;
        _draftActionRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _draftActionRefreshQueued = false;
            if (this.IsAttachedToVisualTree()) RefreshDraftAction();
        }, DispatcherPriority.Loaded);
    }

    // Do not hand off a raw source representation if the actual mounted
    // Markdown display normalizes or hides part of it. Plain paragraph rows
    // must reconstruct the complete bounded literal with no rich inline.
    private bool MatchesRenderedLiteralComment(PullRequestCommentItem comment)
    {
        if (!ReferenceEquals(ExpandedComment.Content, comment)) return false;
        var matchingBodies = ExpandedComment.GetVisualDescendants().OfType<MarkdownBody>()
            .Where(body => body.IsEffectivelyVisible && body.SourceText == comment.Body).Take(2).ToArray();
        if (matchingBodies is not [var markdown] || markdown.FindRows is not { Count: > 0 and <= 128 } rows)
            return false;
        var blocks = new List<string>(rows.Count);
        foreach (var block in rows)
        {
            if (!markdown.IsVisualAncestorOf(block) || !block.IsEffectivelyVisible ||
                !ReferenceEquals(block.SelectionOwner, markdown) || block.SelectionHeadingLevel != 0 ||
                block.SelectionListMarker is not null || block.Inlines?.Any(inline => inline is not Run) == true)
                return false;
            blocks.Add(block.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "");
        }
        return string.Join("\n\n", blocks) == comment.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private DraftGesture? CaptureDraftGesture(IPointer? pointer, Key? key)
    {
        if (_comment is not { } comment || _draftWorkspace is not { } workspace ||
            workspace.CapturePrIssueCommentDraftScope(comment) is not { } scope ||
            this.FindAncestorOfType<RightPanelTabs>() is not { } panel || TopLevel.GetTopLevel(this) is not MainWindow window)
            return null;
        var gesture = new DraftGesture(workspace, scope, comment, panel, window, _draftMountRevision, pointer, key);
        return OwnsDraftGesture(gesture) ? gesture : null;
    }

    private bool OwnsDraftGesture(DraftGesture gesture) =>
        gesture.Revision == _draftMountRevision && _expanded &&
        ReferenceEquals(gesture.Workspace, _draftWorkspace) &&
        ReferenceEquals(gesture.Panel.DataContext, gesture.Workspace) &&
        ReferenceEquals(gesture.Window.DataContext, gesture.Workspace) &&
        ReferenceEquals(gesture.Window.FindControl<RightPanelTabs>("Inspector"), gesture.Panel) &&
        ReferenceEquals(_comment, gesture.Comment) && ReferenceEquals(DataContext, gesture.Comment) &&
        ReferenceEquals(AddPrIssueCommentToDraft.DataContext, gesture.Comment) && AddPrIssueCommentToDraft.IsEffectivelyEnabled &&
        AddPrIssueCommentToDraft.IsEffectivelyVisible && this.IsAttachedToVisualTree() &&
        gesture.Panel.IsVisualAncestorOf(this) && this.IsVisualAncestorOf(AddPrIssueCommentToDraft) &&
        gesture.Window.IsVisible && gesture.Window.IsActive &&
        ReferenceEquals(TopLevel.GetTopLevel(this), gesture.Window) &&
        gesture.Workspace.OwnsPrIssueCommentDraftScope(gesture.Scope) && MatchesRenderedLiteralComment(gesture.Comment);

    // A focused draft-only action must never fall through to the window's
    // global primary+Enter send shortcut. Structural focus ownership is
    // sufficient to refuse sending even if the draft scope has just retired.
    internal bool OwnsFocusedDraftAction(MainWindow window, Button button) =>
        ReferenceEquals(button, AddPrIssueCommentToDraft) &&
        ReferenceEquals(window.FocusManager?.GetFocusedElement(), button) &&
        this.IsAttachedToVisualTree() && this.IsVisualAncestorOf(button) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
        this.FindAncestorOfType<RightPanelTabs>() is { } panel &&
        ReferenceEquals(panel, window.FindControl<RightPanelTabs>("Inspector"));

    private bool DraftButtonHit(DraftGesture gesture, PointerEventArgs args) =>
        gesture.Window.InputHitTest(args.GetPosition(gesture.Window)) is Visual hit &&
        (ReferenceEquals(hit, AddPrIssueCommentToDraft) || AddPrIssueCommentToDraft.IsVisualAncestorOf(hit));

    private void CaptureDraftPointerPress(object? sender, PointerPressedEventArgs args)
    {
        RetireDraftGesture();
        if (!ReferenceEquals(sender, AddPrIssueCommentToDraft) || args.Handled ||
            args.Pointer.Type != PointerType.Mouse || args.KeyModifiers != KeyModifiers.None || args.ClickCount != 1 ||
            args.GetCurrentPoint(AddPrIssueCommentToDraft).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            CaptureDraftGesture(args.Pointer, null) is not { } gesture || !DraftButtonHit(gesture, args)) return;
        _draftGesture = gesture;
    }

    private void CaptureDraftPointerRelease(object? sender, PointerReleasedEventArgs args)
    {
        if (_draftGesture is not { Pointer: { } pointer } gesture || !ReferenceEquals(pointer, args.Pointer)) return;
        if (!ReferenceEquals(sender, AddPrIssueCommentToDraft) || args.InitialPressMouseButton != MouseButton.Left ||
            args.GetCurrentPoint(AddPrIssueCommentToDraft).Properties.IsLeftButtonPressed ||
            args.KeyModifiers != KeyModifiers.None || !OwnsDraftGesture(gesture) || !DraftButtonHit(gesture, args))
        {
            RetireDraftGesture();
            return;
        }
        _draftPointerReleased = true;
        // Only the same synchronous Button Click is armed by this physical
        // release; a retained or synthetic event later has no receipt.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_draftGesture, gesture)) RetireDraftGesture();
        }, DispatcherPriority.Input);
    }

    private void LoseDraftPointerCapture(object? sender, PointerCaptureLostEventArgs args)
    {
        if (_draftGesture is { Pointer: { } pointer } && ReferenceEquals(pointer, args.Pointer) && !_draftPointerReleased)
            RetireDraftGesture();
    }

    private void CaptureDraftKeyDown(object? sender, KeyEventArgs args)
    {
        if (!ReferenceEquals(sender, AddPrIssueCommentToDraft) || args.Handled ||
            args.Key is not (Key.Enter or Key.Space)) return;
        args.Handled = true;
        if (_draftHeldKey is not null) return;
        _draftHeldKey = args.Key;
        RetireDraftGesture();
        if (args.KeyModifiers == KeyModifiers.None && AddPrIssueCommentToDraft.IsFocused)
            _draftGesture = CaptureDraftGesture(null, args.Key);
    }

    private void ConsumeDraftKeyUp(object? sender, KeyEventArgs args)
    {
        if (!ReferenceEquals(sender, AddPrIssueCommentToDraft) || _draftHeldKey != args.Key) return;
        args.Handled = true;
        _draftHeldKey = null;
        var gesture = _draftGesture;
        RetireDraftGesture();
        if (gesture is not { Pointer: null } || gesture.Key != args.Key || args.KeyModifiers != KeyModifiers.None ||
            !AddPrIssueCommentToDraft.IsFocused || !OwnsDraftGesture(gesture)) return;
        gesture.Workspace.TryAddOwnedPrIssueCommentToDraft(gesture.Scope, () => OwnsDraftGesture(gesture));
    }

    private void AddIssueCommentToDraftClick(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, AddPrIssueCommentToDraft)) return;
        args.Handled = true;
        var gesture = _draftGesture;
        var released = _draftPointerReleased;
        RetireDraftGesture();
        if (!released || gesture is not { Pointer: not null } || !OwnsDraftGesture(gesture)) return;
        gesture.Workspace.TryAddOwnedPrIssueCommentToDraft(gesture.Scope, () => OwnsDraftGesture(gesture));
    }

    public PullRequestSummaryCommentView()
    {
        InitializeComponent();
        AddPrIssueCommentToDraft.AddHandler(PointerPressedEvent, CaptureDraftPointerPress, RoutingStrategies.Tunnel);
        AddPrIssueCommentToDraft.AddHandler(PointerReleasedEvent, CaptureDraftPointerRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddPrIssueCommentToDraft.PointerCaptureLost += LoseDraftPointerCapture;
        AddPrIssueCommentToDraft.AddHandler(KeyDownEvent, CaptureDraftKeyDown, RoutingStrategies.Tunnel);
        AddPrIssueCommentToDraft.AddHandler(KeyUpEvent, ConsumeDraftKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddPrIssueCommentToDraft.LostFocus += (_, _) =>
        {
            RetireDraftGesture();
            _draftHeldKey = null;
        };
        BindComment();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        BindComment();
    }

    private void BindComment()
    {
        if (PrSummaryCommentDisclosure is null || ExpandedComment is null) return;
        if (ReferenceEquals(_comment, DataContext)) return;
        ++_draftMountRevision;
        RetireDraftGesture();
        _comment = DataContext as PullRequestCommentItem;
        UpdateDraftWorkspace();
        _expanded = true;
        _excerpt = null;
        RefreshComment();
    }

    private void ToggleComment(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, PrSummaryCommentDisclosure) ||
            _comment is not { } owner || !ReferenceEquals(owner, DataContext)) return;
        ++_draftMountRevision;
        RetireDraftGesture();
        _expanded = !_expanded;
        RefreshComment();
    }

    internal bool TryFocusCollapsedComment(PullRequestCommentItem comment)
    {
        if (_expanded || !IsEffectivelyVisible || !ReferenceEquals(_comment, comment) ||
            !ReferenceEquals(DataContext, comment) || !PrSummaryCommentDisclosure.IsEffectivelyVisible ||
            !PrSummaryCommentDisclosure.Focus(Avalonia.Input.NavigationMethod.Tab)) return false;
        PrSummaryCommentDisclosure.BringIntoView();
        return true;
    }

    private void RefreshComment()
    {
        if (_comment is not { } item)
        {
            ExpandedComment.Content = null;
            PrSummaryCommentDisclosure.IsEnabled = false;
            RefreshDraftAction();
            return;
        }
        // Supply the original record to the rich view only while expanded.
        // Collapsed excerpts are ordinary text and cannot resolve URLs or assets.
        ExpandedComment.Content = _expanded ? item : null;
        var excerpt = _expanded ? "" : (_excerpt ??= PullRequestCommentExcerpt.Create(item.Body));
        var label = _expanded ? UiText.T("收起") : excerpt.Length > 0 ? excerpt : UiText.T("展开");
        PrSummaryCommentDisclosure.Content = label;
        PrSummaryCommentDisclosure.IsEnabled = true;
        AutomationProperties.SetName(PrSummaryCommentDisclosure, label);
        RefreshDraftAction();
        QueueDraftActionRefresh();
    }
}
