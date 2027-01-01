using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar : UserControl
{
    internal (double Left, double Width, double GlyphSize) FooterSettingsSlot =>
        (SidebarFooter.Padding.Left, SidebarSettingsButton.Width, SidebarSettingsGlyph.Width);

    private void CaptureNewConversationRelease(object? sender, PointerReleasedEventArgs args)
    {
        if (!ReferenceEquals(sender, NewConversationButton) || args.InitialPressMouseButton != MouseButton.Left ||
            args.Source is not Visual source || !source.GetSelfAndVisualAncestors().Contains(NewConversationButton)) return;
        _newConversationRelease = args;
        // A release that does not produce a Click must not affect keyboard or later input.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_newConversationRelease, args)) _newConversationRelease = null;
        }, DispatcherPriority.Input);
    }

    private void OpenSidebarConversationStart(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, NewConversationButton)) return;
        var preferContext = _newConversationRelease is { KeyModifiers: not KeyModifiers.None };
        _newConversationRelease = null;
        if (DataContext is MainWindowViewModel workspace && TopLevel.GetTopLevel(this) is MainWindow owner)
            owner.OpenSidebarConversationStart(workspace, preferContext);
    }

    private const double SelectionSlideMilliseconds = 140;
    private const double SelectionSlideFirstFrameMilliseconds = 1000d / 60;
    private const double SelectionSlideMaximumFrameMilliseconds = 1000d / 30;
    private PointerPressedEventArgs? _dragStart;
    private PointerReleasedEventArgs? _newConversationRelease;
    private Point _pressLocation;
    private ThreadRecord? _dragging;
    private static readonly DataFormat<string> SessionDrag = DataFormat.CreateStringApplicationFormat("libercode-session-id");

    private MainWindowViewModel? _searchWorkspace;
    private MainWindowViewModel? _routeWorkspace;
    private string? _routeActiveThreadId;
    private int _routeRevealRevision;
    private string? _waitingForRouteRow;
    private bool _routeRevealPosted;
    private bool _routeRevealAwaitingArrange;
    private int _selectionAnimation;
    private bool _deletionInFlight;
    private Rect? _selectionPosition;
    private readonly TranslateTransform _selectionOffset = new();

    public WorkspaceSidebar()
    {
        InitializeComponent();
        InitializeSidebarGroupRankDrag();
        InitializeSidebarHeadingJoin();
        DragDrop.SetAllowDrop(PinnedDragLabel, true);
        PinnedDragLabel.AddHandler(DragDrop.DragOverEvent, DragOverFirstPin);
        PinnedDragLabel.AddHandler(DragDrop.DropEvent, DropFirstPin);
        NewConversationButton.AddHandler(PointerReleasedEvent, CaptureNewConversationRelease, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => FitShelfViewports();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && IsVisible) PostPendingRouteReveal();
        };
        ShelfNotices.SizeChanged += (_, _) => FitShelfViewports();
        RunningShelfRows.SizeChanged += (_, _) => FitShelfViewports();
        SnoozedShelfRows.SizeChanged += (_, _) => FitShelfViewports();
        SettledShelfRows.SizeChanged += (_, _) => FitShelfViewports();
        SnoozedShelfHeader.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) FitShelfViewports();
        };
        FitShelfViewports();
        InitializeHostPressure();
        InitializePassiveSidebarShift();
        AddHandler(KeyDownEvent, MoveSidebarRowFocus, RoutingStrategies.Tunnel);
        RecentThreadScroll.AddHandler(PointerWheelChangedEvent, (_, _) => CancelRouteReveal(), RoutingStrategies.Tunnel);
        RecentThreadScroll.AddHandler(PointerPressedEvent, (_, _) => CancelRouteReveal(), RoutingStrategies.Tunnel);
        SelectionHighlight.RenderTransform = _selectionOffset;
        DataContextChanged += (_, _) =>
        {
            ResetPassiveSidebarShift();
            ClearActiveSettledPreview();
            _activeSettledOrigin = null;
            ClearSettledDropPreview();
            ClearPinDropPreview();
            _pinDragOrigin = null;
            StopSelectionSlide();
            BindRouteReveal(TopLevel.GetTopLevel(this) is null ? null : Workspace);
            if (_searchWorkspace is not null) _searchWorkspace.SidebarSearchFocusRequested -= FocusThreadSearch;
            _searchWorkspace = Workspace;
            if (_searchWorkspace is not null) _searchWorkspace.SidebarSearchFocusRequested += FocusThreadSearch;
            if (TopLevel.GetTopLevel(this) is not null) BindRecentSidebarSearches(Workspace);
        };
        ThreadSearchField.AddHandler(KeyDownEvent, HandleThreadSearchKey, RoutingStrategies.Tunnel);
        ThreadSearchField.TextChanged += (_, _) => ThreadSearchScroll.ScrollToHome();
        ThreadSearchField.GotFocus += (_, _) => RefreshRecentSidebarSearches();
    }

    private void FitShelfViewports()
    {
        // Budget for search/footer, shelf headers, paging actions and one active card.
        // Never reset to full caps just because the final snooze has woken: running
        // and settled alone can still consume all the room in a short window.
        var reserve = 304 + (SnoozedShelfHeader.IsVisible ? SnoozedShelfHeader.Height : 0);
        var available = Bounds.Height - ShelfNotices.Bounds.Height - reserve;
        var running = Math.Min(RunningShelfRows.Bounds.Height, 155);
        var snoozed = Math.Min(SnoozedShelfRows.Bounds.Height, 112);
        var settled = Math.Min(SettledShelfRows.Bounds.Height, 198);
        var needed = running + snoozed + settled;
        var minimum = Math.Min(running, 78) + Math.Min(snoozed, 37) + Math.Min(settled, 37);
        var fraction = needed <= available || needed <= minimum ? 1 :
            Math.Clamp((available - minimum) / (needed - minimum), 0, 1);

        // Shrink only viewports that need more than one row. Sparse and tall
        // layouts retain their original caps, including when no snoozes exist.
        double Cap(double measured, double row, double full) =>
            fraction >= 1 || measured <= row ? full : row + (measured - row) * fraction;
        RunningViewport.MaxHeight = Cap(running, 78, 155);
        SnoozedViewport.MaxHeight = Cap(snoozed, 37, 112);
        SettledViewport.MaxHeight = Cap(settled, 37, 198);
    }

    private bool _showSidebarShortcutBadges;
    private bool _sidebarBadgeRefreshQueued;

    private void QueueSidebarShortcutBadgeRefresh()
    {
        if (!_showSidebarShortcutBadges || _sidebarBadgeRefreshQueued) return;
        _sidebarBadgeRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sidebarBadgeRefreshQueued = false;
            if (_showSidebarShortcutBadges) ApplySidebarShortcutBadges();
        }, DispatcherPriority.Loaded);
    }

    internal void SetSidebarShortcutBadges(bool show)
    {
        if (_showSidebarShortcutBadges == show) return;
        _showSidebarShortcutBadges = show;
        ApplySidebarShortcutBadges();
    }

    private void InitializeSidebarShortcutBadge(object? sender, RoutedEventArgs args)
    {
        QueueSidebarShortcutBadgeRefresh();
    }

    private void ApplySidebarShortcutBadges()
    {
        var rows = _showSidebarShortcutBadges && IsEffectivelyVisible ? Workspace?.VisibleSidebarNavigation() : null;
        var isMac = OperatingSystem.IsMacOS();
        foreach (var button in this.GetVisualDescendants().OfType<Button>().Where(button =>
                     button.Classes.Contains("threadRow") || button.Classes.Contains("draftNavigationRow")))
        {
            var number = rows is null ? 0 : button.DataContext switch
            {
                SidebarProjectDraftRow draft => Array.FindIndex(rows, item => item.Draft?.DraftId == draft.DraftId) + 1,
                ThreadRow row => Array.FindIndex(rows, item => item.ThreadId == row.Thread.ThreadId) + 1,
                _ => 0
            };
            if (button.GetVisualDescendants().OfType<Border>().FirstOrDefault(border =>
                    border.Classes.Contains("sidebarShortcutBadge")) is not { Child: TextBlock label } badge) continue;
            var show = number is >= 1 and <= 9 && button.IsEffectivelyVisible;
            if (show) label.Text = (isMac ? "⌘" : "Ctrl+") + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            badge.IsVisible = show;
        }
    }

    private async void OpenSidebarProjectDraft(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SidebarProjectDraftRow row } && Workspace is { } workspace)
            await workspace.NavigateSidebarTargetAsync(new(null, row));
    }

    internal bool IsSearchFocused => ThreadSearchField.IsFocused;

    private void PrepareUpdateFlyout(object? sender, EventArgs e)
    {
        var workspace = Workspace;
        workspace?.CheckUpdatesOnOpen();
        AppUpdateCard.PrepareFlyout(sender, workspace);
    }

    private void BindRouteReveal(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(_routeWorkspace, workspace)) return;
        CancelRouteReveal();
        if (_routeWorkspace is not null)
        {
            _routeWorkspace.PropertyChanged -= InvalidateRouteReveal;
            _routeWorkspace.SidebarRouteRevealRequested -= QueueRouteReveal;
        }
        _routeWorkspace = workspace;
        _routeActiveThreadId = workspace?.ActiveThread?.ThreadId;
        if (workspace is null) return;
        workspace.PropertyChanged += InvalidateRouteReveal;
        workspace.SidebarRouteRevealRequested += QueueRouteReveal;
    }

    private void InvalidateRouteReveal(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.SidebarProjectDraftRows) or
            nameof(MainWindowViewModel.IsRunningSectionOpen) or nameof(MainWindowViewModel.IsSnoozedSectionOpen) or
            nameof(MainWindowViewModel.IsSettledSectionOpen) or
            nameof(MainWindowViewModel.IsSearchingThreads) or nameof(MainWindowViewModel.ActiveThread) or
            nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen))
            QueueSidebarShortcutBadgeRefresh();
        if (args.PropertyName == nameof(MainWindowViewModel.IsSearchingThreads))
            CancelRouteReveal();
        else if (args.PropertyName == nameof(MainWindowViewModel.IsSidebarOpen))
        {
            // A close cancels an older request. A new route chosen while closed
            // is retained for the next open, without moving the hidden viewport.
            if (_routeWorkspace?.IsSidebarOpen == true) PostPendingRouteReveal();
            else CancelRouteReveal();
        }
        else if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) &&
            _routeWorkspace?.ActiveThread?.ThreadId != _routeActiveThreadId)
        {
            _routeActiveThreadId = _routeWorkspace?.ActiveThread?.ThreadId;
            CancelRouteReveal();
        }
    }

    private void CancelRouteReveal()
    {
        ++_routeRevealRevision;
        _waitingForRouteRow = null;
        _routeRevealPosted = false;
        StopWaitingForRouteArrange();
    }

    private void QueueRouteReveal(string threadId)
    {
        if (_routeWorkspace is not { IsSearchingThreads: false } workspace ||
            workspace.ActiveThread?.ThreadId != threadId) return;
        CancelRouteReveal();
        _waitingForRouteRow = threadId;
        PostPendingRouteReveal();
    }

    private void PostPendingRouteReveal()
    {
        if (_routeRevealPosted || _waitingForRouteRow is null ||
            _routeWorkspace is not { IsSidebarOpen: true } || !RecentThreadScroll.IsEffectivelyVisible) return;
        _routeRevealPosted = true;
        var revision = _routeRevealRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _routeRevealRevision) return;
            _routeRevealPosted = false;
            TryRevealPendingRoute();
        }, DispatcherPriority.Loaded);
    }

    private void TryRevealPendingRoute()
    {
        if (_waitingForRouteRow is not { } threadId || _routeWorkspace is not { IsSearchingThreads: false } workspace ||
            workspace.ActiveThread?.ThreadId != threadId)
        {
            CancelRouteReveal();
            return;
        }
        if (!workspace.IsSidebarOpen || !RecentThreadScroll.IsEffectivelyVisible) return;
        if (!RecentThreadScroll.IsArrangeValid ||
            RecentThreadScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault()
                is not { IsArrangeValid: true, Bounds.Height: > 0 } viewport ||
            RecentThreadScroll.Viewport.Height <= 0)
        {
            WaitForRouteArrange();
            return;
        }
        // A committed route may precede its sidebar projection. InitializeRow
        // retries only when that exact row mounts; no timer or unrelated layout.
        if (FindSessionRow(viewport, threadId) is not { } row) return;
        if (!row.IsArrangeValid || row.Bounds.Height <= 0 ||
            row.TranslatePoint(default, viewport) is not { } top || !double.IsFinite(top.Y))
        {
            WaitForRouteArrange();
            return;
        }
        // Consume before setting the offset: its notifications cannot replay
        // this selection, even if it was already inside the viewport.
        CancelRouteReveal();
        var delta = top.Y < 0 ? top.Y : Math.Max(0, top.Y + row.Bounds.Height - viewport.Bounds.Height);
        if (Math.Abs(delta) <= 0.5) return;
        var offset = RecentThreadScroll.Offset;
        RecentThreadScroll.Offset = new Vector(offset.X, Math.Clamp(offset.Y + delta, 0, RecentThreadScroll.ScrollBarMaximum.Y));
    }

    private void WaitForRouteArrange()
    {
        if (_routeRevealAwaitingArrange) return;
        _routeRevealAwaitingArrange = true;
        RecentThreadScroll.LayoutUpdated += OnPendingRouteLayout;
    }

    private void StopWaitingForRouteArrange()
    {
        if (!_routeRevealAwaitingArrange) return;
        _routeRevealAwaitingArrange = false;
        RecentThreadScroll.LayoutUpdated -= OnPendingRouteLayout;
    }

    private void OnPendingRouteLayout(object? sender, EventArgs args)
    {
        StopWaitingForRouteArrange();
        PostPendingRouteReveal();
    }

    private MainWindowViewModel? _recentSearchObserver;

    private void BindRecentSidebarSearches(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(_recentSearchObserver, workspace)) return;
        _recentSearchObserver?.StopSidebarSearchHistoryObservation();
        _recentSearchObserver = workspace;
        if (workspace is null) return;
        workspace.StartSidebarSearchHistoryObservation();
    }

    private void RefreshRecentSidebarSearches()
    {
        if (Workspace is { } workspace) _ = workspace.RefreshRecentSidebarSearchesAsync();
    }

    private void PrepareRecentSidebarSearches(object? sender, EventArgs args) => RefreshRecentSidebarSearches();

    private void ChooseRecentSidebarSearch(object? sender, RoutedEventArgs args)
    {
        if (Workspace is not { } workspace || sender is not Button { Content: string query }) return;
        workspace.ApplyRecentSidebarSearch(query);
        SidebarRecentSearchesButton.Flyout?.Hide();
        FocusThreadSearch();
    }

    private void ClearRecentSidebarSearches(object? sender, RoutedEventArgs args)
    {
        if (Workspace is not { } workspace) return;
        SidebarRecentSearchesButton.Flyout?.Hide();
        _ = workspace.ClearRecentSidebarSearchesAsync();
        FocusThreadSearch();
    }

    private void FocusThreadSearch() =>
        Dispatcher.UIThread.Post(() => ThreadSearchField.Focus(), DispatcherPriority.Loaded);

    private void ClearThreadSearch(object? sender, RoutedEventArgs args)
    {
        Workspace?.ClearSearchCommand.Execute(null);
        ThreadSearchField.Focus();
    }

    private void MoveSidebarRowFocus(object? sender, KeyEventArgs args)
    {
        // Own only plain keys on a row itself, never its nested actions, rename editor or search box.
        if (args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.Source is not Button { IsFocused: true } current || _dragging is not null ||
            Workspace is not { IsSearchingThreads: false, IsOverlayOpen: false, IsModelPickerOpen: false } workspace) return;

        if (args.Key is Key.Left or Key.Right)
        {
            // Find the nearest rendered named group, never infer parentage from a thread ID or status.
            // The unnamed Active projection has no keyboard parent.
            var activeSectionPanel = (current as ToggleButton)?.Name == "SidebarActiveGroupDisclosure"
                ? (current.GetVisualParent() as Grid)?.GetVisualParent() as StackPanel
                : IsRow(current) ? current.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(panel =>
                    panel.Children.OfType<Grid>().Any(header => header.Name == "SidebarActiveGroupRankHeader"))
                : null;
            var activeHeader = activeSectionPanel?.Children.OfType<Grid>().Where(header => header.Name == "SidebarActiveGroupRankHeader")
                .SelectMany(header => header.Children.OfType<ToggleButton>()).FirstOrDefault(toggle =>
                toggle.Name == "SidebarActiveGroupDisclosure" && toggle.IsEffectivelyVisible &&
                toggle.IsEffectivelyEnabled && toggle.Focusable &&
                toggle.DataContext is SidebarActiveGroupSection { FoldKey: not null });
            if (activeHeader?.DataContext is SidebarActiveGroupSection section)
            {
                if (!workspace.SidebarActiveGroupSections.Any(latest => ReferenceEquals(latest, section))) return;
                var expandActive = args.Key == Key.Right;
                if (current != activeHeader && (expandActive || section.IsCollapsed || !OwnsActiveRow(current))) return;

                bool OwnsActiveRow(Button row) => row.DataContext is ThreadRow candidate &&
                    section.Rows.Any(member => ReferenceEquals(member, candidate));
                args.Handled = true;
                CancelRouteReveal();
                if (current != activeHeader)
                    activeHeader.Focus(NavigationMethod.Directional);
                else if (section.IsCollapsed == expandActive)
                    ToggleSidebarGroupDisclosure(activeHeader, args);
                else if (expandActive && activeSectionPanel!.Children.OfType<ItemsControl>().SingleOrDefault()
                    ?.GetVisualDescendants().OfType<Button>().FirstOrDefault(row => CanFocusRow(row) && OwnsActiveRow(row)) is { } activeFirst)
                {
                    activeFirst.BringIntoView();
                    activeFirst.Focus(NavigationMethod.Directional);
                }
                return;
            }

            // Pair by actual container, not thread state: a running row may be pinned outside its shelf.
            var running = current == RunningShelfHeader || IsRow(current) && RunningShelfRows.IsVisualAncestorOf(current);
            var snoozed = current == SnoozedShelfHeader || IsRow(current) && SnoozedShelfRows.IsVisualAncestorOf(current);
            if (!running && !snoozed && current != SettledShelfHeader &&
                !(IsRow(current) && SettledShelfRows.IsVisualAncestorOf(current))) return;
            var header = running ? RunningShelfHeader : snoozed ? SnoozedShelfHeader : SettledShelfHeader;
            var items = running ? RunningShelfRows : snoozed ? SnoozedShelfRows : SettledShelfRows;
            var expand = args.Key == Key.Right;
            if (current != header && expand) return;
            args.Handled = true;
            CancelRouteReveal();
            if (current != header)
                header.Focus(NavigationMethod.Directional);
            else if (header.IsChecked != expand)
            {
                if (running) workspace.IsRunningSectionOpen = expand;
                else if (snoozed) workspace.IsSnoozedSectionOpen = expand;
                else workspace.IsSettledSectionOpen = expand;
            }
            else if (expand && items.GetVisualDescendants().OfType<Button>().FirstOrDefault(CanFocusRow) is { } first)
            {
                first.BringIntoView();
                first.Focus(NavigationMethod.Directional);
            }
            return;
        }

        if (args.Key is not (Key.Up or Key.Down or Key.Home or Key.End) || !CanFocusVerticalRow(current)) return;
        var rows = this.GetVisualDescendants().OfType<Button>().Where(CanFocusVerticalRow).ToArray();
        var index = Array.IndexOf(rows, current);
        if (index < 0) return;
        var target = args.Key switch
        {
            Key.Home => rows[0],
            Key.End => rows[^1],
            Key.Up => rows[Math.Max(index - 1, 0)],
            _ => rows[Math.Min(index + 1, rows.Length - 1)]
        };
        args.Handled = true;
        CancelRouteReveal();
        target.BringIntoView();
        target.Focus(NavigationMethod.Directional);

        // Vertical navigation follows visible tree nodes, including nonempty
        // disclosure headers. Keep the narrower leaf predicate for entering a
        // group with Right; a header never becomes a child or a leaf action.
        bool CanFocusVerticalRow(Button button) => CanFocusRow(button) ||
            button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop &&
            (ReferenceEquals(button.DataContext, workspace) &&
                (ReferenceEquals(button, RunningShelfHeader) && workspace.RunningThreads.Count > 0 ||
                 ReferenceEquals(button, SnoozedShelfHeader) && workspace.SnoozedThreads.Count > 0 ||
                 ReferenceEquals(button, SettledShelfHeader) && workspace.SettledThreads.Count > 0) ||
             button is ToggleButton { Name: "SidebarActiveGroupDisclosure", DataContext: SidebarActiveGroupSection
                { Name: not null, FoldKey: not null, Rows.Count: > 0 } section } &&
             workspace.SidebarActiveGroupSections.Any(latest => ReferenceEquals(latest, section)));

        // A collapsing disclosure can still be drawn while its rows are no longer navigable.
        static bool CanFocusRow(Button button) => IsRow(button) && button.IsEffectivelyVisible &&
            button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop &&
            button.FindAncestorOfType<AnimatedDisclosure>() is not { IsExpanded: false };

        static bool IsRow(Button button) =>
            button.DataContext is ThreadRow && button.Classes.Contains("threadRow") ||
            button.DataContext is SidebarProjectDraftRow && button.Classes.Contains("draftNavigationRow");
    }

    private void HandleThreadSearchKey(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || Workspace is not { IsSearchingThreads: true } workspace ||
            ThreadSearchField.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText)))
            return;

        if (args.Key == Key.Escape)
        {
            workspace.ClearSearchCommand.Execute(null);
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
            args.Handled = workspace.OpenHighlightedSearchResult();
        else if (args.Key is Key.Up or Key.Down && workspace.MoveSearchHighlight(args.Key == Key.Up ? -1 : 1) is { } row)
        {
            ThreadSearchList.ContainerFromIndex(workspace.SearchResults.IndexOf(row))?.BringIntoView();
            args.Handled = true;
        }
    }

    private void InitializeSearchRow(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SidebarSearchRow row } button || button.Tag is true) return;
        button.Tag = true;
        SetupHover(button, row.Row);
        button.ContextRequested += RequestMenu;
    }

    private MainWindowViewModel? Workspace => DataContext as MainWindowViewModel;

    private void InitializeRow(object? sender, RoutedEventArgs args)
    {
        QueueSidebarShortcutBadgeRefresh();

        if (sender is not Button { DataContext: ThreadRow row } button) return;
        if (_waitingForRouteRow == row.Thread.ThreadId && row.IsSelected && RecentThreadScroll.IsVisualAncestorOf(button))
            PostPendingRouteReveal();
        if (button.Tag is true) return;
        button.Tag = true;
        SetupHover(button, row);
        button.ContextRequested += RequestMenu;
        button.AddHandler(PointerPressedEvent, StartDrag, RoutingStrategies.Tunnel);
        button.AddHandler(PointerMovedEvent, DragRow, RoutingStrategies.Tunnel);
        button.AddHandler(PointerReleasedEvent, FinishSidebarRowPress, RoutingStrategies.Tunnel);
        // Wake order is time-based, not a manual rank.
        if (row.SnoozedUntil is not null) return;
        DragDrop.SetAllowDrop(button, true);
        button.AddHandler(DragDrop.DragOverEvent, DragOverRow);
        button.AddHandler(DragDrop.DragLeaveEvent, (control, _) =>
        {
            if (control is Button rowButton)
            {
                ClearDropHighlight(rowButton);
                ClearSettledDropPreview(rowButton);
                ClearActiveSettledPreview(rowButton);
                ClearPinDropPreview(rowButton);
            }
        });
        button.AddHandler(DragDrop.DropEvent, DropOnRow);
    }

    private void SetupHover(Button button, ThreadRow row)
    {
        var card = new StackPanel { Spacing = 0 };
        var title = new TextBlock
        {
            Text = row.Title,
            FontSize = 12,
            LineHeight = 15,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Margin = new Thickness(0, 0, 0, 7)
        };
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PrimaryTextBrush");
        card.Children.Add(title);
        var projectIcon = new ContentControl
        {
            Content = row, ContentTemplate = (IDataTemplate)Resources["ProjectHoverBadge"]!, Width = 12, Height = 12
        };
        card.Children.Add(HoverMetadataRow(projectIcon, row.ProjectLabel));
        card.Children.Add(HoverMetadataRow("MonitorIcon", row.Thread.DeviceLabel, width: 10, height: 9));
        if (row.Branch is { } branch)
            card.Children.Add(HoverMetadataRow("BranchIcon", branch, width: 9, height: 9));
        if (row.Worktree is { } path)
            card.Children.Add(HoverMetadataRow("FolderGit2Icon", CompactHomePath(path), wrap: true));
        if (row.CheckoutMissing)
            card.Children.Add(HoverMetadataRow("CircleAlertIcon", UiText.T("会话的工作树已不存在。"),
                width: 10, height: 10, wrap: true, brushKey: "WarningBrush", iconBrushKey: "WarningBrush"));
        else if (row.HasBranchMismatch)
            card.Children.Add(HoverMetadataRow("CircleAlertIcon", UiText.T("你当前检出了另一个分支。"),
                width: 10, height: 10, wrap: true, brushKey: "WarningBrush", iconBrushKey: "WarningBrush"));
        card.Children.Add(HoverProviderRow(row));
        if (row.PreviousProviderLabel is { } previousProvider)
            card.Children.Add(HoverMetadataRow("ArrowRightLeftIcon", string.Format(UiText.T("从 {0} 切换"), previousProvider),
                width: 8, height: 9));
        if (row.TerminalStatus is { } terminalStatus)
            card.Children.Add(HoverMetadataRow("TerminalIcon", terminalStatus,
                width: 8, height: 7, iconBrushKey: "SuccessBrush"));
        if (row.PullRequestLabel is { } pullRequest)
        {
            if (card.Children[^1] is Control previous)
                previous.Margin = new Thickness(0, 0, 0, 3);
            var divider = new Border { Classes = { "rule" } };
            card.Children.Add(divider);
            var footer = HoverMetadataRow("GitPullRequestIcon", pullRequest,
                width: 9, height: 9,
                iconBrushKey: "SuccessBrush",
                brushKey: "PrimaryTextBrush");
            footer.Margin = new Thickness(0, 5, 0, 0);
            card.Children.Add(footer);
        }
        else if (card.Children[^1] is Control lastRow)
        {
            lastRow.Margin = default;
        }

        ThreadHoverCard.Attach(button, card, row.HasWideHoverCard ? 316 : 256, PlacementMode.RightEdgeAlignedTop);
    }

    private static Control HoverMetadataRow(
        string iconKey,
        string text,
        double width = 10,
        double height = 10,
        bool wrap = false,
        string brushKey = "SecondaryTextBrush",
        string iconBrushKey = "SecondaryTextBrush")
        => HoverMetadataRow(HoverIcon(iconKey, width, height, iconBrushKey), text, wrap, brushKey);

    private static Control HoverMetadataRow(Control icon, string text, bool wrap = false, string brushKey = "SecondaryTextBrush")
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("22,*"),
            MinHeight = 15,
            Margin = new Thickness(0, 0, 0, 5)
        };
        icon.Margin = new Thickness((22 - icon.Width) / 2 - 3, (15 - icon.Height) / 2, 0, 0);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(icon);
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            LineHeight = 15,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(brushKey);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        return row;
    }

    private static Control HoverProviderRow(ThreadRow row)
    {
        var provider = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("22,*"),
            MinHeight = 15,
            Margin = new Thickness(0, 0, 0, 5)
        };
        var logo = new ProviderLogo
        {
            Driver = row.Thread.Selection.Driver,
            Width = 12,
            Height = 12,
            Margin = new Thickness(2, 1.5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        provider.Children.Add(logo);
        var label = new TextBlock
        {
            Text = row.ModelLabel,
            FontSize = 12,
            LineHeight = 15,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("SecondaryTextBrush");
        Grid.SetColumn(label, 1);
        provider.Children.Add(label);
        return provider;
    }

    private static SymbolIcon HoverIcon(
        string key,
        double width,
        double height,
        string brushKey)
    {
        var icon = new SymbolIcon
        {
            IconKey = key,
            Width = width,
            Height = height,
            StrokeThickness = 1.05,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension(brushKey);
        return icon;
    }

    private static string CompactHomePath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && path.StartsWith(home, StringComparison.Ordinal)
            ? $"~{path[home.Length..]}"
            : path;
    }

    private sealed record SidebarRenameGesture(MainWindowViewModel Owner, string ThreadId, IPointer Pointer)
    {
        internal Task<(bool Accepted, long Visit)>? Selection;
        internal Point DoublePressPoint;
        internal bool FirstReleased;
        internal bool DoublePressed;
        internal long DoubleVisit;
    }

    private SidebarRenameGesture? _sidebarRenameGesture;

    private async Task<(bool Accepted, long Visit)> SelectSidebarRowForGestureAsync(MainWindowViewModel workspace, ThreadRow row)
    {
        var accepted = await workspace.SelectSidebarThread(row);
        return (accepted, workspace.ComposerDraftVisit);
    }

    private async void OpenThread(object? sender, RoutedEventArgs args)
    {
        if (_dragging is not null || sender is not Button { DataContext: ThreadRow row } target || Workspace is not { } workspace)
            return;

        Task<(bool Accepted, long Visit)> Select()
        {
            var selection = SelectSidebarRowForGestureAsync(workspace, row);
            if (_sidebarRenameGesture is { FirstReleased: true, DoublePressed: false } gesture && ReferenceEquals(gesture.Owner, workspace) &&
                gesture.ThreadId == row.Thread.ThreadId && gesture.Selection is null)
                gesture.Selection = selection;
            return selection;
        }

        if (!row.IsSelected && !row.IsBatchSelected && !DesktopWindowChrome.PrefersReducedMotion() &&
            target.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
            FindSessionRow(viewport, workspace.ActiveThread?.ThreadId) is { } previous &&
            (_selectionPosition ?? SelectionBounds(previous)) is { } origin &&
            SelectionBounds(viewport) is { } clip && clip.Intersects(origin))
        {
            // Selection rebuilds the row controls. Keep one background visible through layout.
            var revision = ++_selectionAnimation;
            SelectionLayer.Clip = new RectangleGeometry(clip);
            PositionHighlight(origin);
            SelectionHighlight.Opacity = 1;
            Classes.Set("selectionSliding", true);
            if (!(await Select()).Accepted)
            {
                if (revision == _selectionAnimation) StopSelectionSlide();
                return;
            }
            Dispatcher.UIThread.Post(() => SlideSelection(row.Thread.ThreadId, origin, viewport, revision),
                DispatcherPriority.Loaded);
            return;
        }

        StopSelectionSlide();
        await Select();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindRouteReveal(Workspace);
        BindRecentSidebarSearches(Workspace);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_activeSettledOrigin is not null)
        {
            ClearActiveSettledPreview();
            _activeSettledOrigin = null;
            _rowDrag = null;
        }
        // The native platform loop can outlast detach and remount of this same
        // sidebar. An Active-to-empty-pin grant belongs only to its visual visit.
        if (_firstPinDrag is not null)
        {
            _firstPinDrag = null;
            _rowDrag = null;
            _dragStart = null;
            _draftPress = null;
            PinnedDragLabel.IsVisible = false;
        }
        // Native transport can complete after this same sidebar is remounted.
        // An old Settled press/receipt must not survive a visual visit.
        if (_dragging?.IsSettled == true || _draftPress is { } press &&
            press.Owner.VisibleSettledThreads.Any(row => row.Thread.ThreadId == press.Source))
        {
            ClearSettledDropPreview();
            _pinDragOrigin = null;
            _rowDrag = null;
            _dragStart = null;
            _draftPress = null;
        }
        ResetPassiveSidebarShift();
        _sidebarRenameGesture = null;
        BindRouteReveal(null);
        StopSelectionSlide();
        BindRecentSidebarSearches(null);
        base.OnDetachedFromVisualTree(e);
    }

    private static Button? FindSessionRow(ScrollContentPresenter viewport, string? threadId) => threadId is null ? null
        : viewport.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == threadId);

    private Rect? SelectionBounds(Visual? visual) => visual?.TranslatePoint(default, SelectionLayer) is { } position
        ? new Rect(position, visual.Bounds.Size) : null;

    private void SlideSelection(string threadId, Rect origin, ScrollContentPresenter viewport, int revision)
    {
        if (revision != _selectionAnimation) return;
        if (Workspace?.ActiveThread?.ThreadId != threadId ||
            FindSessionRow(viewport, threadId) is not { } target || TopLevel.GetTopLevel(this) is not { } root ||
            SelectionBounds(target) is not { } destination || SelectionBounds(viewport) is not { } clip ||
            origin == destination || !clip.Intersects(origin) || !clip.Intersects(destination))
        {
            StopSelectionSlide();
            return;
        }

        SelectionLayer.Clip = new RectangleGeometry(clip);
        // Move as soon as the new row is arranged. Time spent laying out the
        // conversation before the first animation frame must not consume the slide.
        var elapsed = SelectionSlideFirstFrameMilliseconds;
        PositionAt(elapsed / SelectionSlideMilliseconds);
        TimeSpan? previousFrame = null;
        root.RequestAnimationFrame(Advance);

        void Advance(TimeSpan frameTime)
        {
            if (revision != _selectionAnimation) return;
            if (Workspace?.ActiveThread?.ThreadId != threadId || !target.IsEffectivelyVisible ||
                SelectionBounds(target) != destination || SelectionBounds(viewport) != clip)
            {
                StopSelectionSlide();
                return;
            }
            // Keep the slide visible even when subsequent transcript frames are slow.
            if (previousFrame is { } previous)
                elapsed += Math.Min((frameTime - previous).TotalMilliseconds, SelectionSlideMaximumFrameMilliseconds);
            previousFrame = frameTime;
            if (elapsed >= SelectionSlideMilliseconds)
            {
                StopSelectionSlide();
                return;
            }

            PositionAt(elapsed / SelectionSlideMilliseconds);
            root.RequestAnimationFrame(Advance);
        }

        void PositionAt(double fraction)
        {
            var progress = 1 - Math.Pow(1 - fraction, 3);
            double Interpolate(double a, double b) => a + (b - a) * progress;
            PositionHighlight(new Rect(Interpolate(origin.X, destination.X), Interpolate(origin.Y, destination.Y),
                Interpolate(origin.Width, destination.Width), Interpolate(origin.Height, destination.Height)));
        }
    }

    private void PositionHighlight(Rect rect)
    {
        _selectionPosition = rect;
        _selectionOffset.X = rect.X;
        _selectionOffset.Y = rect.Y;
        SelectionHighlight.Width = rect.Width;
        SelectionHighlight.Height = rect.Height;
    }

    private void StopSelectionSlide()
    {
        _selectionAnimation++;
        Classes.Set("selectionSliding", false);
        _selectionPosition = null;
        SelectionHighlight.Opacity = 0;
    }

    private void RestoreParkedRow(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is not Button { DataContext: ThreadRow row, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            Workspace is not { IsSearchingThreads: false } workspace || !button.IsAttachedToVisualTree() ||
            button.FindAncestorOfType<AnimatedDisclosure>() is not { IsExpanded: true } disclosure ||
            !ReferenceEquals(disclosure.DataContext, row)) return;
        if (row.SnoozedUntil is not null)
        {
            if (SnoozedShelfRows.IsVisualAncestorOf(button)) workspace.WakeSidebarRow(row);
        }
        else if (SettledShelfRows.IsVisualAncestorOf(button) && workspace.VisibleSettledThreads.Any(item => ReferenceEquals(item, row)))
            workspace.ReopenSidebarThread(row);
    }

    private void UnpinRow(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ThreadRow row })
        {
            Workspace?.SetPinned(row.Thread, false);
            args.Handled = true;
        }
    }

    private void SettleRow(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ThreadRow row })
        {
            _ = Workspace?.ParkSidebarThreadAsync(row.Thread);
            args.Handled = true;
        }
    }

    private void SnoozeRow(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ThreadRow row } button || Workspace is not { } workspace)
            return;
        args.Handled = true;
        var thread = row.Thread;
        if (!row.CanOfferSnooze || !workspace.IsCurrentSidebarSnoozeSource(thread)) return;
        var question = workspace.CaptureSidebarQuestionSnooze(thread);
        if (row.IsRunning && question is null) return;
        var menu = new ContextMenu();
        var parent = button.GetVisualAncestors().OfType<Button>().FirstOrDefault(item => item.Classes.Contains("threadRow"));
        parent?.Classes.Add("snoozeOpen");
        menu.Closed += (_, _) => parent?.Classes.Remove("snoozeOpen");
        bool Owns() => StillOwnsSingleSnooze(workspace, button, row, row);
        AddSnoozePresets(menu, workspace, button, Owns, question ?? (until => _ = workspace.ParkSidebarThreadAsync(thread, until)),
            manage: true, single: question is null ? thread : null);
        Add(menu, "自定义…", () => ChooseSnooze(thread, question));
        menu.Open(button);
    }

    private static bool EligiblePointerRename(ThreadRow row) =>
        !row.IsBatchSelected && !row.IsRunning && !row.Thread.IsSettled && row.SnoozedUntil is null;

    private void FinishSidebarRowPress(object? sender, PointerReleasedEventArgs args)
    {
        _dragStart = null;
        _draftPress = null;
        if (_sidebarRenameGesture is { DoublePressed: false } first &&
            ReferenceEquals(args.Pointer, first.Pointer))
        {
            first.FirstReleased = args.InitialPressMouseButton == MouseButton.Left &&
                args.KeyModifiers == KeyModifiers.None &&
                sender is Button { DataContext: ThreadRow firstRow } firstButton &&
                firstRow.Thread.ThreadId == first.ThreadId && new Rect(firstButton.Bounds.Size).Contains(args.GetPosition(firstButton));
            if (!first.FirstReleased) _sidebarRenameGesture = null;
            return;
        }
        if (_sidebarRenameGesture is not { DoublePressed: true } gesture ||
            !ReferenceEquals(args.Pointer, gesture.Pointer))
            return;

        _sidebarRenameGesture = null;
        args.Handled = true;
        if (ReferenceEquals(args.Pointer.Captured, sender)) args.Pointer.Capture(null);
        var delta = args.GetPosition(this) - gesture.DoublePressPoint;
        if (args.KeyModifiers != KeyModifiers.None || args.InitialPressMouseButton != MouseButton.Left ||
            Math.Abs(delta.X) + Math.Abs(delta.Y) >= 7 || _dragging is not null ||
            sender is not Button { DataContext: ThreadRow row } button || row.Thread.ThreadId != gesture.ThreadId ||
            !new Rect(button.Bounds.Size).Contains(args.GetPosition(button)) || !EligiblePointerRename(row))
            return;

        // No continuation across any future input or draft transition: the
        // first guarded selection already finished before the second press.
        if (!this.IsAttachedToVisualTree() || !ReferenceEquals(Workspace, gesture.Owner) ||
            gesture.Owner.ComposerDraftVisit != gesture.DoubleVisit ||
            gesture.Owner.ActiveThread?.ThreadId != gesture.ThreadId || gesture.Owner.IsOverlayOpen ||
            gesture.Owner.IsSettingsOpen || gesture.Owner.IsModelPickerOpen || !button.IsEffectivelyVisible ||
            !button.IsEffectivelyEnabled || !this.IsVisualAncestorOf(button))
            return;
        BeginRename(button, row);
    }

    private void StartDrag(object? sender, PointerPressedEventArgs args)
    {
        var preceding = _sidebarRenameGesture;
        _sidebarRenameGesture = null;
        if (sender is not Button { DataContext: ThreadRow row } button ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        // Row actions (pin / snooze / settle) sit inside the row button; their
        // presses must not start a row drag or toggle batch selection.
        if (args.Source is Visual source &&
            source.FindAncestorOfType<Button>(includeSelf: true) is { } pressed &&
            pressed != button)
        {
            ObserveOwnSidebarInput();
            return;
        }
        if (DropsPassivelyShiftedPress(args, row)) return;
        if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0)
        {
            if (Workspace is { } workspace) MarkSessionRow(workspace, button, row, args.KeyModifiers);
            args.Handled = true;
            return;
        }

        if (Workspace is { } pointerOwner && _dragging is null && args.KeyModifiers == KeyModifiers.None &&
            args.Pointer.Type == PointerType.Mouse && EligiblePointerRename(row))
        {
            if (args.ClickCount == 1 && pointerOwner.ActiveThread?.ThreadId != row.Thread.ThreadId)
                _sidebarRenameGesture = new(pointerOwner, row.Thread.ThreadId, args.Pointer);
            else if (args.ClickCount == 2 && preceding is
                    { FirstReleased: true, DoublePressed: false, Selection: { IsCompletedSuccessfully: true } awarded } &&
                ReferenceEquals(preceding.Owner, pointerOwner) && ReferenceEquals(preceding.Pointer, args.Pointer) &&
                preceding.ThreadId == row.Thread.ThreadId && pointerOwner.ActiveThread?.ThreadId == preceding.ThreadId &&
                awarded.Result is { Accepted: true } approval && approval.Visit == pointerOwner.ComposerDraftVisit)
            {
                preceding.DoublePressed = true;
                preceding.DoubleVisit = approval.Visit;
                preceding.DoublePressPoint = args.GetPosition(this);
                _sidebarRenameGesture = preceding;
                _dragStart = null;
                _draftPress = null;
                args.Pointer.Capture(button);
                args.Handled = true;
                return;
            }
        }

        // A platform may count nearby presses even when they land on different
        // rows. Ignore only a plain repeated press on the current conversation.
        if (args.ClickCount > 1 && args.KeyModifiers == KeyModifiers.None &&
            Workspace?.ActiveThread?.ThreadId == row.Thread.ThreadId)
        {
            _dragStart = null;
            _draftPress = null;
            args.Handled = true;
            return;
        }

        _dragStart = !row.IsRunning && row.SnoozedUntil is null &&
            (!row.Thread.IsSettled || SettledShelfRows.IsVisualAncestorOf(button)) ? args : null;
        _draftPress = _dragStart is not null && Workspace is { } owner
            ? new(owner, owner.ComposerDraftVisit, owner.ComposerContextId, row.Thread.ThreadId) : null;
        _pressLocation = args.GetPosition(this);
        // Keep move events on the source row even when the pointer crosses another
        // conversation before the system drag loop starts.
        if (_dragStart is not null)
            args.Pointer.Capture(button);
    }

    private async void DragRow(object? sender, PointerEventArgs args)
    {
        if (_dragging is not null || _dragStart is not { } start || !ReferenceEquals(start.Pointer, args.Pointer) ||
            sender is not Button { DataContext: ThreadRow row } button || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var delta = args.GetPosition(this) - _pressLocation;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7)
            return;

        _sidebarRenameGesture = null;
        _dragStart = null;
        var press = _draftPress;
        _draftPress = null;
        _dragging = row.Thread;
        args.Pointer.Capture(null);
        // A settled drag uses the existing hit layout; the pin label would insert a real row.
        _activeSettledOrigin = press?.Matches(Workspace, row.Thread.ThreadId) == true
            ? press.Owner.CaptureActiveSettledDrag(row) : null;
        PinnedDragLabel.IsVisible = !row.Thread.IsSettled && _activeSettledOrigin is null;
        ToolTip.SetIsOpen(button, false);
        button.Classes.Add("dragging");
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(SessionDrag, row.Thread.ThreadId));
        try
        {
            if (press is null || !ReferenceEquals(Workspace, press.Owner) || press.Source != row.Thread.ThreadId) return;
            _pinDragOrigin = press.Owner.CapturePinDrag(row);
            _firstPinDrag = _activeSettledOrigin is null && press.Matches(Workspace, row.Thread.ThreadId)
                ? press.Owner.CaptureFirstSidebarPin(row) : null;
            if (row.Thread.IsSettled && _pinDragOrigin is null) return;
            var token = !row.Thread.IsSettled && press.Context is not null && press.Matches(Workspace, row.Thread.ThreadId) &&
                press.Owner.DraftThreadReference(row.Thread) is not null ? Guid.NewGuid().ToString("N") : null;
            var pinToken = _pinDragOrigin is null && _firstPinDrag is null ? null : Guid.NewGuid().ToString("N");
            _rowDrag = new(press, token, pinToken);
            if (press.Matches(Workspace, row.Thread.ThreadId))
                CaptureSidebarHeadingJoin(button, row);
            if (token is not null) transfer.Add(DataTransferItem.Create(DraftGrantFormat, token));
            if (pinToken is not null) transfer.Add(DataTransferItem.Create(PinDropGrantFormat, pinToken));
            if (SessionDragTransport is { } transport) await transport(start, transfer, DragDropEffects.Move);
            else
            {
                try { await DragDrop.DoDragDropAsync(start, transfer, DragDropEffects.Move); }
                catch (Exception error) when (error is InvalidOperationException or NotSupportedException or OperationCanceledException)
                {
                    // A cancelled or unavailable platform drag does not authorize a later drop.
                }
            }
        }
        finally
        {
            ClearActiveSettledPreview();
            _activeSettledOrigin = null;
            ClearSettledDropPreview();
            ClearPinDropPreview();
            _pinDragOrigin = null;
            _firstPinDrag = null;
            ClearSidebarHeadingJoin();
            _rowDrag = null;
            _dragging = null;
            PinnedDragLabel.IsVisible = false;
            button.Classes.Remove("dragging");
        }
    }

    private void DragOverRow(object? sender, DragEventArgs args)
    {
        if (sender is not Button { DataContext: ThreadRow row } button)
            return;
        var source = ResolveRowDrop(args.DataTransfer, consume: false);
        var after = args.GetPosition(button).Y >= button.Bounds.Height / 2;
        ClearDropHighlight(button);
        args.Handled = true;
        if (IsGroupedActiveRankDrop(Workspace, row, source))
        {
            ClearActiveSettledPreview();
            ClearSettledDropPreview();
            ClearPinDropPreview();
            args.DragEffects = DragDropEffects.None;
            return;
        }
        if (row.Thread.IsSettled && SettledShelfRows.IsVisualAncestorOf(button) && source is { IsSettled: false, IsPinned: false })
        {
            ClearSettledDropPreview();
            ClearPinDropPreview();
            args.DragEffects = TryPreviewActiveToSettled(button, row, source, after)
                ? DragDropEffects.Move : DragDropEffects.None;
            return;
        }
        ClearActiveSettledPreview();
        if (source is { IsSettled: true })
        {
            ClearPinDropPreview();
            args.DragEffects = ReferenceEquals(button.DataContext, row) && TryShowSettledDropPreview(button, row, source, after)
                ? DragDropEffects.Move : DragDropEffects.None;
            return;
        }
        ClearSettledDropPreview();
        if (source is { IsPinned: true } && !row.Thread.IsPinned)
        {
            args.DragEffects = ReferenceEquals(button.DataContext, row) && TryShowPinDropPreview(button, row, source, after)
                ? DragDropEffects.Move : DragDropEffects.None;
            return;
        }
        ClearPinDropPreview();
        var canMove = source is not null && ReferenceEquals(button.DataContext, row) &&
            Workspace?.CanMoveThread(source, row.Thread) == true;
        args.DragEffects = canMove ? DragDropEffects.Move : DragDropEffects.None;
        if (canMove) button.Classes.Add(after ? "drag-after" : "drag-before");
    }

    private static void ClearDropHighlight(Button button)
    {
        button.Classes.Remove("drag-after");
        button.Classes.Remove("drag-before");
    }

    private void DropOnRow(object? sender, DragEventArgs args)
    {
        if (sender is not Button { DataContext: ThreadRow row } button)
            return;
        ClearDropHighlight(button);
        var after = args.GetPosition(button).Y >= button.Bounds.Height / 2;
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        var preview = _pinDropPreview;
        var settled = _settledDropPreview;
        var activeSettled = _activeSettledPreview;
        ClearActiveSettledPreview();
        ClearSettledDropPreview();
        ClearPinDropPreview();
        if (ResolveRowDrop(args.DataTransfer, consume: true) is not { } source || !ReferenceEquals(button.DataContext, row) ||
            IsGroupedActiveRankDrop(Workspace, row, source))
            return;
        if (!source.IsSettled && !source.IsPinned && row.Thread.IsSettled && SettledShelfRows.IsVisualAncestorOf(button))
        {
            if (activeSettled is not null && ReferenceEquals(activeSettled.Target, button) &&
                ReferenceEquals(activeSettled.Placement.Target, row) && activeSettled.Placement.After == after &&
                ReferenceEquals(activeSettled.Placement.Origin, _activeSettledOrigin) &&
                ReferenceEquals(activeSettled.Placement.Origin.Source.Thread, source) &&
                button.IsAttachedToVisualTree() && button.IsEffectivelyVisible &&
                Workspace?.CommitActiveToSettled(activeSettled.Placement) == true)
                args.DragEffects = DragDropEffects.Move;
            return;
        }
        if (source.IsSettled)
        {
            if (settled is not null && ReferenceEquals(settled.Target, button) &&
                button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && RecentThreadScroll.IsVisualAncestorOf(button) &&
                ReferenceEquals(settled.Placement.Target, row) && settled.Placement.After == after &&
                ReferenceEquals(settled.Placement.Origin.Source.Thread, source) &&
                Workspace?.CommitPinToActive(settled.Placement) == true)
                args.DragEffects = DragDropEffects.Move;
            return;
        }
        if (source.IsPinned && !row.Thread.IsPinned)
        {
            if (preview is not null && ReferenceEquals(preview.Target, button) &&
                ReferenceEquals(preview.Placement.Target, row) && preview.Placement.After == after &&
                ReferenceEquals(preview.Placement.Origin.Source.Thread, source) &&
                Workspace?.CommitPinToActive(preview.Placement) == true)
                args.DragEffects = DragDropEffects.Move;
            return;
        }
        if (Workspace?.MoveThread(source, row.Thread, after) == true)
            args.DragEffects = DragDropEffects.Move;
    }

    private void RequestMenu(object? sender, ContextRequestedEventArgs args)
    {
        _sidebarActiveGroupMenuEpoch++;
        if (sender is not Button button || Workspace is not { } workspace)
            return;
        var row = button.DataContext switch
        {
            ThreadRow session => session,
            SidebarSearchRow result => result.Row,
            _ => null
        };
        if (row is null) return;
        var originalMenuContext = button.DataContext;
        ToolTip.SetIsOpen(button, false);
        var thread = row.Thread;
        var pointerRequest = args.TryGetPosition(button, out _);
        var menu = new ContextMenu { Placement = pointerRequest ? PlacementMode.Pointer : PlacementMode.Bottom };
        BindThreadMenuSpaceActivation(menu);
        var batch = workspace.SelectedThreads.ToArray();
        if (batch.Length > 1 && batch.Any(item => item.ThreadId == thread.ThreadId))
        {
            if (workspace.CaptureSidebarBulkUnpin(batch) is { } unpin)
            {
                var context = button.DataContext;
                Add(menu, "批量取消置顶", () =>
                {
                    if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, context))
                        unpin();
                }).Name = "SidebarBulkUnpin";
            }
            if (workspace.CaptureBulkSnooze(batch) is { } apply)
            {
                var snooze = Add(menu, "暂缓");
                var context = button.DataContext;
                AddSnoozePresets(snooze, workspace, button, () =>
                    ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                    button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, context), apply, manage: false);
            }
            if (workspace.CaptureSidebarBulkSettle(batch) is { } settle)
            {
                var context = button.DataContext;
                Add(menu, "收尾", () =>
                {
                    if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, context))
                        settle();
                });
            }
            else
                Add(menu, "收尾", () => { foreach (var item in batch) workspace.SetSettled(item, true); });
            Add(menu, "撤销收尾", () => { foreach (var item in batch) workspace.SetSettled(item, false); });
            Add(menu, "归档", () => ConfirmArchive(batch), batch.All(item => !MainWindowViewModel.IsRunning(item)));
            Add(menu, "删除", () => ConfirmDeletion(workspace, button, batch));
        }
        else
        {
            // Imported conversation snapshots can be inspected, but their
            // existing lifecycle menu entries must not publish write clicks.
            // Preserve the ordinary native menu and unrelated read actions.
            var canOperateLifecycle = workspace.CanWriteMainConversation;
            MenuItem AddLifecycle(ItemsControl target, string label, Action? action = null, bool enabled = true) =>
                Add(target, label, canOperateLifecycle ? action : null, canOperateLifecycle && enabled);

            if (workspace.ActiveThread is { } source && workspace.CanSendToConversation(thread))
                Add(menu, "发送消息到此会话…", () => SendThreadMessage(workspace, source, thread));
            if (row.Branch is { } branch)
                Add(menu, "在此分支中新建会话", () =>
                {
                    workspace.SelectThreadCommand.Execute(thread);
                    workspace.OpenNewThreadCommand.Execute(null);
                    workspace.NewThreadBranch = branch;
                });
            AddLifecycle(menu, thread.IsPinned ? "取消置顶" : "置顶", () => workspace.SetPinned(thread, !thread.IsPinned));
            if (thread.IsSettled)
            {
                var context = button.DataContext;
                AddLifecycle(menu, "撤销收尾", () =>
                {
                    if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, context))
                        workspace.ReopenSidebarThread(row);
                });
            }
            else AddLifecycle(menu, "收尾", () => _ = workspace.ParkSidebarThreadAsync(thread));
            if (workspace.IsSnoozed(thread))
            {
                var wake = workspace.CaptureSidebarWake(row);
                AddLifecycle(menu, "唤醒会话", () =>
                {
                    if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, originalMenuContext))
                        wake?.Invoke();
                }, wake is not null).Name = "SidebarWakeThread";
            }
            else if (row.CanOfferSnooze && workspace.IsCurrentSidebarSnoozeSource(thread))
            {
                var question = workspace.CaptureSidebarQuestionSnooze(thread);
                if (!row.IsRunning || question is not null)
                {
                    var snooze = AddLifecycle(menu, "暂缓");
                    var context = button.DataContext;
                    AddSnoozePresets(snooze, workspace, button, () => StillOwnsSingleSnooze(workspace, button, context, row),
                        question ?? (until => _ = workspace.ParkSidebarThreadAsync(thread, until)),
                        manage: true, single: question is null ? thread : null, canOperate: canOperateLifecycle);
                    AddLifecycle(snooze, "自定义…", () => ChooseSnooze(thread, question));
                }
            }

            menu.Items.Add(new Separator());
            AddLifecycle(menu, "重命名", () => BeginRename(button, row), button.DataContext is ThreadRow);
            AddThreadTagMenu(menu, workspace, thread);
            AddThreadGoalMenu(menu, workspace, thread);
            AddSidebarActiveGroupMenu(menu, workspace, button, row);
            AddLifecycle(menu, "重新生成标题", () => workspace.RenameThread(thread,
                thread.Turns.FirstOrDefault()?.UserMessage.Split('\n')[0] ?? thread.Title), thread.Turns.Count > 0);
            if (!row.IsRunning && thread.Status == ThreadStatus.Completed)
                Add(menu, "标记为未读", () => workspace.MarkUnread(thread));
            AddProjectFilterMenu(menu, workspace, thread);
            var enableAutoSettle = workspace.CaptureSidebarAutoSettle(row, true);
            var disableAutoSettle = workspace.CaptureSidebarAutoSettle(row, false);
            var auto = AddLifecycle(menu, "自动收尾", enabled: enableAutoSettle is not null || disableAutoSettle is not null);
            AddLifecycle(auto, "启用", () =>
            {
                if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                    button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, originalMenuContext))
                    enableAutoSettle?.Invoke();
            }, enableAutoSettle is not null);
            AddLifecycle(auto, "停用", () =>
            {
                if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                    button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, originalMenuContext))
                    disableAutoSettle?.Invoke();
            }, disableAutoSettle is not null);
            var copy = Add(menu, "复制");
            if (ReferenceEquals(button.DataContext, originalMenuContext) &&
                TopLevel.GetTopLevel(this) is { } owner &&
                ReferenceEquals(TopLevel.GetTopLevel(button), owner) &&
                workspace.ResolveSidebarThreadCopyPath(row) is { } copyPath)
            {
                Add(copy, "路径", () =>
                {
                    if (ReferenceEquals(Workspace, workspace) && button.IsAttachedToVisualTree() &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, originalMenuContext) &&
                        ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
                        ReferenceEquals(TopLevel.GetTopLevel(button), owner) &&
                        workspace.ResolveSidebarThreadCopyPath(row) == copyPath)
                        Copy(copyPath);
                });
            }
            if (row.Branch is { } copyBranch)
                Add(copy, "分支", () => Copy(copyBranch));
            Add(copy, "会话", () => Copy(string.Join("\n\n", thread.Turns.Select(turn => $"{turn.UserMessage}\n{turn.AssistantMarkdown}"))));
            Add(copy, "会话 ID", () => Copy(thread.ThreadId));
            AddReviewedTranscriptMenu(menu, workspace, button, row);
            if (!row.CheckoutMissing && workspace.ThreadFolderPromotionAction(thread) is { } promotionAction)
                Add(menu, promotionAction, () => workspace.PromoteThreadFolder(thread));
            Add(menu, "项目设置", () => workspace.OpenProjectSettings(row.Project));
            menu.Items.Add(new Separator());
            AddLifecycle(menu, "归档", () => ConfirmArchive([thread]), !row.IsRunning);
            AddLifecycle(menu, "删除", () => ConfirmDeletion(workspace, button, [thread]));
        }
        args.Handled = true;
        menu.Open(button);
        if (!pointerRequest)
            menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled)?.Focus();
    }

    private static void BindThreadMenuSpaceActivation(ContextMenu menu)
    {
        MenuItem? armed = null;
        menu.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key != Key.Space || key.KeyModifiers != KeyModifiers.None ||
                key.Source is not MenuItem { IsEffectivelyEnabled: true, HasSubMenu: false } item)
                return;
            armed = item;
            key.Handled = true;
        }, RoutingStrategies.Tunnel);
        menu.AddHandler(KeyUpEvent, (_, key) =>
        {
            if (key.Key != Key.Space || armed is not { } item) return;
            armed = null;
            key.Handled = true;
            if (key.KeyModifiers != KeyModifiers.None || !menu.IsOpen ||
                !ReferenceEquals(key.Source, item) || !item.IsEffectivelyEnabled)
                return;
            menu.Close();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) => armed = null;
    }

    private async void SendThreadMessage(MainWindowViewModel workspace, ThreadRecord source, ThreadRecord target)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            await PreviewDialog.SendThreadMessageAsync(owner, UiText.T(target.Title),
                text => workspace.SendToConversation(source, target, text));
    }

    private static MenuItem Add(ItemsControl menu, string label, Action? action = null, bool enabled = true)
    {
        var item = new MenuItem { Header = UiText.T(label), IsEnabled = enabled };
        if (action is not null)
            item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    private async void Copy(string value)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(value);
    }

    private static void BeginRename(Button button, ThreadRow row)
    {
        if (button.Parent is not Grid parent || parent.Children.OfType<TextBox>().FirstOrDefault() is not { } input)
            return;
        input.Text = row.Title;
        input.IsVisible = true;
        input.Focus();
        input.SelectAll();
    }

    private void RenameKey(object? sender, KeyEventArgs args)
    {
        if (sender is not TextBox { DataContext: ThreadRow row } input || args.Key is not (Key.Enter or Key.Escape))
            return;
        if (args.Key == Key.Enter && input.Text is { } title)
            Workspace?.RenameThread(row.Thread, title);
        input.IsVisible = false;
        args.Handled = true;
    }

    private void EndRename(object? sender, RoutedEventArgs args)
    {
        if (sender is TextBox input)
            input.IsVisible = false;
    }

    private async void ConfirmArchive(IReadOnlyList<ThreadRecord> threads)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && Workspace is { } workspace &&
            await PreviewDialog.ConfirmAsync(owner, "归档所选会话？", "归档") && ReferenceEquals(Workspace, workspace))
            workspace.ArchiveSidebarThreads(threads);
    }

    private async void ConfirmDeletion(MainWindowViewModel workspace, Button invoker, IReadOnlyList<ThreadRecord> threads)
    {
        // The overlay releases its own pending confirmation before restoring
        // focus and resuming this continuation. Keep the native sidebar intent
        // owned until the existing deletion finishes, not merely until the
        // dialog closes. Reentrant menu actions cannot replace that intent.
        if (_deletionInFlight || !ReferenceEquals(Workspace, workspace) ||
            TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        _deletionInFlight = true;
        try
        {
            if (await owner.ConfirmConversationDeletionAsync(threads, invoker) && ReferenceEquals(Workspace, workspace))
                workspace.RemoveThreads(threads, archive: false);
        }
        finally { _deletionInFlight = false; }
    }

    private async void ChooseSnooze(ThreadRecord thread, Action<DateTimeOffset>? question)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && Workspace is { } workspace &&
            await PreviewDialog.AskThreadSnoozeAsync(owner) is { } until &&
            ReferenceEquals(Workspace, workspace) && until > DateTimeOffset.UtcNow)
        {
            if (question is not null) question(until);
            else if (workspace.IsCurrentSidebarSnoozeSource(thread))
                await workspace.ParkSidebarThreadAsync(thread, until);
        }
    }
}
