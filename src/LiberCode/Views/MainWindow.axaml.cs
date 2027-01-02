using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using LiberCode.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow : Window
{
    internal void ReferenceTerminalSelection(TerminalTab terminal, (int LineStart, int LineEnd, string Text) selection)
    {
        if (ChatComposer.IsEffectivelyVisible) ChatComposer.InsertCapturedTerminalDraftReference(terminal, selection);
    }

    private void PrepareUpdateFlyout(object? sender, EventArgs e) => AppUpdateCard.PrepareFlyout(sender, _workspace);

    internal void ShowApplicationUpdateFromMenu()
    {
        if (_workspace is null || !IsVisible) return;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();

        // The native menu can open the same card even when there is no update badge.
        // Wait for AppKit's menu tracking to finish before opening an Avalonia popup.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || _workspace is not { } workspace || AppUpdatePill.Flyout is not Flyout flyout) return;
            // Starting a check changes the card's actions synchronously. Let
            // its first layout already reflect that phase before revealing it.
            if (workspace.CheckForUpdateCommand.CanExecute(null))
                workspace.CheckForUpdateCommand.Execute(null);
            if (!flyout.IsOpen)
                flyout.ShowAt(AppUpdatePill.IsVisible ? AppUpdatePill : AppUpdateToolbarAnchor);
        }, DispatcherPriority.Background);
    }

    private SettingsWindow? _settingsWindow;
    private WorkspaceCommandPalette? _commandPalette;
    private readonly NativeMenuItem? _paletteNativeMenuItem;
    private readonly NativeMenuItem? _searchNativeMenuItem;
    private readonly KeyGesture? _paletteNativeGesture;
    private readonly KeyGesture? _searchNativeGesture;
    private readonly NativeMenuItem? _newConversationNativeMenuItem;
    private readonly KeyGesture? _newConversationNativeGesture;
    private bool _newConversationShortcutHeld;
    private MainWindowViewModel? _workspace;
    private object? _pendingInspectorClose;
    private TaskCompletionSource<bool>? _conversationDeletion;
    private Control? _conversationDeletionInvoker;
    private const double LeftMinimum = 208;
    private const double RightMinimum = 360;
    private const double MainMinimum = 360;
    private const double DetailsMinimum = 1004; // 640 px chat lane + 280 px card + gaps and padding.
    private const double DetailsExtent = 292;
    private const double DraftComposerWidth = 784;
    private const double DraftCardClearance = 24;
    private readonly Dictionary<string, bool> _draftDetailsOverrides = new(StringComparer.Ordinal);
    private const double TerminalHeaderExtent = 0;
    private const double PaneAnimationMilliseconds = 220;
    private double _sidebarWidth = 256;
    private const double DefaultInspectorWidth = 540;
    private double _inspectorWidth = DefaultInspectorWidth;
    private bool _inspectorWidthIsCustom;
    private double _dragWidth;
    private double _terminalHeight = 220;
    private double _resizeStartX;
    private double _resizeStartWidth;
    private bool _sidebarResizeActive;
    private bool _inspectorResizeActive;
    private bool _sidebarResizeStartedOpen;
    private bool _inspectorResizeStartedOpen;
    private bool _resizeMoved;
    private double? _sidebarDragExtent;
    private double? _inspectorDragExtent;
    private PaneLayout _paneLayout;
    private PaneLayout _paneStart;
    private PaneLayout _paneTarget;
    private long _paneAnimationStart;
    private bool _paneFramePending;
    private bool _paneAnimating;
    private Key? _heldSidebarToggle;
    private Key? _heldThreadPanel;
    private Key? _heldPreviewAddress;
    private Key? _heldSidebarUndo;
    private bool _archiveUndoOwnsEditor;
    private string? _unpinUndoEditorToken;

    private readonly record struct PaneLayout(double Left, double Right, double InspectorHeader,
        double Details, double Terminal, double TerminalInset)
    {
        public PaneLayout Interpolate(PaneLayout target, double progress)
        {
            double Move(double start, double end) => start + (end - start) * progress;
            return new(Move(Left, target.Left), Move(Right, target.Right), Move(InspectorHeader, target.InspectorHeader),
                Move(Details, target.Details), Move(Terminal, target.Terminal), Move(TerminalInset, target.TerminalInset));
        }
    }

    private readonly bool _macSidebarShortcuts;

    public MainWindow() : this(OperatingSystem.IsMacOS()) { }

    internal MainWindow(bool macSidebarShortcuts)
    {
        _macSidebarShortcuts = macSidebarShortcuts;
        InitializeComponent();
        InitializeWorkspaceZoom();
        DetailsPopup.Closed += (_, _) =>
        {
            if (DetailsPopup.Child is ThreadDetails details) details.CancelSectionGrip();
        };
        var menuItems = NativeMenu.GetMenu(this)?.Items.OfType<NativeMenuItem>()
            .SelectMany(item => item.Menu?.Items.OfType<NativeMenuItem>() ?? []).ToArray() ?? [];
        _paletteNativeMenuItem = menuItems.FirstOrDefault(item => item.Gesture is { Key: Key.P } gesture && gesture.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift));
        _searchNativeMenuItem = menuItems.FirstOrDefault(item => item.Gesture is { Key: Key.K, KeyModifiers: KeyModifiers.Meta });
        _paletteNativeGesture = _paletteNativeMenuItem?.Gesture;
        _searchNativeGesture = _searchNativeMenuItem?.Gesture;
        _newConversationNativeMenuItem = menuItems.FirstOrDefault(item => item.Gesture is
            { Key: Key.N, KeyModifiers: KeyModifiers.Meta });
        _newConversationNativeGesture = _newConversationNativeMenuItem?.Gesture;
        WireConversationTitleRename();
        WireSidebarWindowReturn();
        WireInspectorAddMenuKeys();
        WireSidebarPullRequestsFocus();
        WireOwnedSideReplyFocus();
        WireTranscriptSelectionAction();
        ChatComposer.NavigateTimelinePage = Timeline.NavigatePageFromComposer;
        ApplyDesktopChrome(this, titleBarHeight: 44);
        SmallAppIcon.IsVisible = !DesktopWindowChrome.ButtonsOnLeft;
        _refreshZoomCaptionSpace = DesktopWindowChrome.AttachCaptionSpace(this, LeftCaptionSpace, RightCaptionSpace,
            () => WorkspaceZoomFactor);
        if (DesktopWindowChrome.LinuxButtonSide == CaptionButtonSide.Right)
        {
            // Use the footer's leading tool slot when no native caption
            // buttons reserve the left edge. Keep branding in the drag area.
            var (left, width, glyphSize) = Sidebar.FooterSettingsSlot;
            LeadingToolbarControls.Children.Remove(SidebarToggleButton);
            Grid.SetColumn(SmallAppIcon, 1);
            SidebarToggleButton.Margin = new Thickness(left, 0, 0, 0);
            SidebarToggleButton.Width = width;
            SidebarToggleButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            SidebarToggleButton.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            WindowDecorationProperties.SetElementRole(SidebarToggleButton, WindowDecorationsElementRole.User);
            if (SidebarToggleButton.Content is SymbolIcon glyph)
                glyph.Width = glyph.Height = glyphSize;
            LeadingToolbar.Children.Insert(LeadingToolbar.Children.IndexOf(SmallAppIcon), SidebarToggleButton);
        }
        if (DesktopWindowChrome.LinuxButtonSide == CaptionButtonSide.Left)
        {
            // Keep the sidebar's body divider below the toolbar when its controls need more room.
            Grid.SetRow(SidebarDivider, 1);
            Grid.SetRowSpan(SidebarDivider, 2);
        }
        // Retire the old intent before a shortcut can begin a new selection.
        AddHandler(KeyDownEvent, (_, args) =>
        {
            ++_terminalThreadNavigationInputRevision;
            ObserveSidebarShortcutHintKeyDown(args);
            ObserveInspectorReopenKeyDown(args);
            _workspace?.DismissDrawerEntry();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            ++_terminalThreadNavigationInputRevision;
            _inspectorReopenFlight = null;
            CancelSidebarShortcutHint();
            _workspace?.DismissDrawerEntry();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, HandleWorkspaceKeys, RoutingStrategies.Tunnel);
        // IME commits and text input need not be preceded by a key press.
        AddHandler(TextInputEvent, (_, _) =>
        {
            ++_terminalThreadNavigationInputRevision;
            _archiveUndoOwnsEditor = false;
            _unpinUndoEditorToken = null;
            _inspectorReopenFlight = null;
            _workspace?.DismissDrawerEntry();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == _heldSidebarUndo) _heldSidebarUndo = null;
            if (args.Key == Key.O || args.PhysicalKey == PhysicalKey.O) _newConversationShortcutHeld = false;
            _heldInspectorSplitKeys.Remove(args.PhysicalKey);
            if (args.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt)
                _heldInspectorSplitKeys.Clear();
            ReleaseInspectorReopenKey(args);
            ChatComposer.ReleaseCaptureShortcut(args);
            _heldDrawerKeys.Remove(args.Key);
            if (args.Key == _heldThreadPanel || IsSidebarPrimaryKey(args.Key)) _heldThreadPanel = null;
            if (args.Key == _heldPreviewAddress || IsSidebarPrimaryKey(args.Key)) _heldPreviewAddress = null;
            if (IsSidebarPrimaryKey(args.Key)) ReleaseSidebarShortcutHintKey(args.Key);
            if (args.Key == _heldSidebarToggle || IsSidebarPrimaryKey(args.Key)) _heldSidebarToggle = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            ++_terminalThreadNavigationInputRevision;
            _heldInspectorSplitKeys.Clear();
            _newConversationShortcutHeld = false;
            _workspace?.DismissDrawerEntry();
            CancelManualDrawerFocus();
            _heldSidebarToggle = null;
            _heldDrawerKeys.Clear();
            _heldThreadPanel = null;
            _heldPreviewAddress = null;
            _heldSidebarUndo = null;
            _inspectorReopenKey = null;
            _inspectorReopenFlight = null;
            ResetSidebarShortcutHint();
        };
        AddHandler(KeyDownEvent, HandleSidebarBatchEscape, RoutingStrategies.Bubble);
        WireInspectorComposerFocus();
        WireRemovedWorkspaceActionFocus();
        AddHandler(GotFocusEvent, (_, args) =>
        {
            if (args.Source is Visual focus && IsSidebarShortcutOwnedByTerminal(focus) || Sidebar.IsSearchFocused)
                CancelSidebarShortcutHint();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GotFocusEvent, RememberDrawerFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GotFocusEvent, DelayBackgroundAnnouncementsForFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GotFocusEvent, CancelTerminalFocusForComposerFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, CancelPendingTerminalFocusForInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, CancelPendingTerminalFocusForInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => AttachWorkspace(DataContext as MainWindowViewModel);
        Activated += (_, _) =>
        {
            RefreshNewConversationMenuGesture();
            RefreshConversationVisit();
        };
        Deactivated += (_, _) =>
        {
            CancelPendingBackgroundAnnouncements();
            _workspace?.SetConversationWindowActive(false);
        };
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
            {
                ++_titlebarHistorySurfaceRevision;
                if (!IsVisible || WindowState == WindowState.Minimized) ResetSidebarShortcutHint();
                if (!IsVisible || WindowState == WindowState.Minimized) CancelPendingBackgroundAnnouncements();
                RefreshConversationVisit();
            }
        };
        SizeChanged += (_, _) =>
        {
            if (_workspace is not null)
                UpdatePaneLayout(_workspace);
        };
        Closing += FlushInspectorOnWindowClosing;
        Closed += (_, _) =>
        {
            ResetSidebarShortcutHint();
            CancelInspectorComposerFocus();
            _pendingInspectorClose = null;
            BindSideReplyFocusOwner(null);
            CancelManualDrawerFocus();
            if (_workspace is { } closedWorkspace)
            {
                closedWorkspace.BackgroundAnnouncementRequested -= AnnounceBackgroundThread;
                closedWorkspace.ForegroundThreadActivityRequested -= AnnounceForegroundThreadActivity;
            }
            ClearForegroundThreadActivity();
            CancelPendingBackgroundAnnouncements();
            BackgroundThreadAnnouncementRegion.Clear();
            _workspace?.SetConversationWindowActive(null);
            ++_drawerFocusRevision;
            _paneAnimating = false;
            _commandPalette?.Close();
            CompleteConversationDeletion(false);
        };
    }

    private async void FlushInspectorOnWindowClosing(object? sender, WindowClosingEventArgs args)
    {
        if (args.Cancel || args.CloseReason is not (WindowCloseReason.WindowClosing or WindowCloseReason.Undefined))
            return;
        if (_pendingInspectorClose is not null)
        {
            args.Cancel = true;
            return;
        }
        if (_workspace is not { NeedsInspectorCloseFlush: true } workspace) return;

        // Exit cancels the editor's lifetime. Keep this window alive until its
        // normal close request has either saved the newest draft or failed.
        args.Cancel = true;
        var request = _pendingInspectorClose = new object();
        try
        {
            if (!await workspace.FlushInspectorForWindowCloseAsync() ||
                _pendingInspectorClose != request || _workspace != workspace || !IsVisible) return;
            _pendingInspectorClose = null;
            Close(); // Re-enter ordinary Closing with no pending edit, not a forced shutdown.
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_pendingInspectorClose == request) _pendingInspectorClose = null;
        }
    }

    internal static void ApplyDesktopChrome(Window window, double titleBarHeight = 40)
    {
        if (OperatingSystem.IsMacOS())
        {
            window.Classes.Add("macChrome");
            window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None];
            MacTitleBarInsets.AttachTrafficLightsCentering(window, titleBarHeight: titleBarHeight);
        }
        else
        {
            // macOS uses the padded bundle icon. Desktop windows use the full-bleed platform asset.
            var icon = OperatingSystem.IsWindows() ? "app_ico.ico" : "app_icon.png";
            using var stream = AssetLoader.Open(new Uri($"avares://LiberCode/Assets/Branding/{icon}"));
            window.Icon = new WindowIcon(stream);
        }

        if (DesktopWindowChrome.LinuxButtonSide is { } side)
        {
            var key = side == CaptionButtonSide.Left ? "LinuxCaptionOnLeft" : "LinuxCaptionOnRight";
            if (Application.Current?.TryFindResource(key, out var resource) == true && resource is ControlTheme theme)
                window.WindowDecorationsTheme = theme;
        }
    }

    private void AttachWorkspace(MainWindowViewModel? workspace)
    {
        if (!ReferenceEquals(_workspace, workspace)) CancelSidebarShortcutHint();
        var retiredPalette = !ReferenceEquals(_workspace, workspace) ? _commandPalette : null;
        if (_workspace is not null)
        {
            _workspace.SetConversationWindowActive(null);
            _workspace.DismissDrawerEntry();
            _workspace.DrawerVisitLeaving -= RememberOpenDrawer;
            _workspace.PropertyChanged -= WorkspaceChanged;
            _workspace.Settings.PropertyChanged -= SettingsChanged;
            _workspace.Settings.PickerShortcutsChanged -= RefreshNewConversationMenuGesture;
            CancelManualDrawerFocus();
            _workspace.DrawerFocusRequested -= RequestManualDrawerFocus;
            _workspace.CommandPaletteRequested -= OpenWorkspaceCommandPalette;
            _workspace.BackgroundAnnouncementRequested -= AnnounceBackgroundThread;
            _workspace.ForegroundThreadActivityRequested -= AnnounceForegroundThreadActivity;
            _workspace.ConfirmComposerSideChat = null;
            _workspace.PresentBlockedWorktreeLayout = null;
        }
        if (!ReferenceEquals(_workspace, workspace))
        {
            ++_titlebarHistorySurfaceRevision;
            _pendingInspectorClose = null;
            _newConversationShortcutHeld = false;
            _archiveUndoOwnsEditor = false;
            _unpinUndoEditorToken = null;
            _heldSidebarUndo = null;
            _sidebarReturn = null;
            FinishConversationTitleRename(commit: false, focusHeader: false);
            _drawerFocusByThread.Clear();
            _draftDetailsOverrides.Clear();
            _drawerFocusThread = workspace?.ActiveThread?.ThreadId;
            ++_drawerFocusRevision;
            var savedInspectorWidth = workspace?.ReadInspectorWidthPreference();
            _inspectorWidth = savedInspectorWidth ?? DefaultInspectorWidth;
            _inspectorWidthIsCustom = savedInspectorWidth is not null;
        }
        CancelPendingBackgroundAnnouncements();
        BackgroundThreadAnnouncementRegion.Clear();
        ClearForegroundThreadActivity();
        _workspace = workspace;
        retiredPalette?.Close();
        BindSideReplyFocusOwner(workspace);
        ApplyInterfaceFont(this, workspace?.Settings);
        ApplyTypography(workspace?.Settings);
        ApplyImportedCanvas(workspace?.Settings);
        RefreshPaletteMenuGestures(workspace?.Settings);
        if (workspace is null)
            return;

        workspace.DrawerVisitLeaving += RememberOpenDrawer;
        workspace.PropertyChanged += WorkspaceChanged;
        workspace.Settings.PropertyChanged += SettingsChanged;
        workspace.Settings.PickerShortcutsChanged += RefreshNewConversationMenuGesture;
        workspace.DrawerFocusRequested += RequestManualDrawerFocus;
        workspace.CommandPaletteRequested += OpenWorkspaceCommandPalette;
        workspace.BackgroundAnnouncementRequested += AnnounceBackgroundThread;
        workspace.ForegroundThreadActivityRequested += AnnounceForegroundThreadActivity;
        workspace.ConfirmComposerSideChat = _ => IsVisible && ReferenceEquals(_workspace, workspace)
            ? PreviewDialog.ConfirmAsync(this, "新建侧聊？", "发送至侧聊",
                "将创建新的侧聊，不会向当前主会话发送。", defaultAccept: false)
            : Task.FromResult(false);
        workspace.PresentBlockedWorktreeLayout = (project, token) =>
            IsVisible && IsActive && ReferenceEquals(_workspace, workspace)
                ? PreviewDialog.ShowBlockedWorktreeLayoutAsync(this, project, token)
                : Task.CompletedTask;
        UpdatePaneLayout(workspace);
        PlaceConversationStart(workspace);
        RefreshConversationVisit();
    }

    private void RefreshConversationVisit() =>
        _workspace?.SetConversationWindowActive(IsVisible && IsActive && WindowState != WindowState.Minimized);

    private void PlaceConversationStart(MainWindowViewModel workspace)
    {
        var draft = workspace.IsProjectDraftOpen;
        ConversationContent.RowDefinitions[0].Height = draft ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ConversationContent.VerticalAlignment = draft ? Avalonia.Layout.VerticalAlignment.Center : Avalonia.Layout.VerticalAlignment.Stretch;
        if (draft)
        {
            var project = workspace.DraftProject;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(workspace, _workspace) && workspace.IsNamedProjectDraft &&
                    ReferenceEquals(project, workspace.DraftProject) && !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen)
                    ChatComposer.TryFocusEditorPreservingSelection();
            }, DispatcherPriority.Loaded);
        }
    }

    internal void OpenSidebarConversationStart(MainWindowViewModel workspace, bool preferContext) =>
        OpenConversationStartWithProjectChoice(workspace, preferContext, fromSidebar: true);

    private void OpenConversationStartWithProjectChoice(MainWindowViewModel workspace, bool preferContext,
        bool fromSidebar, KeyEventArgs? openingShortcut = null)
    {
        if (!IsVisible || !ReferenceEquals(_workspace, workspace) || (fromSidebar && !workspace.IsSidebarOpen) ||
            workspace.IsOverlayOpen || workspace.IsModelPickerOpen || DeleteConversationOverlay.IsVisible) return;
        if (!preferContext && (fromSidebar || !workspace.IsStaticPreview && !workspace.IsImportedPreview) &&
            workspace.ShouldOfferSidebarProjectPicker())
        {
            var visit = workspace.ComposerDraftVisit;
            _ = ShowWorkspaceCommandPaletteAsync(project =>
            {
                if (IsVisible && ReferenceEquals(_workspace, workspace) && visit == workspace.ComposerDraftVisit &&
                    (!fromSidebar || workspace.IsSidebarOpen) && !workspace.IsModelPickerOpen &&
                    (fromSidebar || workspace.CanRouteNewConversationShortcut && !workspace.IsSettingsOpen &&
                        !workspace.IsThreadFindOpen && !workspace.IsSearchingThreads &&
                        !DeleteConversationOverlay.IsVisible && !DetailsPopup.IsOpen) &&
                    workspace.CanOpenPaletteDraft(project))
                    _ = OpenSidebarProjectStartAsync(workspace, project);
            }, openingShortcut);
            return;
        }
        if (workspace.OpenConversationStartCommand.CanExecute(null))
        {
            // The project chooser tracks its own opening key and receives the
            // release. Keep the owner latch only for a direct alternate start.
            if (openingShortcut is not null && workspace.Settings.MatchesAlternateNewConversationShortcut(openingShortcut))
                _newConversationShortcutHeld = true;
            workspace.OpenConversationStartCommand.Execute(null);
        }
    }

    private bool CanRouteConversationStartKey(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!ReferenceEquals(_workspace, workspace) || !IsActive || !IsVisible ||
            !workspace.CanRouteNewConversationShortcut || !workspace.OpenConversationStartCommand.CanExecute(null) ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsModelPickerOpen ||
            workspace.IsThreadFindOpen || workspace.IsSearchingThreads || Sidebar.IsSearchFocused ||
            workspace.IsComposerMenuOpen || workspace.IsEditingQueuedPrompt ||
            workspace.IsBrowsingComposerHistory || workspace.IsCitationCommentOpen ||
            DeleteConversationOverlay.IsVisible || DetailsPopup.IsOpen ||
            _commandPalette is { IsVisible: true } || OpenedPopups.Any(popup => popup.IsLightDismissEnabled) ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed || ChatComposer.IsModelSearchComposing ||
            WorkspaceShortcutKeys.IsAltGraphText(args)) return false;

        return CanRouteFrom(args.Source as Visual) && CanRouteFrom(FocusManager?.GetFocusedElement() as Visual);

        static bool CanRouteFrom(Visual? origin)
        {
            if (IsSidebarShortcutOwnedByTerminal(origin)) return false;
            var input = origin as TextBox ?? origin?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
            return input?.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => presenter.PreeditText is { Length: > 0 }) != true;
        }
    }

    private async Task OpenSidebarProjectStartAsync(MainWindowViewModel workspace, ProjectOption project)
    {
        if (!await workspace.OpenConversationStartForAsync(project)) return;
        var visit = workspace.ComposerDraftVisit;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && ReferenceEquals(_workspace, workspace) && visit == workspace.ComposerDraftVisit &&
                workspace.IsProjectDraftOpen && ReferenceEquals(project, workspace.DraftProject) &&
                !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen)
                ChatComposer.TryFocusEditorPreservingSelection();
        }, DispatcherPriority.Loaded);
    }

    private async Task OpenScratchConversationAsync(MainWindowViewModel workspace)
    {
        if (!await workspace.OpenScratchConversationAsync()) return;
        var visit = workspace.ComposerDraftVisit;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && ReferenceEquals(_workspace, workspace) && visit == workspace.ComposerDraftVisit &&
                workspace.IsScratchDraft && !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen)
                ChatComposer.TryFocusEditorPreservingSelection();
        }, DispatcherPriority.Loaded);
    }

    private async void OpenWorkspaceCommandPalette() => await ShowWorkspaceCommandPaletteAsync();

    private async Task ShowWorkspaceCommandPaletteAsync(Action<ProjectOption>? startChosenProject = null,
        KeyEventArgs? openingShortcut = null)
    {
        if (_workspace is not { } workspace || !IsVisible || workspace.IsOverlayOpen || workspace.IsModelPickerOpen ||
            DeleteConversationOverlay.IsVisible) return;
        var previous = FocusManager?.GetFocusedElement() as Control;
        if (previous == Terminal || previous?.GetVisualAncestors().OfType<TerminalDrawer>().Any() == true) return;
        var focusContext = workspace.ComposerContextId;
        var focusVisit = workspace.ComposerDraftVisit;
        if (_commandPalette is { } open)
        {
            open.Activate();
            return;
        }

        workspace.InvalidatePaletteFiles();
        var palette = startChosenProject is not null
            ? WorkspaceCommandPalette.ForSidebarNewConversation(workspace, startChosenProject)
            : new WorkspaceCommandPalette(workspace, workspace.LocalWorkflowDatabase is null ? null : OpenLocalWorkflow,
                () => _ = OpenScratchConversationAsync(workspace));
        if (openingShortcut is not null) palette.TrackOpeningShortcut(openingShortcut);
        _commandPalette = palette;
        WorkspacePaletteItem? selected;
        try { selected = await palette.ShowDialog<WorkspacePaletteItem?>(this); }
        finally
        {
            if (ReferenceEquals(_commandPalette, palette)) _commandPalette = null;
        }
        try
        {
            if (!IsVisible || !ReferenceEquals(_workspace, workspace) || palette.CommittedLocalProject) return;
            if (selected?.CanRun == true)
            {
                if (selected.WorkspaceFocusDirection is 1 or -1)
                {
                    CycleWorkspaceFocusAfterPalette(workspace, previous, focusContext, focusVisit,
                        selected.WorkspaceFocusDirection);
                    return;
                }
                selected.Execute();
                if (!selected.RestorePreviousFocus) return;
            }
            if (previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) previous.Focus();
        }
        finally { palette.DiscardUnclaimedFileSelection(); }
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainWindowViewModel workspace)
            return;

        if (ReferenceEquals(_workspace, workspace) &&
            args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit)
                or nameof(MainWindowViewModel.IsSidebarOpen) or nameof(MainWindowViewModel.IsSearchingThreads)
                or nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen)
                or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsComposerMenuOpen)
                or nameof(MainWindowViewModel.IsAddProjectOpen) or nameof(MainWindowViewModel.IsThreadFindOpen)
                or nameof(MainWindowViewModel.IsTerminalOpen))
            CancelSidebarShortcutHint();

        if (ReferenceEquals(_workspace, workspace) &&
            (args.PropertyName is nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen)
                or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsComposerMenuOpen)
                or nameof(MainWindowViewModel.IsViewingNativeAgent)))
            ++_titlebarHistorySurfaceRevision;

        if ((args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit) or
                nameof(MainWindowViewModel.IsProjectDraftOpen)) &&
            _foregroundThreadActivity is { } activity &&
            (activity.Thread != workspace.ActiveThread?.ThreadId || activity.Visit != workspace.ComposerDraftVisit ||
                workspace.IsProjectDraftOpen))
            ClearForegroundThreadActivity();

        if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit) or
            nameof(MainWindowViewModel.CurrentProjectActions) or nameof(MainWindowViewModel.IsProjectDraftOpen))
            RefreshNewConversationMenuGesture();

        if (ReferenceEquals(_workspace, workspace) &&
            (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit)))
            _unpinUndoEditorToken = null;
        if (args.PropertyName is nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ComposerText)
            or nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen)
            or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsComposerMenuOpen))
            _sidebarReturn = null;
        if (args.PropertyName is nameof(MainWindowViewModel.ActiveTerminal) or nameof(MainWindowViewModel.IsTerminalOpen)
            or nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen))
            CancelManualDrawerFocus();
        if (args.PropertyName is nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen)
            or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsRightPanelMaximized)
            or nameof(MainWindowViewModel.HasProviderQuestion) or nameof(MainWindowViewModel.HasPendingPreviewAction))
            workspace.DismissDrawerEntry();

        switch (args.PropertyName)
        {
            case nameof(MainWindowViewModel.HasSidebarArchiveUndo):
                if (!ReferenceEquals(_workspace, workspace)) break;
                // Raised on replacement too, even if the previous notice was still visible.
                _archiveUndoOwnsEditor = workspace.HasSidebarArchiveUndo;
                // A new claim replaces editor ownership, but dismissing an
                // older archive must not revoke a newer unpin.
                if (_archiveUndoOwnsEditor) _unpinUndoEditorToken = null;
                break;
            case nameof(MainWindowViewModel.SidebarUnpinUndoToken):
                if (!ReferenceEquals(_workspace, workspace)) break;
                _unpinUndoEditorToken = workspace.SidebarUnpinUndoToken;
                // The exact token changes on replacement; releasing it does
                // not resurrect a superseded archive's editor shortcut.
                if (_unpinUndoEditorToken is not null) _archiveUndoOwnsEditor = false;
                break;
            case nameof(MainWindowViewModel.ComposerText):
                CancelInspectorComposerFocus(); // A draft edit supersedes the captured caret, even if later undone.
                // Includes paste from a menu and dropped text, not just keyboard edits.
                _archiveUndoOwnsEditor = false;
                if (ReferenceEquals(_workspace, workspace)) _unpinUndoEditorToken = null;
                break;
            case nameof(MainWindowViewModel.IsProjectDraftOpen):
                PlaceConversationStart(workspace);
                UpdatePaneLayout(workspace);
                break;
            case nameof(MainWindowViewModel.ActiveThread):
                CancelConversationTitleRenameIfOwnerChanged(workspace);
                RestoreDrawerFocus(workspace);
                break;
            case nameof(MainWindowViewModel.IsOverlayOpen):
                if (workspace.IsOverlayOpen) CancelPendingBackgroundAnnouncements();
                RefreshConversationVisit();
                break;
            case nameof(MainWindowViewModel.IsSettingsOpen):
                if (workspace.IsSettingsOpen) CancelPendingBackgroundAnnouncements();
                ShowSettings(workspace);
                RefreshConversationVisit();
                break;
            case nameof(MainWindowViewModel.IsRightPanelOpen):
                TrackInspectorComposerFocus(workspace);
                MoveDetailsButton(workspace.IsRightPanelOpen);
                goto case nameof(MainWindowViewModel.IsSidebarOpen);
            case nameof(MainWindowViewModel.IsRightPanelMaximized):
                RefreshConversationVisit();
                goto case nameof(MainWindowViewModel.IsSidebarOpen);
            case nameof(MainWindowViewModel.IsSidebarOpen):
            case nameof(MainWindowViewModel.IsThreadDetailsOpen):
            case nameof(MainWindowViewModel.IsNamedProjectDraft):
            case nameof(MainWindowViewModel.IsTerminalOpen):
                UpdatePaneLayout(workspace, animate: true);
                break;
        }
    }

    private void MoveDetailsButton(bool split)
    {
        if (DesktopWindowChrome.PrefersReducedMotion())
            return;

        var source = split ? ClosedPanelDetailsButton : SplitPanelDetailsButton;
        var destination = split ? SplitPanelDetailsButton : ClosedPanelDetailsButton;
        if (source.TranslatePoint(default, PaneGrid) is not { } from)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!destination.IsVisible || destination.TranslatePoint(default, PaneGrid) is not { } to)
                return;
            var distance = from.X - to.X;
            if (Math.Abs(distance) < 1)
                return;

            var offset = new TranslateTransform(distance, 0);
            destination.RenderTransform = offset;
            offset.Transitions =
            [
                new DoubleTransition
                {
                    Property = TranslateTransform.XProperty,
                    Duration = TimeSpan.FromMilliseconds(160),
                    Easing = new CubicEaseOut()
                }
            ];
            offset.X = 0;
        }, DispatcherPriority.Loaded);
    }

    private static readonly ConditionalWeakTable<Window, IDisposable> DialogFonts = new();

    static MainWindow()
    {
        // WindowOpenedEvent precedes owner assignment. Show/Hide can change the owner
        // of a live window, so replace the old subscription when ownership changes.
        WindowBase.OwnerProperty.Changed.AddClassHandler<Window>(static (child, _) =>
        {
            if (child is MainWindow or SettingsWindow ||
                (child.GetType() != typeof(Window) && child.GetType().Assembly != typeof(MainWindow).Assembly)) return;
            ReleaseDialogFont(child, EventArgs.Empty);
            if (child.Owner is not Window owner) return;
            while (owner is not (MainWindow or SettingsWindow) && owner.Owner is Window parent)
                owner = parent;
            if (owner is not (MainWindow or SettingsWindow)) return;
            // Override the base Window style, but not an explicit local face.
            DialogFonts.Add(child, child.Bind(Window.FontFamilyProperty,
                owner.GetObservable(Window.FontFamilyProperty), BindingPriority.StyleTrigger));
            child.Closed += ReleaseDialogFont;
        });
    }

    private static void ReleaseDialogFont(object? sender, EventArgs args)
    {
        if (sender is not Window child || !DialogFonts.TryGetValue(child, out var binding)) return;
        child.Closed -= ReleaseDialogFont;
        DialogFonts.Remove(child);
        binding.Dispose();
    }

    internal static void ApplyInterfaceFont(Window window, SettingsViewModel? settings)
    {
        // Change only the inherited window face. Editor, code and terminal faces stay independent.
        if (settings?.InterfaceFontOverride is { } family) window.FontFamily = family;
        else window.ClearValue(Window.FontFamilyProperty);
    }

    private const string TerminalTypographyResource = "WorkspaceTerminalFontSize";

    private void ApplyTypography(SettingsViewModel? settings)
    {
        if (settings?.TypographyEnabled != true)
        {
            // Preserve the desktop's established density until the user opts in.
            ClearValue(MarkdownBody.TranscriptHeadingBaseSizeProperty);
            ClearValue(MarkdownBody.CodeBlockFontSizeProperty);
            ClearValue(MarkdownBody.CodeWordBreakProperty);
            Resources.Remove(TerminalTypographyResource);
            Resources.Remove(App.ProseTypographyResource);
            return;
        }

        var typography = settings.Typography;
        SetValue(MarkdownBody.TranscriptHeadingBaseSizeProperty, typography.BaseFontSize);
        SetValue(MarkdownBody.CodeBlockFontSizeProperty, typography.CodeFontSize);
        SetValue(MarkdownBody.CodeWordBreakProperty, typography.CodeWordBreak);
        Resources[TerminalTypographyResource] = typography.TerminalFontSize;
        Resources[App.ProseTypographyResource] = typography.BaseFontSize;
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _workspace?.Settings) &&
            args.PropertyName == nameof(SettingsViewModel.AnnounceAssistantProgress) &&
            _workspace?.Settings.AnnounceAssistantProgress == false)
            ForegroundThreadActivityRegion.Clear();
        if (args.PropertyName is nameof(SettingsViewModel.PaletteShortcutText) or nameof(SettingsViewModel.NewConversationShortcutText))
            RefreshPaletteMenuGestures(_workspace?.Settings);
        if (args.PropertyName == nameof(SettingsViewModel.ActiveImportedEditorTheme))
            ApplyImportedCanvas(_workspace?.Settings);
        if (args.PropertyName == nameof(SettingsViewModel.InterfaceFontOverride))
            ApplyInterfaceFont(this, _workspace?.Settings);
        if (args.PropertyName is nameof(SettingsViewModel.Typography) or nameof(SettingsViewModel.TypographyEnabled))
            ApplyTypography(_workspace?.Settings);
        if (sender is SettingsViewModel settings && args.PropertyName == nameof(SettingsViewModel.DeviceTheme) &&
            Application.Current is { } app)
            app.RequestedThemeVariant = App.ResolveDeviceTheme(settings.DeviceTheme);
    }

    private void RefreshPaletteMenuGestures(SettingsViewModel? settings)
    {
        if (_paletteNativeMenuItem is { } palette)
            palette.Gesture = settings?.HasCustomPaletteShortcut == true ? null : _paletteNativeGesture;
        if (_searchNativeMenuItem is { } search)
            search.Gesture = settings?.PaletteUsesSearchShortcut == true ? null : _searchNativeGesture;
        RefreshNewConversationMenuGesture();
    }

    private static bool UsesAlternateNewConversationShortcut(MainWindowViewModel workspace) =>
        workspace.Settings.HasAlternateNewConversationShortcut && !workspace.Settings.AlternateIsClaimed() &&
        !workspace.HasConfiguredProjectShortcut(SettingsViewModel.NewConversationAlternateChord());

    private void RefreshNewConversationMenuGesture()
    {
        if (_newConversationNativeMenuItem is { } conversation)
            conversation.Gesture = _workspace is { } owner && UsesAlternateNewConversationShortcut(owner)
                ? null : _newConversationNativeGesture;
    }

    private void ShowSettings(MainWindowViewModel workspace)
    {
        if (!workspace.IsSettingsOpen)
        {
            _settingsWindow?.Close();
            return;
        }
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var previousFocus = FocusManager?.GetFocusedElement() as Control;
        _settingsWindow = new SettingsWindow { DataContext = workspace.Settings };
        DesktopWindowPlacement.Prepare(_settingsWindow, DesktopWindowPlacement.Kind.Settings, this);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            workspace.IsSettingsOpen = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && ReferenceEquals(workspace, _workspace) &&
                    previousFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                    previousFocus.Focus();
            }, DispatcherPriority.Input);
        };
        _settingsWindow.Show(this);
    }

    private static string? NamedLocalDraftDetailsKey(MainWindowViewModel workspace) =>
        workspace is { ActiveThread: null, IsNamedProjectDraft: true,
            DraftProject: { IsRemote: false, IsArchived: false, Location.Length: > 0 } project }
            ? project.Id : null;

    private static bool FitsCenteredDraftCard(double conversationWidth, double cardWidth) =>
        conversationWidth >= DraftComposerWidth + 2 * (cardWidth + DraftCardClearance);

    private void UpdatePaneLayout(MainWindowViewModel workspace, bool animate = false)
    {
        var maximized = workspace.IsRightPanelOpen && workspace.IsRightPanelMaximized;
        var left = _sidebarDragExtent ?? (workspace.IsSidebarOpen ? ClampSidebarWidth(workspace, _sidebarWidth) : 0);
        var right = maximized ? Math.Max(0, WorkspaceLayoutWidth - left)
            : _inspectorDragExtent ?? (workspace.IsRightPanelOpen ? ClampInspectorWidth(left, _inspectorWidth) : 0);
        var conversationWidth = WorkspaceLayoutWidth - left - right;
        // Keep the preference while the available chat lane is too narrow for its inline card.
        // A toolbar click at this width can still open the compact details popup.
        var draftKey = NamedLocalDraftDetailsKey(workspace);
        var inlineRequested = workspace.IsThreadDetailsOpen;
        if (draftKey is not null)
        {
            inlineRequested = _draftDetailsOverrides.TryGetValue(draftKey, out var explicitOpen)
                ? explicitOpen
                : inlineRequested || FitsCenteredDraftCard(conversationWidth, DetailsExtent);
        }
        var wasInline = workspace.ShowInlineThreadDetails;
        workspace.ShowInlineThreadDetails = !maximized && inlineRequested && conversationWidth >= DetailsMinimum;
        if (!wasInline && workspace.ShowInlineThreadDetails && draftKey is not null)
            workspace.RefreshThreadDetails();
        if (conversationWidth >= DetailsMinimum || maximized)
            DetailsPopup.IsOpen = false;
        Terminal.DrawerHeight = ClampTerminalHeight(_terminalHeight);
        var target = new PaneLayout(left, right, maximized ? 0 : right,
            workspace.ShowInlineThreadDetails ? DetailsExtent : 0,
            workspace.IsTerminalOpen ? Terminal.DrawerHeight + TerminalHeaderExtent : 0,
            maximized ? 0 : right);
        UpdateResizeHandles(workspace);

        if (_paneAnimating && _paneTarget == target)
            return;

        if (!animate || !IsVisible || DesktopWindowChrome.PrefersReducedMotion() || _paneLayout == target)
        {
            _paneAnimating = false;
            _paneTarget = target;
            ApplyPaneLayout(target);
            return;
        }

        // Retarget from the dimensions already on screen, so rapid reversals never snap.
        _paneStart = _paneLayout;
        _paneTarget = target;
        _paneAnimationStart = Stopwatch.GetTimestamp();
        _paneAnimating = true;
        if (!_paneFramePending)
        {
            _paneFramePending = true;
            RequestAnimationFrame(AnimatePanes);
        }
    }

    private void AnimatePanes(TimeSpan _)
    {
        _paneFramePending = false;
        if (!_paneAnimating)
            return;

        var progress = Math.Min(1, Stopwatch.GetElapsedTime(_paneAnimationStart).TotalMilliseconds / PaneAnimationMilliseconds);
        var eased = 1 - Math.Pow(1 - progress, 3);
        ApplyPaneLayout(progress == 1 ? _paneTarget : _paneStart.Interpolate(_paneTarget, eased));
        _paneAnimating = progress < 1;
        if (_paneAnimating)
        {
            _paneFramePending = true;
            RequestAnimationFrame(AnimatePanes);
        }
    }

    private void ApplyPaneLayout(PaneLayout layout)
    {
        _paneLayout = layout;
        PaneGrid.ColumnDefinitions[0].Width = new GridLength(layout.Left);
        PaneGrid.ColumnDefinitions[2].Width = new GridLength(layout.Right);
        ConversationPane.ColumnDefinitions[1].Width = new GridLength(layout.Details);
        // Center across the whole lane only when the detail card has its own clearance.
        Grid.SetColumnSpan(ConversationContent, _workspace?.IsProjectDraftOpen == true &&
            FitsCenteredDraftCard(WorkspaceLayoutWidth - layout.Left - layout.Right, layout.Details) ? 2 : 1);
        PaneGrid.RowDefinitions[2].Height = new GridLength(layout.Terminal);
        Sidebar.IsVisible = SidebarDivider.IsVisible = layout.Left > 0;
        LeadingToolbarSurface.IsVisible = LeadingToolbarDivider.IsVisible =
            layout.Left > 0 && DesktopWindowChrome.LinuxButtonSide == CaptionButtonSide.Left;
        Inspector.IsVisible = layout.Right > 0;
        InspectorDivider.IsVisible = layout.InspectorHeader > 0;
        var showConversation = WorkspaceLayoutWidth - layout.Left - layout.Right > 0.5;
        // Check the owner at the last frame, before hiding the child clears keyboard
        // focus. A different control may have taken over since the close was requested.
        if (layout.Details == 0 && DetailsPane.IsVisible && DetailsPane.IsKeyboardFocusWithin &&
            showConversation && IsActive && _workspace is { CanWriteMainConversation: true,
                IsOverlayOpen: false, IsModelPickerOpen: false, IsAddProjectOpen: false, IsSettingsOpen: false } &&
            !DeleteConversationOverlay.IsVisible && _commandPalette is not { IsVisible: true } &&
            !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) &&
            FocusManager?.GetFocusedElement() is Visual focused && DetailsPane.IsVisualAncestorOf(focused))
            ChatComposer.TryFocusEditorPreservingSelection();
        DetailsPane.IsVisible = layout.Details > 0;
        TerminalPane.IsVisible = layout.Terminal > 0;
        ConversationPane.IsVisible = showConversation;

        // Toolbar targets keep their intrinsic width when the body columns collapse.
        LeadingToolbar.MinWidth = layout.Left;
        TrailingToolbar.MinWidth = layout.InspectorHeader;
        TerminalPane.Margin = new Thickness(0, 0, layout.TerminalInset, 0);
        TerminalGrip.Margin = new Thickness(0, -5, layout.TerminalInset, 0);

        // When the drawer extends under an expanding inspector, keep its content above the drawer.
        var drawerOverlap = layout.Right > 0 ? 1 - Math.Min(1, layout.TerminalInset / layout.Right) : 0;
        Inspector.Margin = new Thickness(0, 0, 0, layout.Terminal * drawerOverlap);
    }

    private void UpdateResizeHandles(MainWindowViewModel workspace)
    {
        SidebarResizeHandle.IsVisible = _sidebarResizeActive ? _sidebarResizeStartedOpen : workspace.IsSidebarOpen;
        SidebarRestoreHandle.IsVisible = !SidebarResizeHandle.IsVisible;
        InspectorResizeHandle.IsVisible = !workspace.IsRightPanelMaximized &&
            (_inspectorResizeActive ? _inspectorResizeStartedOpen : workspace.IsRightPanelOpen);
        InspectorRestoreHandle.IsVisible = _inspectorResizeActive ? !_inspectorResizeStartedOpen : !workspace.IsRightPanelOpen;
        TerminalGrip.IsVisible = workspace.IsTerminalOpen;
    }

    private double ClampSidebarWidth(MainWindowViewModel workspace, double width)
    {
        var reservedRight = workspace.IsRightPanelOpen && !workspace.IsRightPanelMaximized ? RightMinimum : 0;
        return Math.Clamp(width, LeftMinimum, Math.Max(LeftMinimum, WorkspaceLayoutWidth - reservedRight - MainMinimum));
    }

    private double ClampInspectorWidth(double sidebarWidth, double width)
    {
        var available = WorkspaceLayoutWidth - sidebarWidth;
        return Math.Clamp(width, RightMinimum, Math.Max(RightMinimum, Math.Min(WorkspaceLayoutWidth * 0.7, available - MainMinimum)));
    }

    private double ClampTerminalHeight(double height) => Math.Clamp(height, 120, Math.Max(120, WorkspaceLayoutHeight - 250));

    private void BeginSidebarResize(object? sender, PointerPressedEventArgs args)
    {
        if (_sidebarResizeActive || _inspectorResizeActive || _workspace is not { } workspace ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _sidebarResizeActive = true;
        _resizeMoved = false;
        _sidebarResizeStartedOpen = workspace.IsSidebarOpen;
        _resizeStartX = args.GetPosition(PaneGrid).X;
        _resizeStartWidth = _paneLayout.Left;
        _sidebarDragExtent = _resizeStartWidth;
        UpdatePaneLayout(workspace);
        if (sender is Avalonia.Input.IInputElement handle)
            args.Pointer.Capture(handle);
        args.Handled = true;
    }

    private void ResizeInspectorFromKeyboard(object? sender, KeyEventArgs args)
    {
        if (args.Handled || (args.KeyModifiers & ~KeyModifiers.Shift) != 0 ||
            args.Key is not (Key.Left or Key.Right or Key.Home or Key.End) ||
            !ReferenceEquals(sender, InspectorResizeHandle) ||
            !ReferenceEquals(args.Source, InspectorResizeHandle) ||
            !InspectorResizeHandle.IsFocused || !ReferenceEquals(FocusManager?.GetFocusedElement(), InspectorResizeHandle) ||
            !InspectorResizeHandle.IsEffectivelyVisible || !InspectorResizeHandle.IsEffectivelyEnabled ||
            !InspectorResizeHandle.IsAttachedToVisualTree() || TopLevel.GetTopLevel(InspectorResizeHandle) != this ||
            _pendingInspectorClose is not null || _sidebarResizeActive || _inspectorResizeActive || _terminalResizeActive ||
            _paneAnimating || !IsActive || !IsVisible ||
            _workspace is not { IsRightPanelOpen: true, IsRightPanelMaximized: false,
                IsInspectorWidthPreferenceHostOpen: true } workspace ||
            !ReferenceEquals(DataContext, workspace) || !ReferenceEquals(Inspector.DataContext, workspace) ||
            !CanCycleWorkspaceFocusOwner(workspace) || workspace.IsAddProjectOpen ||
            DeleteConversationOverlay.IsVisible || !workspace.IsLocalShortcutUnclaimed(args) ||
            workspace.Settings.MatchesThreadPanelShortcut(args))
            return;

        // Resize the visible pane, not an earlier preference which may be
        // temporarily clipped by the current window. Match the web separator's
        // physical direction and 16-unit step, using the same bounds as dragging.
        var current = ClampInspectorWidth(_paneLayout.Left, _paneLayout.Right);
        var requested = args.Key switch
        {
            Key.Left => current + 16,
            Key.Right => current - 16,
            Key.Home => RightMinimum,
            _ => double.MaxValue
        };
        var next = ClampInspectorWidth(_paneLayout.Left, requested);
        args.Handled = true;
        if (next == current) return;
        _inspectorWidth = next;
        _inspectorWidthIsCustom = true;
        workspace.WriteInspectorWidthPreference(next);
        UpdatePaneLayout(workspace);
    }

    private void BeginInspectorResize(object? sender, PointerPressedEventArgs args)
    {
        if (_sidebarResizeActive || _inspectorResizeActive || _workspace is not { IsRightPanelMaximized: false } workspace ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _inspectorResizeActive = true;
        _resizeMoved = false;
        _inspectorResizeStartedOpen = workspace.IsRightPanelOpen;
        _resizeStartX = args.GetPosition(PaneGrid).X;
        _resizeStartWidth = _paneLayout.Right;
        _inspectorDragExtent = _resizeStartWidth;
        UpdatePaneLayout(workspace);
        if (sender is Avalonia.Input.IInputElement handle)
            args.Pointer.Capture(handle);
        args.Handled = true;
    }

    private void ResizeSidebar(object? sender, PointerEventArgs args)
    {
        if (!_sidebarResizeActive || _workspace is not { } workspace)
            return;

        var delta = args.GetPosition(PaneGrid).X - _resizeStartX;
        if (Math.Abs(delta) > 2)
            _resizeMoved = true;
        if (_resizeMoved)
        {
            _dragWidth = _resizeStartWidth + delta;
            // Below one quarter of the readable width, animate the pane shut while retaining capture.
            var collapses = _sidebarResizeStartedOpen && _dragWidth < LeftMinimum / 4;
            var recovers = _sidebarResizeStartedOpen && _sidebarDragExtent == 0;
            if (_dragWidth >= LeftMinimum / 4)
                _sidebarWidth = ClampSidebarWidth(workspace, _dragWidth);
            _sidebarDragExtent = collapses ? 0 : _dragWidth >= LeftMinimum / 4 ? _sidebarWidth : Math.Max(0, _dragWidth);
            UpdatePaneLayout(workspace, animate: collapses || recovers);
        }
        args.Handled = true;
    }

    private void ResizeInspector(object? sender, PointerEventArgs args)
    {
        if (!_inspectorResizeActive ||
            _workspace is not { IsRightPanelMaximized: false } workspace)
            return;

        var delta = args.GetPosition(PaneGrid).X - _resizeStartX;
        if (Math.Abs(delta) > 2)
            _resizeMoved = true;
        if (_resizeMoved)
        {
            _dragWidth = _resizeStartWidth - delta;
            var collapses = _inspectorResizeStartedOpen && _dragWidth < RightMinimum / 4;
            var recovers = _inspectorResizeStartedOpen && _inspectorDragExtent == 0;
            // Preview the drag, not a preference change. Capture can be lost,
            // or the final gesture can turn out to be a collapse.
            _inspectorDragExtent = collapses ? 0 : _dragWidth >= RightMinimum / 4
                ? ClampInspectorWidth(_paneLayout.Left, _dragWidth) : Math.Max(0, _dragWidth);
            UpdatePaneLayout(workspace, animate: collapses || recovers);
        }
        args.Handled = true;
    }

    private void FinishSidebarResize(object? sender, PointerReleasedEventArgs args)
    {
        if (!_sidebarResizeActive || _workspace is not { } workspace)
            return;

        _sidebarResizeActive = false;
        _sidebarDragExtent = null;
        args.Pointer.Capture(null);

        if (!_sidebarResizeStartedOpen)
        {
            // The collapsed edge is both a restore affordance and a drag target.
            _sidebarWidth = ClampSidebarWidth(workspace, _resizeMoved ? _dragWidth : 256);
            workspace.IsSidebarOpen = true;
        }
        else if (_resizeMoved && _dragWidth < LeftMinimum / 4)
        {
            workspace.IsSidebarOpen = false;
        }
        UpdatePaneLayout(workspace, animate: true);
        args.Handled = true;
    }

    private void FinishInspectorResize(object? sender, PointerReleasedEventArgs args)
    {
        if (!_inspectorResizeActive || _workspace is not { } workspace)
            return;

        _inspectorResizeActive = false;
        _inspectorDragExtent = null;
        args.Pointer.Capture(null);

        if (!_inspectorResizeStartedOpen)
        {
            if (_resizeMoved && _dragWidth >= RightMinimum / 4)
                CommitInspectorWidth(workspace);
            else if (!_inspectorWidthIsCustom)
                _inspectorWidth = 450;
            workspace.IsRightPanelOpen = true;
        }
        else if (_resizeMoved && _dragWidth < RightMinimum / 4)
        {
            workspace.IsRightPanelOpen = false;
        }
        else if (_resizeMoved)
        {
            CommitInspectorWidth(workspace);
        }
        UpdatePaneLayout(workspace, animate: true);
        args.Handled = true;
    }

    private void CommitInspectorWidth(MainWindowViewModel workspace)
    {
        _inspectorWidth = ClampInspectorWidth(_paneLayout.Left, _dragWidth);
        _inspectorWidthIsCustom = true;
        workspace.WriteInspectorWidthPreference(_inspectorWidth);
    }

    private void CancelSidebarResize(object? sender, PointerCaptureLostEventArgs args)
    {
        if (!_sidebarResizeActive || _workspace is not { } workspace)
            return;
        _sidebarResizeActive = false;
        _sidebarDragExtent = null;
        UpdatePaneLayout(workspace, animate: true);
    }

    private void CancelInspectorResize(object? sender, PointerCaptureLostEventArgs args)
    {
        if (!_inspectorResizeActive || _workspace is not { } workspace)
            return;
        _inspectorResizeActive = false;
        _inspectorDragExtent = null;
        UpdatePaneLayout(workspace, animate: true);
    }

    private bool _terminalResizeActive;
    private double _terminalResizeStartY;
    private double _terminalResizeStartHeight;

    private void BeginTerminalResize(object? sender, PointerPressedEventArgs args)
    {
        if (_workspace is null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _terminalResizeActive = true;
        _terminalResizeStartY = args.GetPosition(PaneGrid).Y;
        _terminalResizeStartHeight = _paneLayout.Terminal - TerminalHeaderExtent;
        args.Pointer.Capture(TerminalGrip);
        args.Handled = true;
    }

    private void MoveTerminalResize(object? sender, PointerEventArgs args)
    {
        if (!_terminalResizeActive || _workspace is not { } workspace)
            return;
        var deltaY = args.GetPosition(PaneGrid).Y - _terminalResizeStartY;
        _terminalHeight = ClampTerminalHeight(_terminalResizeStartHeight - deltaY);
        UpdatePaneLayout(workspace);
        args.Handled = true;
    }

    private void EndTerminalResize(object? sender, RoutedEventArgs args)
    {
        if (!_terminalResizeActive) return;
        _terminalResizeActive = false;
        if (args is PointerReleasedEventArgs released)
            released.Pointer.Capture(null);
    }

    internal void ToggleDetails(object? sender, RoutedEventArgs args)
    {
        if (_workspace is not { } workspace || sender is not Button button)
            return;
        workspace.RefreshThreadDetails();
        var available = WorkspaceLayoutWidth - _paneTarget.Left - _paneTarget.Right;
        if (available >= DetailsMinimum)
        {
            if (NamedLocalDraftDetailsKey(workspace) is { } draftKey)
            {
                _draftDetailsOverrides[draftKey] = !workspace.ShowInlineThreadDetails;
                UpdatePaneLayout(workspace, animate: true);
            }
            else workspace.ToggleThreadDetailsCommand.Execute(null);
            return;
        }

        DetailsPopup.PlacementTarget = button;
        DetailsPopup.IsOpen = !DetailsPopup.IsOpen;
    }

    internal static void MoveTitleBar(Window window, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            return;
        // ElementRole="TitleBar" 已处理原生双击缩放/最大化，仅在单击时启动拖拽以避免竞态还原
        if (args.ClickCount == 1)
        {
            window.BeginMoveDrag(args);
            args.Handled = true;
        }
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) => MoveTitleBar(this, args);

    private async void OpenInspectorPanelFromMenu(object? sender, RoutedEventArgs args)
    {
        AddPanelButton.Flyout?.Hide();
        if (sender is not Button { Tag: string panelId } || DataContext is not MainWindowViewModel workspace) return;
        if (panelId == "ReopenClosed")
            await workspace.ReopenClosedInspectorTabAsync();
        else
        {
            var entry = CaptureExplicitSideReplyEntry(workspace, panelId);
            if (await workspace.SelectInspectorTabFromUserAsync(panelId))
                RequestFocusAfterSideReplyEntry(workspace, entry);
        }
    }

    private async void HandleInspectorTabPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control { DataContext: InspectorTab tab } || DataContext is not MainWindowViewModel workspace)
            return;
        if (args.Source is Visual v && (v is Button || v.GetVisualAncestors().OfType<Button>().Any()))
            return;

        var props = args.GetCurrentPoint(this).Properties;
        if (props.IsMiddleButtonPressed)
        {
            workspace.CloseInspectorTabCommand.Execute(tab);
            args.Handled = true;
        }
        else if (props.IsLeftButtonPressed)
        {
            args.Handled = true;
            var entry = CaptureExplicitSideReplyEntry(workspace, tab.Id);
            if (await workspace.SelectInspectorTabFromUserAsync(tab.Id))
                RequestFocusAfterSideReplyEntry(workspace, entry);
        }
    }
    private long _titlebarHistorySurfaceRevision;
    private async void PreviousThread(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) await StepThreadHistoryAsync(button, -1);
    }

    private async void NextThread(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) await StepThreadHistoryAsync(button, 1);
    }

    private async Task StepThreadHistoryAsync(Button button, int direction)
    {
        if (_workspace is not { } workspace) return;
        var inputRevision = _terminalThreadNavigationInputRevision;
        var surfaceRevision = _titlebarHistorySurfaceRevision;
        if (!CanNavigate()) return;
        try { await workspace.NavigateThreadVisitAsync(direction, CanNavigate); }
        catch (OperationCanceledException) { }

        bool CanNavigate() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            inputRevision == _terminalThreadNavigationInputRevision && surfaceRevision == _titlebarHistorySurfaceRevision &&
            TopLevel.GetTopLevel(button) == this && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            IsActive && IsVisible && !workspace.IsOverlayOpen && !workspace.IsSettingsOpen &&
            !workspace.IsModelPickerOpen && !workspace.IsComposerMenuOpen &&
            !DetailsPopup.IsOpen && !DeleteConversationOverlay.IsVisible && _conversationTitleEdit is null &&
            _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);
    }

    internal Task<bool> ConfirmConversationDeletionAsync(IReadOnlyList<ThreadRecord> threads, Control invoker)
    {
        if (_conversationDeletion is not null || threads.Count == 0)
            return Task.FromResult(false);

        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _conversationDeletion = confirmation;
        _conversationDeletionInvoker = invoker;
        var single = threads.Count == 1;
        DeleteConversationTitle.Text = single ? UiText.T("删除会话？") : string.Format(UiText.T("删除 {0} 个会话？"), threads.Count);
        DeleteConversationName.Text = single ? UiText.T(threads[0].Title) : null;
        DeleteConversationName.IsVisible = !string.IsNullOrWhiteSpace(DeleteConversationName.Text);
        DeleteConversationHint.Text = UiText.T("会话及其消息将被永久删除，无法撤销。") +
            (_workspace is { IsStaticPreview: false } ? Environment.NewLine +
                UiText.T("仍绑定所选会话的本机定时任务也将被删除。") : "");
        if (_workspace?.ConversationWorktreeDeletionHint(threads) is { } worktreeHint)
            DeleteConversationHint.Text += Environment.NewLine + worktreeHint;
        DeleteConversationOverlay.IsVisible = true;
        CancelConversationDeletionButton.Focus();
        Dispatcher.UIThread.Post(() =>
        {
            // The context menu may restore its own focus as it finishes closing.
            if (_conversationDeletion == confirmation && !DeleteConversationOverlay.IsKeyboardFocusWithin)
                CancelConversationDeletionButton.Focus();
        }, DispatcherPriority.Loaded);
        return confirmation.Task;
    }

    private void CancelConversationDeletion(object? sender, RoutedEventArgs args) => CompleteConversationDeletion(false);

    private void AcceptConversationDeletion(object? sender, RoutedEventArgs args) => CompleteConversationDeletion(true);

    private void CompleteConversationDeletion(bool confirmed)
    {
        if (_conversationDeletion is not { } confirmation)
            return;

        _conversationDeletion = null;
        DeleteConversationOverlay.IsVisible = false;
        if (IsVisible)
            _conversationDeletionInvoker?.Focus();
        _conversationDeletionInvoker = null;
        confirmation.TrySetResult(confirmed);
    }

    private void HandleSidebarBatchEscape(object? sender, KeyEventArgs args)
    {
        // Handle only a plain, otherwise unclaimed Escape in the conversation/its sidebar.
        // Child editors, terminals, search, and transient windows retain their own routing.
        if (args.Handled || args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
            _workspace is not { ActiveThread: not null, IsBatchSelection: true } workspace ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsAddProjectOpen ||
            workspace.IsModelPickerOpen || workspace.IsThreadFindOpen || Sidebar.IsSearchFocused ||
            DeleteConversationOverlay.IsVisible || DetailsPopup.IsOpen || _commandPalette is { IsVisible: true } ||
            !ConversationPane.IsEffectivelyVisible || args.Source is not Visual origin ||
            !(origin == Sidebar || Sidebar.IsVisualAncestorOf(origin) ||
              origin == ConversationPane || ConversationPane.IsVisualAncestorOf(origin)))
            return;

        var input = origin as TextBox ?? origin.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        if (input is not null && (!ChatComposer.IsVisualAncestorOf(input) || input.Name != "MessageInput" ||
            input.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 })))
            return;

        args.Handled = workspace.TryClearSidebarBatchSelection();
    }

    private bool TryUndoVisibleArchive(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!workspace.HasSidebarArchiveUndo || !workspace.IsSidebarOpen || !Sidebar.IsEffectivelyVisible ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsThreadFindOpen ||
            workspace.IsComposerMenuOpen || workspace.IsSearchingThreads || Sidebar.IsSearchFocused ||
            DetailsPopup.IsOpen || _commandPalette is { IsVisible: true } || args.Source is not Visual source ||
            IsSidebarShortcutOwnedByTerminal(source) || !WorkspaceShortcutKeys.MatchesPrimary(args, "z")) return false;
        // Never borrow source editors, inline renames, search boxes or other input surfaces.
        var input = source as TextBox ?? source.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        if (input is not null)
        {
            if (!_archiveUndoOwnsEditor || input.Name != "MessageInput" || !ChatComposer.IsVisualAncestorOf(input) ||
                !input.IsKeyboardFocusWithin) return false;
        }
        else if (!Sidebar.IsVisualAncestorOf(source) && !ChatComposer.IsVisualAncestorOf(source) &&
            !Timeline.IsVisualAncestorOf(source)) return false;
        if (Sidebar.FindControl<Button>("SidebarUndoArchive") is not { IsEffectivelyVisible: true,
            IsEffectivelyEnabled: true } undo || !ReferenceEquals(undo.Command, workspace.UndoSidebarArchiveCommand) ||
            !workspace.UndoSidebarArchiveCommand.CanExecute(null)) return false;

        // Reuse the original durable claim and selection guards; never synthesize a click.
        _heldSidebarUndo = args.Key;
        args.Handled = true;
        workspace.UndoSidebarArchiveCommand.Execute(null);
        return true;
    }

    // Only the main editor may borrow an Unpin shortcut. Its explicit
    // sidebar action and the existing archive routing remain independent.
    private bool TryUndoVisibleUnpin(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (args.Handled || args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            !WorkspaceShortcutKeys.MatchesPrimary(args, "z") || !IsActive || !IsVisible ||
            !ReferenceEquals(_workspace, workspace) || !ReferenceEquals(DataContext, workspace) ||
            !ReferenceEquals(ChatComposer.DataContext, workspace) || !ReferenceEquals(Sidebar.DataContext, workspace) ||
            _unpinUndoEditorToken is not { } token || workspace.SidebarUnpinUndoToken != token ||
            !workspace.HasSidebarUnpinUndo || !workspace.IsSidebarOpen || !Sidebar.IsEffectivelyVisible ||
            !workspace.CanWriteMainConversation || workspace.IsProjectDraftOpen || workspace.IsEditingQueuedPrompt ||
            workspace.IsStaticPreview || workspace.IsImportedPreview || workspace.IsBatchSelection ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsAddProjectOpen ||
            workspace.IsModelPickerOpen || workspace.IsThreadFindOpen || workspace.IsComposerMenuOpen ||
            workspace.IsCitationCommentOpen || workspace.IsSearchingThreads || Sidebar.IsSearchFocused ||
            _conversationTitleEdit is not null || DeleteConversationOverlay.IsVisible || DetailsPopup.IsOpen ||
            _commandPalette is { IsVisible: true } || OpenedPopups.Any(popup => popup.IsLightDismissEnabled) ||
            !workspace.IsLocalShortcutUnclaimed(args) || args.Source is not Visual source ||
            IsSidebarShortcutOwnedByTerminal(source))
            return false;
        var input = source as TextBox ?? source.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        if (input is not { IsFocused: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true, IsReadOnly: false } ||
            !ReferenceEquals(input, ChatComposer.FindControl<TextBox>("MessageInput")) ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), input) ||
            input.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return false;
        if (Sidebar.FindControl<Button>("SidebarUndoUnpin") is not { IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true } undo || undo.Bounds.Height <= 0 ||
            !ReferenceEquals(undo.Command, workspace.UndoSidebarUnpinCommand) ||
            undo.CommandParameter is not string buttonToken || buttonToken != token ||
            !workspace.UndoSidebarUnpinCommand.CanExecute(token))
            return false;

        // Command still checks the original durable token, exact state and
        // monotonic expiry; a held repeat never spills into editor Undo.
        _heldSidebarUndo = args.Key;
        args.Handled = true;
        workspace.UndoSidebarUnpinCommand.Execute(token);
        return true;
    }

    private bool TryCancelMainDictationOnEscape(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (args.Handled || args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
            !IsActive || !IsVisible || workspace.IsStaticPreview || workspace.IsImportedPreview ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen ||
            workspace.IsAddProjectOpen || workspace.IsModelPickerOpen || workspace.IsComposerMenuOpen ||
            workspace.IsCitationCommentOpen || DetailsPopup.IsOpen || DeleteConversationOverlay.IsVisible ||
            _commandPalette is { IsVisible: true } || OpenedPopups.Any(popup => popup.IsLightDismissEnabled) ||
            args.Source is not Visual source || IsSidebarShortcutOwnedByTerminal(source))
            return false;

        // Ordinary main conversation controls and sidebar search are not
        // another recording editor. Do not take Escape from a side pane.
        var main = ConversationPane.IsEffectivelyVisible &&
            (ReferenceEquals(ConversationPane, source) || ConversationPane.IsVisualAncestorOf(source));
        var sidebar = Sidebar.IsEffectivelyVisible &&
            (ReferenceEquals(Sidebar, source) || Sidebar.IsVisualAncestorOf(source));
        if (!main && !sidebar) return false;

        var input = source as TextBox ?? source.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        if (input?.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }) == true ||
            !workspace.TryCancelOwnedVoiceRecordingFromShortcut())
            return false;

        args.Handled = true;
        return true;
    }

    private readonly HashSet<PhysicalKey> _heldInspectorSplitKeys = [];

    private void HandleWorkspaceKeys(object? sender, KeyEventArgs args)
    {
        if (args.Handled)
            return;

        if (DeleteConversationOverlay.IsVisible)
        {
            if (args.Key == Key.Escape)
            {
                CompleteConversationDeletion(false);
                args.Handled = true;
            }
            else if (!DeleteConversationOverlay.IsKeyboardFocusWithin)
            {
                CancelConversationDeletionButton.Focus();
                args.Handled = true;
            }
            return;
        }

        if (_workspace is not { } workspace)
            return;

        // Private PR text never submits a review or the AI composer.
        if (args.Key == Key.Enter && args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            Inspector.OwnsPrivatePrDraftKeyFocus(args.Source, FocusManager?.GetFocusedElement(), out var privatePrPreedit))
        {
            if (!privatePrPreedit) args.Handled = true;
            return;
        }

        // The setup list action is navigation, never composer send. Its
        // focused primary-Enter must not fall through this tunneling router
        // to the global SendPrompt command before the button sees the key.
        if (args.Key == Key.Enter && args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            args.Source is ProviderSetupListButton { Name: "MainProviderSetupAction" } setup &&
            ReferenceEquals(FocusManager?.GetFocusedElement(), setup) &&
            ReferenceEquals(ChatComposer.FindControl<ProviderSetupListButton>("MainProviderSetupAction"), setup) &&
            ChatComposer.IsAttachedToVisualTree() && ChatComposer.IsVisualAncestorOf(setup) &&
            ReferenceEquals(TopLevel.GetTopLevel(setup), this))
        {
            args.Handled = true;
            return;
        }

        if (_newConversationShortcutHeld && workspace.Settings.MatchesAlternateNewConversationShortcut(args))
        {
            args.Handled = true;
            return;
        }

        var previewAddress = workspace.IsRightPanelOpen && workspace.IsPreviewTab && IsActive &&
            ReferenceEquals(Inspector.DataContext, workspace) && args.Source is InputElement { IsFocused: true }
            ? Inspector.PreviewShortcutAddress : null;
        // Processed keys can still carry a physical picker chord. Leave them and
        // any active preedit to the address editor before resolving shortcuts.
        if (previewAddress is { IsFocused: true } && (args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            previewAddress.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 })))
            return;

        // A held undo must not undo the draft revealed by its first press.
        if (_heldSidebarUndo == args.Key)
        {
            args.Handled = true;
            return;
        }
        if (args.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin or
            Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt))
        {
            _heldSidebarUndo = null;
            if (!WorkspaceShortcutKeys.MatchesPrimary(args, "z"))
            {
                _archiveUndoOwnsEditor = false;
                _unpinUndoEditorToken = null;
            }
        }
        if (TryHandleConversationTitleRenameKey(args)) return;

        if (!workspace.IsOverlayOpen && !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
            Inspector.RouteDiffHunkReviewEscape(args)) return;

        if (workspace.IsAddProjectOpen)
            return;

        if (!workspace.IsOverlayOpen && ChatComposer.DeferWorkspaceKeyToEditor(args)) return;
        if (TryDismissTranscriptSelectionOnEscape(args)) return;
        if (TryCancelMainDictationOnEscape(workspace, args)) return;
        if (TryHandleInspectorReopenShortcut(workspace, args)) return;
        if (TryHandleInspectorAddShortcut(workspace, args)) return;

        var paletteSettings = workspace.Settings;
        if (paletteSettings.HasCustomPaletteShortcut && paletteSettings.MatchesPaletteShortcut(args))
        {
            // A configured chord has one owner. If text owns focus, leave the event
            // to the editor rather than falling through to a second workspace action.
            var target = args.Source as Visual;
            var focus = FocusManager?.GetFocusedElement() as Visual;
            if (!workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
                !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
                !IsSidebarShortcutOwnedByTerminal(target) && !IsSidebarShortcutOwnedByTerminal(focus) &&
                !IsPaletteEditable(target) && !IsPaletteEditable(focus))
            {
                _ = ShowWorkspaceCommandPaletteAsync(openingShortcut: args);
                args.Handled = true;
            }
            return;
        }
        if (!paletteSettings.HasCustomPaletteShortcut && !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen &&
            WorkspaceShortcutKeys.MatchesPrimary(args, "p", shift: true) &&
            (args.Source is not Visual paletteSource || paletteSource != Terminal && !Terminal.IsVisualAncestorOf(paletteSource)))
        {
            _ = ShowWorkspaceCommandPaletteAsync(openingShortcut: args);
            args.Handled = true;
            return;
        }
        if (Inspector.RouteSideModelShortcut(workspace, args)) return;
        if (!workspace.IsOverlayOpen && (args.Source is not Visual source || source != Terminal && !Terminal.IsVisualAncestorOf(source)) &&
            !(args.Source is TerminalCanvas terminalCanvas && terminalCanvas.IsFocusedLocalSelectAllChord(args)) &&
            ChatComposer.TryHandleModelPickerShortcut(args))
        {
            args.Handled = true;
            return;
        }
        if (workspace.IsModelPickerOpen) return;
        if (TryHandleWorkspaceZoomShortcut(workspace, args)) return;
        if (!workspace.IsOverlayOpen && !workspace.IsSettingsOpen && workspace.IsRightPanelOpen && workspace.IsFilesTab &&
            !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } && Inspector.RouteFileTreeSearchEscape(args)) return;
        if (TryUndoVisibleArchive(workspace, args)) return;
        if (TryUndoVisibleUnpin(workspace, args)) return;

        if (!workspace.IsOverlayOpen && !workspace.IsThreadFindOpen && workspace.CanWriteMainConversation &&
            workspace.ProviderQuestion is { } question && Timeline.OwnsQuestionTypingFocus &&
            args.KeyModifiers == KeyModifiers.None && args.Key is not (Key.ImeProcessed or Key.DeadCharProcessed) &&
            args.KeySymbol is { Length: > 0 } symbol && !symbol.All(char.IsWhiteSpace) && !symbol.Any(char.IsControl))
        {
            if (symbol is [>= '1' and <= '9'] && ComposerProviderQuestionPanel.TryChooseDigit(question, args.Key))
            {
                args.Handled = true;
                return;
            }
            // Move focus before the platform's subsequent TextInput event.
            // Leave the key unhandled; reinserting its symbol here would
            // duplicate input and lose keyboard-layout/IME text semantics.
            if (ChatComposer.TryFocusEditorForTimelineTyping()) return;
        }

        if (!workspace.IsOverlayOpen && WorkspaceShortcutKeys.MatchesPrimary(args, "f"))
        {
            if (workspace.IsRightPanelOpen && Inspector.IsEffectivelyVisible && args.Source is Visual focus &&
                (focus == Inspector || Inspector.IsVisualAncestorOf(focus)))
            {
                // The editable source owns its Find gesture; otherwise preserve the
                // Files tree query. Leave Changes without a local Find responder.
                if (workspace.IsFilesTab)
                {
                    args.Handled = Inspector.TryFocusInspectorEditorFind(focus) || Inspector.TryFocusFileTreeSearch();
                    return;
                }
                if (workspace.IsDiffTab) return;
            }
            workspace.OpenThreadFindCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (WorkspaceShortcutKeys.MatchesPrimary(args, ",") ||
            args.Key == Key.OemComma &&
            args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            workspace.IsSettingsOpen = true;
            args.Handled = true;
            return;
        }
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == modifier)
        {
            switch (args.Key)
            {
                case Key.K when workspace.Settings.PaletteUsesSearchShortcut: return;
                case Key.K: workspace.OpenSearchCommand.Execute(null); break;
                case Key.N when UsesAlternateNewConversationShortcut(workspace): return;
                case Key.N:
                    if (SettingsViewModel.ReadNewConversationShortcut(args) == SettingsViewModel.DefaultNewConversationBinding &&
                        CanRouteConversationStartKey(workspace, args))
                    {
                        args.Handled = true;
                        OpenConversationStartWithProjectChoice(workspace, preferContext: false,
                            fromSidebar: false, openingShortcut: args);
                    }
                    return;
                case Key.Enter when Inspector.FocusedSideReply is { } reply:
                    // This chord belongs to neither send action here. Let an ongoing IME
                    // composition handle Enter; otherwise don't insert a stray newline.
                    args.Handled = !reply.GetVisualDescendants().OfType<TextPresenter>()
                        .Any(presenter => presenter.PreeditText is { Length: > 0 });
                    return;
                case Key.Enter when Inspector.FocusedInspectorFileInput(workspace, args) is { } fileInput:
                    // A local file editor or its Find input is not a composer.
                    // Keep its text unchanged, and leave active preedit to the input method.
                    args.Handled = !fileInput.GetVisualDescendants().OfType<TextPresenter>()
                        .Any(presenter => presenter.PreeditText is { Length: > 0 });
                    return;
                case Key.Enter when args.Source is Button prDraftButton &&
                    prDraftButton.FindAncestorOfType<PullRequestSummaryCommentView>() is { } prComment &&
                    prComment.OwnsFocusedDraftAction(this, prDraftButton):
                    // This explicit draft-only action must never route to the unrelated main send.
                    args.Handled = true;
                    return;
                case Key.Enter when !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen && !Sidebar.IsSearchFocused && !Timeline.IsFindFocused: workspace.SendPromptCommand.Execute(null); break;
                default:
                    TryProjectActionShortcut();
                    return;
            }
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && workspace.IsThreadFindOpen && !workspace.IsOverlayOpen &&
                 !Sidebar.IsSearchFocused && !Timeline.IsFindComposing)
        {
            workspace.CloseThreadFindCommand.Execute(null);
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && workspace.IsOverlayOpen)
        {
            workspace.CloseOverlayCommand.Execute(null);
            args.Handled = true;
        }
        else
            TryProjectActionShortcut();

        void TryProjectActionShortcut()
        {
            if (WorkspaceShortcutKeys.IsAltGraphText(args)) return;
            var origin = args.Source as Visual;
            var terminalFocused = IsSidebarShortcutOwnedByTerminal(origin);
            var input = origin as TextBox ?? origin?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
            var composingText = args.Key is Key.ImeProcessed or Key.DeadCharProcessed || ChatComposer.IsModelSearchComposing ||
                input?.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }) == true;
            // Only an eligible exact Composer owner consumes a remapped
            // action before the window's generic project-action routing.
            if (!composingText && !terminalFocused && IsActive && IsVisible && !DetailsPopup.IsOpen &&
                _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(p => p.IsLightDismissEnabled) &&
                ChatComposer.TryHandleComposerActionRemap(workspace, args)) return;
            if (workspace.Settings.MatchesAlternateNewConversationShortcut(args) &&
                UsesAlternateNewConversationShortcut(workspace) && CanRouteConversationStartKey(workspace, args) &&
                ChatComposer.OwnsNewConversationShortcutFocus(workspace, args))
            {
                args.Handled = true;
                OpenConversationStartWithProjectChoice(workspace, preferContext: false,
                    fromSidebar: false, openingShortcut: args);
                return;
            }
            args.Handled = workspace.TryRunProjectShortcut(args, terminalFocused, composingText);
            if (args.Handled || composingText) return;
            // Explicit opt-in local screenshot chord is never global. Existing
            // project shortcuts retain first refusal, and only exact main input
            // focus may access the already-existing screenshot command.
            if (!terminalFocused && IsActive && IsVisible && !DetailsPopup.IsOpen &&
                _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) &&
                ChatComposer.TryHandleCaptureShortcut(workspace, args)) return;
            // Existing configured shortcuts already had first refusal.
            if (TryFocusProjectContentShortcut(workspace, args)) return;
            var scratchModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta | KeyModifiers.Alt :
                KeyModifiers.Control | KeyModifiers.Alt;
            if (args.Key == Key.N && args.KeyModifiers == scratchModifiers && !terminalFocused &&
                !IsSidebarShortcutOwnedByTerminal(FocusManager?.GetFocusedElement() as Visual) &&
                !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
                !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
                !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) && workspace.CanOpenScratchConversation)
            {
                _ = OpenScratchConversationAsync(workspace);
                args.Handled = true;
                return;
            }
            if (terminalFocused)
            {
                if (IsActive && IsVisible && !DetailsPopup.IsOpen &&
                    _commandPalette is not { IsVisible: true } &&
                    !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) && AddPanelButton.Flyout?.IsOpen != true &&
                    (Inspector.TryCycleInspectorSplitFocus(workspace, args, _heldInspectorSplitKeys) ||
                     TryCycleOwnedDrawerSplitFocus(workspace, args) ||
                     TryCycleOwnedDrawerSingleSession(workspace, args)))
                {
                    args.Handled = true;
                    return;
                }
                if (TryNavigateFromOwnedPrimaryTerminal(workspace, args))
                {
                    args.Handled = true;
                    return;
                }
                // Only an owned, focused canvas can route Cmd+B through the terminal guard.
                // Ctrl+B, F6 and other unclaimed terminal input keep their original routing.
                if (workspace.Settings.SidebarToggleShortcutEnabled && _macSidebarShortcuts && IsActive &&
                    args.KeyModifiers == KeyModifiers.Meta &&
                    !Sidebar.IsSearchFocused && !workspace.IsSettingsOpen && !workspace.IsThreadFindOpen &&
                    origin is TerminalCanvas { IsFocused: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Session: { } tab } &&
                    (ReferenceEquals(tab, workspace.ActiveTerminal) || ReferenceEquals(tab, workspace.SecondaryTerminal)) &&
                    WorkspaceShortcutKeys.MatchesPrimary(args, "b", macPrimary: _macSidebarShortcuts))
                    ToggleSidebar();
                return;
            }
            if (TryHandleThreadVisitShortcut(workspace, args)) return;
            if (args.Key == Key.F6 && TryCycleWorkspaceFocus(workspace, args))
            {
                args.Handled = true;
                return;
            }
            if (Sidebar.IsSearchFocused || workspace.IsSettingsOpen || workspace.IsThreadFindOpen) return;

            if (TryHandleDrawerShortcut(workspace, args))
            {
                args.Handled = true;
                return;
            }

            // Focus only: never validate, navigate, or replace the current unsubmitted address.
            if (previewAddress is not null && WorkspaceShortcutKeys.MatchesPrimary(args, "l") &&
                !workspace.IsOverlayOpen && !workspace.IsComposerMenuOpen &&
                !workspace.IsSearchingThreads && !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
                AddPanelButton.Flyout?.IsOpen != true)
            {
                if (_heldPreviewAddress is null)
                {
                    if (!previewAddress.IsFocused && !previewAddress.Focus()) return;
                    _heldPreviewAddress = args.Key;
                    previewAddress.SelectAll();
                }
                args.Handled = true;
                return;
            }

            if ((args.KeyModifiers & KeyModifiers.Shift) != 0 && workspace.Settings.MatchesThreadPanelShortcut(args))
            {
                if (!IsActive || workspace.ActiveThread is null || workspace.IsOverlayOpen || workspace.IsComposerMenuOpen ||
                    workspace.IsSearchingThreads || _conversationTitleEdit is not null || _commandPalette is { IsVisible: true } ||
                    AddPanelButton.Flyout?.IsOpen == true || AppUpdatePill.Flyout?.IsOpen == true ||
                    !workspace.IsLocalShortcutUnclaimed(args)) return;
                var button = workspace.IsRightPanelOpen ? SplitPanelDetailsButton : ClosedPanelDetailsButton;
                if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) return;
                args.Handled = true;
                if (_heldThreadPanel is not null) return;
                _heldThreadPanel = args.Key;
                ToggleDetails(button, args);
                return;
            }

            // Configured picker and project chords already had first refusal.
            // A text selection belongs to the editor; do not hide its host.
            // Check before visibility so the same chord can reopen the sidebar.
            if (workspace.Settings.SidebarToggleShortcutEnabled &&
                WorkspaceShortcutKeys.MatchesPrimary(args, "b", macPrimary: _macSidebarShortcuts))
            {
                ToggleSidebar();
                return;
            }

            void ToggleSidebar()
            {
                if (workspace.IsOverlayOpen || workspace.IsComposerMenuOpen || workspace.IsSearchingThreads ||
                    DetailsPopup.IsOpen || _commandPalette is { IsVisible: true } || _sidebarResizeActive ||
                    input is not null && !ChatComposer.HasCollapsedMessageCaret ||
                    origin is SelectableTextBlock selected && selected.SelectionStart != selected.SelectionEnd)
                    return;
                args.Handled = true;
                if (_heldSidebarToggle is not null) return;
                _heldSidebarToggle = args.Key;
                workspace.ToggleSidebarCommand.Execute(null);
            }

            if (!Sidebar.IsEffectivelyVisible) return;
            if (workspace.Settings.ResolveThreadNavigationShortcut(args) is var direction && direction != 0 &&
                origin is { } sourceVisual && (ReferenceEquals(sourceVisual, ChatComposer) || ChatComposer.IsVisualAncestorOf(sourceVisual)) &&
                OwnsConfiguredThreadNavigation() && workspace.ActiveThread is { } active &&
                !workspace.HasConfiguredProjectShortcut(args))
            {
                var sourceId = active.ThreadId;
                var visit = workspace.ComposerDraftVisit;
                var configuredRows = workspace.VisibleOrderableThreadNavigation();
                var configuredIndex = workspace.CurrentSidebarNavigationIndex(configuredRows);
                var targetIndex = configuredIndex + direction;
                if (configuredIndex < 0 || targetIndex < 0 || targetIndex >= configuredRows.Length) return;
                var target = configuredRows[targetIndex];
                args.Handled = true;
                _ = workspace.NavigateSidebarTargetAsync(target, fromKeyboard: true, stillAvailable: () =>
                {
                    if (!OwnsConfiguredThreadNavigation() || workspace.ActiveThread?.ThreadId != sourceId ||
                        workspace.ComposerDraftVisit != visit) return false;
                    var currentRows = workspace.VisibleOrderableThreadNavigation();
                    var sourceIndex = workspace.CurrentSidebarNavigationIndex(currentRows);
                    var nextIndex = sourceIndex + direction;
                    return sourceIndex >= 0 && nextIndex >= 0 && nextIndex < currentRows.Length &&
                        currentRows[nextIndex].ThreadId == target.ThreadId;
                });
                return;
            }

            bool OwnsConfiguredThreadNavigation() =>
                IsActive && Sidebar.IsEffectivelyVisible && ChatComposer.OwnsThreadNavigationFocus &&
                ReferenceEquals(DataContext, workspace) && ReferenceEquals(ChatComposer.DataContext, workspace) &&
                !Sidebar.IsSearchFocused && !workspace.IsSearchingThreads && !workspace.IsThreadFindOpen &&
                !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
                !workspace.IsComposerMenuOpen && !workspace.IsEditingQueuedPrompt && !workspace.IsBrowsingComposerHistory &&
                !workspace.IsCitationCommentOpen && !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true };

            var rows = workspace.VisibleSidebarNavigation();
            int index;
            if (args.KeyModifiers == modifier && (int)args.Key >= (int)Key.D1 && (int)args.Key <= (int)Key.D9)
                index = (int)args.Key - (int)Key.D1;
            else if (args.KeyModifiers == (modifier | KeyModifiers.Shift) &&
                     args.PhysicalKey is PhysicalKey.BracketLeft or PhysicalKey.BracketRight)
            {
                var current = workspace.CurrentSidebarNavigationIndex(rows);
                if (current < 0) return;
                index = current + (args.PhysicalKey == PhysicalKey.BracketLeft ? -1 : 1);
            }
            else return;
            if (index < 0 || index >= rows.Length) return;
            args.Handled = true;
            _ = workspace.NavigateSidebarTargetAsync(rows[index], fromKeyboard: true);
        }
    }
    private bool IsSidebarPrimaryKey(Key key) => _macSidebarShortcuts
        ? key is Key.LWin or Key.RWin
        : key is Key.LeftCtrl or Key.RightCtrl;

    private static bool IsPaletteEditable(Visual? origin) =>
        origin is TextBox { IsReadOnly: false } ||
        origin?.GetVisualAncestors().OfType<TextBox>().Any(input => !input.IsReadOnly) == true;

    private static bool IsSidebarShortcutOwnedByTerminal(Visual? origin) =>
        origin is TerminalDrawer or LiberCode.Controls.TerminalCanvas ||
        origin?.GetVisualAncestors().Any(ancestor => ancestor is TerminalDrawer or LiberCode.Controls.TerminalCanvas) == true;

}
