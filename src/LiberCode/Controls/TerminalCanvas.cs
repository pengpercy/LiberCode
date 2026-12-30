using LiberCode.Core.Preview;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Terminal;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>
/// Interactive VT100 / xterm-256color terminal canvas bound to a <see cref="TerminalTab"/>.
/// Supports direct PTY keyboard input (Tab completion, zsh-autosuggestions, arrows, Ctrl+C),
/// full ANSI 16/256/truecolor rendering tuned for Light and Dark themes, scrollback, and copy/paste.
/// </summary>
public sealed partial class TerminalCanvas : Control
{
    public static readonly StyledProperty<TerminalTab?> SessionProperty =
        AvaloniaProperty.Register<TerminalCanvas, TerminalTab?>(nameof(Session));

    private static readonly FontFamily MonoFont = new("SF Mono, Menlo, JetBrains Mono, Consolas, monospace");
    // Unbound canvases retain their legacy size; a bound preference is a DIP size.
    private const double DefaultTerminalFontSize = 13.0;

    public static readonly StyledProperty<double> TerminalFontSizeProperty =
        AvaloniaProperty.Register<TerminalCanvas, double>(nameof(TerminalFontSize), DefaultTerminalFontSize,
            coerce: (_, value) => double.IsFinite(value) ? Math.Clamp(value, 6, 14) : DefaultTerminalFontSize);

    public double TerminalFontSize
    {
        get => GetValue(TerminalFontSizeProperty);
        set => SetValue(TerminalFontSizeProperty, value);
    }

    private const double PaddingX = 14.0;
    private const double PaddingY = 10.0;

    // Light theme palette (tuned to match T3 Code's clean light terminal)
    private static readonly Color[] LightAnsi16 =
    [
        Color.Parse("#1F2328"), // 0 Black
        Color.Parse("#C92A2A"), // 1 Red
        Color.Parse("#1B8A3D"), // 2 Green
        Color.Parse("#9A6700"), // 3 Yellow / Olive
        Color.Parse("#0969DA"), // 4 Blue
        Color.Parse("#8250DF"), // 5 Magenta
        Color.Parse("#0284A8"), // 6 Cyan
        Color.Parse("#57606A"), // 7 White
        Color.Parse("#6E7781"), // 8 Bright Black (dim / autosuggestions)
        Color.Parse("#E03131"), // 9 Bright Red
        Color.Parse("#2B8A3E"), // 10 Bright Green
        Color.Parse("#B08800"), // 11 Bright Yellow
        Color.Parse("#1D4ED8"), // 12 Bright Blue
        Color.Parse("#A855F7"), // 13 Bright Magenta
        Color.Parse("#0891B2"), // 14 Bright Cyan
        Color.Parse("#1F2328")  // 15 Bright White
    ];

    // Dark theme palette
    private static readonly Color[] DarkAnsi16 =
    [
        Color.Parse("#2B2F36"), // 0 Black
        Color.Parse("#F87171"), // 1 Red
        Color.Parse("#4ADE80"), // 2 Green
        Color.Parse("#FACC15"), // 3 Yellow
        Color.Parse("#60A5FA"), // 4 Blue
        Color.Parse("#C084FC"), // 5 Magenta
        Color.Parse("#22D3EE"), // 6 Cyan
        Color.Parse("#D4D4D8"), // 7 White
        Color.Parse("#71717A"), // 8 Bright Black (dim / autosuggestions)
        Color.Parse("#FCA5A5"), // 9 Bright Red
        Color.Parse("#86EFAC"), // 10 Bright Green
        Color.Parse("#FDE047"), // 11 Bright Yellow
        Color.Parse("#93C5FD"), // 12 Bright Blue
        Color.Parse("#D8B4FE"), // 13 Bright Magenta
        Color.Parse("#67E8F9"), // 14 Bright Cyan
        Color.Parse("#FAFAFA")  // 15 Bright White
    ];

    private TerminalTab? _boundSession;
    private bool _ownsKeyboardFocus;
    private readonly TerminalInputAttachment _inputAttachment = new();
    private int _scrollOffset;
    private double _wheelRowRemainder;
    private int _invalidatePending;
    private DispatcherTimer? _cursorTimer;
    private bool _cursorOff;
    private double _cellWidth = 7.8;
    private double _cellHeight = 20.0;

    private bool _selecting;
    private int _terminalAttachmentVisit;
    private int _compilerPointerVisit;
    private int _standaloneCompilerLifetime;
    private Visual[] _standaloneVisibilityAncestors = [];
    private sealed record CompilerPress(TerminalTab Session, MainWindowViewModel Workspace, TopLevel Window,
        IPointer Pointer, (int Row, int Col) Cell, VtScreenBuffer.DragRowAnchor Row, TerminalCompilerLink Link,
        long DraftVisit, int AttachmentVisit, int ScreenRevision, int ScrollOffset, int PointerVisit, int StandaloneLifetime);
    private CompilerPress? _compilerPress;
    private sealed record StandaloneCompilerNavigation(CancellationTokenSource Cancellation, Task<bool?> Completion);
    private StandaloneCompilerNavigation? _standaloneCompilerNavigation;
    private sealed record PrintedWebPress(TerminalTab Session, MainWindowViewModel Workspace, TopLevel Window,
        IPointer Pointer, (int Row, int Col) Cell, VtScreenBuffer.DragRowAnchor Row, TerminalPrintedWebLink Link,
        long DraftVisit, int AttachmentVisit, int ScreenRevision, int ScrollOffset);
    private PrintedWebPress? _printedWebPress;
    private int _printedWebScreenRevision;

    private sealed record PrintedPathCopy(TerminalTab Session, TopLevel Window, object? Context, long? DraftVisit,
        int AttachmentVisit, int ScreenRevision, int ScrollOffset, (int Row, int Col) Cell, VtScreenBuffer.DragRowAnchor Row,
        TerminalPrintedPath Path);
    private PrintedPathCopy? _printedPathCopy;

    private sealed record TerminalMenuVisit(TerminalTab Session, TopLevel Window, object? Context,
        long? DraftVisit, int AttachmentVisit);

    private PrintedPathCopy? CapturePrintedPathCopy(Point point)
    {
        if (!ContainsPrintedWebPoint(point) || !IsEffectivelyVisible || _boundSession is not { } session ||
            TopLevel.GetTopLevel(this) is not { } window) return null;
        var screenRevision = Volatile.Read(ref _printedWebScreenRevision);
        var cell = PointToCell(point);
        var scroll = _scrollOffset;
        if (session.ScreenBuffer.CaptureDragRow(cell.Row, scroll) is not { } row) return null;
        var snapshot = session.ScreenBuffer.GetAlignedDragSnapshot(scroll, row, null, out var mapped, out _);
        if (mapped != cell.Row || TerminalPrintedPath.AtCell(snapshot, cell) is not { } path ||
            screenRevision != Volatile.Read(ref _printedWebScreenRevision)) return null;
        return new(session, window, DataContext, (DataContext as MainWindowViewModel)?.ComposerDraftVisit,
            _terminalAttachmentVisit, screenRevision, scroll, cell, row, path);
    }

    private async Task CopyPrintedPathAsync(PrintedPathCopy copy)
    {
        if (!ReferenceEquals(copy.Session, _boundSession) || !ReferenceEquals(copy.Window, TopLevel.GetTopLevel(this)) ||
            !ReferenceEquals(copy.Context, DataContext) || copy.DraftVisit != (DataContext as MainWindowViewModel)?.ComposerDraftVisit ||
            !IsEffectivelyVisible || copy.AttachmentVisit != _terminalAttachmentVisit || copy.ScrollOffset != _scrollOffset ||
            copy.ScreenRevision != Volatile.Read(ref _printedWebScreenRevision)) return;
        var snapshot = copy.Session.ScreenBuffer.GetAlignedDragSnapshot(copy.ScrollOffset, copy.Row, null,
            out var mapped, out _);
        if (mapped != copy.Cell.Row || TerminalPrintedPath.AtCell(snapshot, copy.Cell) != copy.Path ||
            copy.ScreenRevision != Volatile.Read(ref _printedWebScreenRevision) || copy.Window.Clipboard is not { } clipboard)
            return;

        // Literal clipboard only: a printed path never grants file access.
        try { await clipboard.SetTextAsync(copy.Path.Text); }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException or
            OperationCanceledException or System.Runtime.InteropServices.ExternalException)
        {
            AppDiagnostics.Event("terminal.printed_path_copy_unavailable");
        }
    }

    private static KeyModifiers TerminalLocationModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private TerminalCompilerLink? CompilerLinkAt(TerminalTab terminal, (int Row, int Col) cell)
    {
        var screen = terminal.ScreenBuffer.GetSourceLocationSnapshot(_scrollOffset);
        var link = TerminalCompilerLink.AtCell(screen, cell);
        if (link is { IsStandaloneRelativeFile: true } &&
            (DataContext is not MainWindowViewModel workspace ||
             workspace.CompilerHoverProject(terminal, workspace.ComposerDraftVisit) is null))
            return null;
        if (link is not null && Path.IsPathRooted(link.Path) &&
            (terminal.InteractiveRoute is not { Host: null } scope ||
             WorkspaceFilePreviewRoute.Resolve(link.Path, scope.Checkout, [scope.Checkout]).Kind != WorkspaceFilePreviewKind.File))
            return null;
        return link;
    }

    private CompilerPress? BeginCompilerPress(PointerPressedEventArgs e, (int Row, int Col) cell)
    {
        if (!ContainsPrintedWebPoint(e.GetPosition(this)) || e.ClickCount != 1 ||
            e.KeyModifiers != TerminalLocationModifier || _boundSession is not { } session ||
            DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not { } window ||
            !IsEffectivelyVisible || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return null;
        var revision = Volatile.Read(ref _printedWebScreenRevision);
        var scroll = _scrollOffset;
        if (session.ScreenBuffer.CaptureDragRow(cell.Row, scroll) is not { } row ||
            CompilerLinkAt(session, cell) is not { } link || revision != Volatile.Read(ref _printedWebScreenRevision)) return null;
        return new(session, workspace, window, e.Pointer, cell, row, link, workspace.ComposerDraftVisit,
            _terminalAttachmentVisit, revision, scroll, _compilerPointerVisit, _standaloneCompilerLifetime);
    }

    private void ArmCompilerPress(CompilerPress press)
    {
        _compilerPress = press;
        if (press.Link.IsStandaloneRelativeFile) WatchStandaloneVisibility();
        press.Window.AddHandler(KeyUpEvent, CompilerPressModifierReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (press.Window is Window window) window.Deactivated += CompilerPressWindowDeactivated;
    }

    private void CancelCompilerPress(bool keepStandaloneWatch = false)
    {
        var press = _compilerPress;
        _compilerPress = null;
        if (press is null) return;
        press.Window.RemoveHandler(KeyUpEvent, CompilerPressModifierReleased);
        if (press.Window is Window window) window.Deactivated -= CompilerPressWindowDeactivated;
        if (press.Link.IsStandaloneRelativeFile && !keepStandaloneWatch) StopStandaloneVisibilityWatch();
    }

    // IsEffectivelyVisibleChanged is not a public Avalonia event. Use public
    // IsVisible property notifications on this exact mounted visual chain,
    // only for the standalone held press and its transferred async visit.
    // This catches a hidden/shown ancestor even when all final predicates
    // become equal again, without subscribing inactive panes.
    private void WatchStandaloneVisibility()
    {
        StopStandaloneVisibilityWatch();
        _standaloneVisibilityAncestors = this.GetVisualAncestors().Prepend(this).Distinct().ToArray();
        foreach (var visual in _standaloneVisibilityAncestors) visual.PropertyChanged += StandaloneVisibilityChanged;
    }

    private void StopStandaloneVisibilityWatch()
    {
        var previous = _standaloneVisibilityAncestors;
        _standaloneVisibilityAncestors = [];
        foreach (var visual in previous) visual.PropertyChanged -= StandaloneVisibilityChanged;
    }

    private void StandaloneVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Visual visual ||
            !_standaloneVisibilityAncestors.Any(owner => ReferenceEquals(owner, visual))) return;
        // Also invalidate a release transferring its watch but not yet owning
        // a task. Its captured lifetime cannot be resurrected by the show.
        if (_compilerPress?.Link.IsStandaloneRelativeFile == true) CancelCompilerPress();
        RetireStandaloneCompilerNavigation();
    }

    // Only standalone quick-click verification is off-dispatcher; a new
    // pointer visit/detachment retires it instead of leaving a stale local
    // metadata request running. Established numbered compiler clicks retain
    // their existing route. The latest receipt belongs only to this canvas.
    private void StartStandaloneCompilerNavigation(CompilerPress press)
    {
        // Transfer the existing press watch: do not leave an unsubscribe/
        // resubscribe gap across release or invalidate its captured lifetime.
        RetireStandaloneCompilerNavigation(keepStandaloneWatch: true);
        var cancellation = new CancellationTokenSource();
        var completion = press.Workspace.OpenTerminalCompilerLocationAsync(press.Session, press.Link,
            () => OwnsCompilerPress(press, requirePressRevision: false), cancellation.Token);
        var visit = new StandaloneCompilerNavigation(cancellation, completion);
        _standaloneCompilerNavigation = visit;
        _ = DisposeStandaloneNavigationAsync(visit);
    }

    private async Task DisposeStandaloneNavigationAsync(StandaloneCompilerNavigation visit)
    {
        try { await visit.Completion; }
        catch (Exception) { AppDiagnostics.Event("terminal.standalone_location_unavailable"); }
        finally
        {
            // A previous completion must not remove a replacement watch.
            if (ReferenceEquals(_standaloneCompilerNavigation, visit)) StopStandaloneVisibilityWatch();
            visit.Cancellation.Dispose();
        }
    }

    private void RetireStandaloneCompilerNavigation(bool keepStandaloneWatch = false)
    {
        var visit = _standaloneCompilerNavigation;
        _standaloneCompilerNavigation = null;
        if (!keepStandaloneWatch)
        {
            unchecked { _standaloneCompilerLifetime++; }
            StopStandaloneVisibilityWatch();
        }
        // Completion and retirement both run on the owning dispatcher.
        // A completed visit's cancellation source may already be disposed.
        if (visit is not null && !visit.Completion.IsCompleted) visit.Cancellation.Cancel();
    }

    private void CompilerPressModifierReleased(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != TerminalLocationModifier ||
            (OperatingSystem.IsMacOS() ? e.Key is Key.LWin or Key.RWin : e.Key is Key.LeftCtrl or Key.RightCtrl))
            CancelCompilerPress();
    }

    private void CompilerPressWindowDeactivated(object? sender, EventArgs e) => CancelCompilerPress();

    private bool OwnsCompilerPress(CompilerPress press, bool requirePressRevision)
    {
        // While the pointer is held, retire the gesture on any intervening
        // terminal feed, even output on a different row or an identical repaint.
        // This deliberately matches the conservative printed-web policy; during
        // streaming output, a fresh click may be needed. After a valid release,
        // ordinary compiler locations still tolerate unrelated output while the
        // original row and compiler hit remain current.
        var strict = requirePressRevision || press.Link.IsGrepToken || press.Link.IsUnixQuotedEnoent ||
            press.Link.IsWrappedLocalDiagnostic || press.Link.IsStandaloneRelativeFile;
        return (!press.Link.IsStandaloneRelativeFile || press.PointerVisit == _compilerPointerVisit &&
            press.StandaloneLifetime == _standaloneCompilerLifetime) &&
            ReferenceEquals(_boundSession, press.Session) && ReferenceEquals(DataContext, press.Workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), press.Window) && IsEffectivelyVisible &&
            press.DraftVisit == press.Workspace.ComposerDraftVisit && press.AttachmentVisit == _terminalAttachmentVisit &&
            press.ScrollOffset == _scrollOffset && (!strict || press.ScreenRevision == Volatile.Read(ref _printedWebScreenRevision)) &&
            press.Session.ScreenBuffer.FindDragRow(press.Row, _scrollOffset) == press.Cell.Row &&
            CompilerLinkAt(press.Session, press.Cell) == press.Link &&
            (!strict || press.ScreenRevision == Volatile.Read(ref _printedWebScreenRevision));
    }

    private PrintedWebPress? BeginPrintedWebPress(PointerPressedEventArgs e, (int Row, int Col) cell)
    {
        var point = e.GetPosition(this);
        if (!ContainsPrintedWebPoint(point) || e.ClickCount != 1 ||
            e.KeyModifiers != TerminalLocationModifier || _boundSession is not { } terminal ||
            DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not { } window ||
            !IsEffectivelyVisible || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return null;
        var revision = Volatile.Read(ref _printedWebScreenRevision);
        if (terminal.ScreenBuffer.CaptureDragRow(cell.Row, _scrollOffset) is not { } row ||
            TerminalPrintedWebLink.AtCell(terminal.ScreenBuffer.GetSnapshot(_scrollOffset), cell) is not { } link ||
            revision != Volatile.Read(ref _printedWebScreenRevision)) return null;
        return new(terminal, workspace, window, e.Pointer, cell, row, link, workspace.ComposerDraftVisit,
            _terminalAttachmentVisit, revision, _scrollOffset);
    }

    private bool ContainsPrintedWebPoint(Point point) =>
        point.X >= PaddingX && point.Y >= PaddingY &&
        point.X < Bounds.Width - PaddingX && point.Y < Bounds.Height - PaddingY;

    private void ArmPrintedWebPress(PrintedWebPress press)
    {
        _printedWebPress = press;
        press.Window.AddHandler(KeyUpEvent, PrintedWebPrimaryReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (press.Window is Window window) window.Deactivated += PrintedWebWindowDeactivated;
    }

    private void CancelPrintedWebPress()
    {
        var press = _printedWebPress;
        _printedWebPress = null;
        if (press is null) return;
        press.Window.RemoveHandler(KeyUpEvent, PrintedWebPrimaryReleased);
        if (press.Window is Window window) window.Deactivated -= PrintedWebWindowDeactivated;
    }

    private void PrintedWebPrimaryReleased(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != TerminalLocationModifier ||
            (OperatingSystem.IsMacOS() ? e.Key is Key.LWin or Key.RWin : e.Key is Key.LeftCtrl or Key.RightCtrl))
            CancelPrintedWebPress();
    }

    private void PrintedWebWindowDeactivated(object? sender, EventArgs e) => CancelPrintedWebPress();

    private void OpenPrintedWebPress(PrintedWebPress press, PointerReleasedEventArgs e)
    {
        var point = e.GetPosition(this);
        if (e.InitialPressMouseButton != MouseButton.Left || !ContainsPrintedWebPoint(point) ||
            e.KeyModifiers != TerminalLocationModifier || !ReferenceEquals(press.Pointer, e.Pointer) ||
            !ReferenceEquals(_boundSession, press.Session) || !ReferenceEquals(DataContext, press.Workspace) ||
            !ReferenceEquals(TopLevel.GetTopLevel(this), press.Window) || !IsEffectivelyVisible ||
            press.DraftVisit != press.Workspace.ComposerDraftVisit || press.AttachmentVisit != _terminalAttachmentVisit ||
            press.ScrollOffset != _scrollOffset || PointToCell(point) != press.Cell ||
            press.ScreenRevision != Volatile.Read(ref _printedWebScreenRevision) ||
            press.Session.ScreenBuffer.FindDragRow(press.Row, _scrollOffset) != press.Cell.Row ||
            TerminalPrintedWebLink.AtCell(press.Session.ScreenBuffer.GetSnapshot(_scrollOffset), press.Cell) != press.Link ||
            press.ScreenRevision != Volatile.Read(ref _printedWebScreenRevision))
            return;
        ChatBrowserLink.OpenApproved(press.Window, press.Link.Uri);
    }

    private (int Row, int Col)? _clickSpanAnchor;
    private sealed record WordDrag(int Start, int End, TerminalCell[] Origin, TerminalCell[]? Endpoint = null);
    private WordDrag? _wordDrag;
    private VtScreenBuffer.DragRowAnchor? _dragStartRow;
    private VtScreenBuffer.DragRowAnchor? _dragEndRow;
    private IPointer? _selectionPointer;
    private bool _dragAnchorLost;
    private (int Row, int Col)? _selStart;
    private (int Row, int Col)? _selEnd;
    private string? _completedSelectionText;
    private (TerminalMenuVisit Visit, VtScreenBuffer.RetainedSelection Capture)? _retainedSelection;

    public TerminalTab? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    static TerminalCanvas()
    {
        SessionProperty.Changed.AddClassHandler<TerminalCanvas>((canvas, _) => canvas.RebindSession());
        AffectsRender<TerminalCanvas>(SessionProperty);
    }

    public TerminalCanvas()
    {
        var reference = new MenuItem();
        var copyPath = new MenuItem { Name = "TerminalCopyPrintedPath" };
        var scrollToBottom = new MenuItem { Name = "TerminalScrollToBottom" };
        var selectAll = new MenuItem { Name = "TerminalSelectAll" };
        var selectionMenu = new ContextMenu { Items = { reference, selectAll, scrollToBottom } };
        TerminalMenuVisit? bottomVisit = null;
        TerminalMenuVisit? selectAllVisit = null;
        var selectionPlacement = selectionMenu.Placement;
        void RetirePrintedPathMenu()
        {
            _printedPathCopy = null;
            selectionMenu.Items.Remove(copyPath);
            selectionMenu.Placement = selectionPlacement;
        }

        AddHandler(ContextRequestedEvent, (_, e) =>
        {
            var target = e.TryGetPosition(this, out var point) ? CapturePrintedPathCopy(point) : null;
            if (target is null)
            {
                RetirePrintedPathMenu();
                return; // Preserve the stock keyboard/selection context menu.
            }

            _printedPathCopy = target;
            copyPath.Header = UiText.IsEnglish ? "Copy printed path" : "复制终端路径文本";
            if (!selectionMenu.Items.Contains(copyPath)) selectionMenu.Items.Add(copyPath);
            if (!selectionMenu.IsOpen)
            {
                selectionMenu.Placement = PlacementMode.Pointer;
                selectionMenu.Open(this);
            }
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        selectionMenu.Closed += (_, _) =>
        {
            RetirePrintedPathMenu();
            bottomVisit = null;
            selectAllVisit = null;
        };
        selectAll.Click += (_, _) =>
        {
            if (selectAllVisit is not { } visit || !OwnsTerminalMenuVisit(visit)) return;
            selectAllVisit = null;
            SelectRetainedTerminalText(visit);
        };
        scrollToBottom.Click += (_, _) =>
        {
            if (bottomVisit is not { } visit || !OwnsTerminalMenuVisit(visit) || ScrollbackViewport().Offset <= 0) return;
            bottomVisit = null;
            CancelCompilerPress();
            CancelPrintedWebPress();
            ResetScrollbackPosition();
        };
        copyPath.Click += (_, _) =>
        {
            if (_printedPathCopy is { } copy && selectionMenu.Items.Contains(copyPath))
                _ = CopyPrintedPathAsync(copy);
        };
        selectionMenu.Opened += (_, _) =>
        {
            RetireAlternateWheelVisit();
            selectAll.Header = UiText.T("全选");
            scrollToBottom.Header = UiText.T("滚动到底部");
            selectAllVisit = CaptureTerminalMenuVisit();
            selectAll.IsEnabled = selectAllVisit is not null;
            bottomVisit = ScrollbackViewport().Offset > 0 ? selectAllVisit : null;
            scrollToBottom.IsEnabled = bottomVisit is not null;
            reference.Header = UiText.T("将选中的终端输出引用到草稿");
            reference.IsEnabled = TopLevel.GetTopLevel(this) is Views.MainWindow && _boundSession is { } terminal &&
                CaptureTerminalSelection(terminal) is { Text.Length: > 0 };
        };
        reference.Click += (_, _) =>
        {
            if (_boundSession is { } terminal && CaptureTerminalSelection(terminal) is { } capture &&
                TopLevel.GetTopLevel(this) is Views.MainWindow window)
                window.ReferenceTerminalSelection(terminal, capture);
        };
        ContextMenu = selectionMenu;
        Focusable = true;
        ClipToBounds = true;
        Cursor = _terminalTextCursor;
        DataContextChanged += RetireCompilerHover;
        DataContextChanged += (_, _) =>
        {
            RetireAlternateWheelVisit();
            RetireStandaloneCompilerNavigation();
            CancelCompilerPress();
            CancelPrintedWebPress();
            RetireTerminalMouse();
            selectAllVisit = null;
            if (_retainedSelection is null) return;
            _retainedSelection = null;
            InvalidateVisual();
        };
        MeasureCellMetrics();
    }

    private TerminalMenuVisit? CaptureTerminalMenuVisit() =>
        IsEffectivelyVisible && IsEffectivelyEnabled && _boundSession is { } session &&
        ReferenceEquals(session, Session) && TopLevel.GetTopLevel(this) is { } window
            ? new(session, window, DataContext, (DataContext as MainWindowViewModel)?.ComposerDraftVisit, _terminalAttachmentVisit)
            : null;

    private void SelectRetainedTerminalText(TerminalMenuVisit visit)
    {
        if (!OwnsTerminalMenuVisit(visit)) return;
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearTerminalSelection();
        if (visit.Session.ScreenBuffer.CaptureRetainedSelection() is { } capture && OwnsTerminalMenuVisit(visit))
            _retainedSelection = (visit, capture);
        InvalidateVisual();
    }

    // The main window leaves this exact focused local canvas chord to the
    // terminal rather than interpreting it as a main composer shortcut.
    // A stale displayed visit can still own focus but cannot select anything.
    internal bool IsFocusedLocalSelectAllChord(KeyEventArgs args) =>
        OperatingSystem.IsLinux() && !args.Handled && args.Key == Key.A &&
        args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) &&
        !Views.WorkspaceShortcutKeys.IsAltGraphText(args) &&
        (args.PhysicalKey is PhysicalKey.A or PhysicalKey.None) &&
        (args.KeySymbol is null or "a" or "A") &&
        ReferenceEquals(args.Source, this) && IsFocused && IsEffectivelyVisible && IsEffectivelyEnabled &&
        TopLevel.GetTopLevel(this) is Window { IsActive: true } window &&
        ReferenceEquals(window.FocusManager?.GetFocusedElement(), this) &&
        ReferenceEquals(_boundSession, Session) &&
        _boundSession is { RemoteHost: null, LifecycleRoute: null, InteractiveRoute: null or { Host: null } } &&
        (DataContext is not MainWindowViewModel workspace || !workspace.IsSettingsOpen && !workspace.IsOverlayOpen &&
            !workspace.IsModelPickerOpen && !workspace.IsComposerMenuOpen) &&
        ContextMenu?.IsOpen != true;

    private bool OwnsKeyboardSelectAllShortcut(KeyEventArgs args) =>
        IsFocusedLocalSelectAllChord(args) && _boundSession is { } session &&
        (DataContext is not MainWindowViewModel workspace || workspace.OwnsInspectorCycleTerminal(session));

    private bool OwnsTerminalMenuVisit(TerminalMenuVisit visit) =>
        visit.AttachmentVisit == _terminalAttachmentVisit &&
        ReferenceEquals(visit.Session, _boundSession) && ReferenceEquals(visit.Session, Session) &&
        ReferenceEquals(visit.Window, TopLevel.GetTopLevel(this)) && ReferenceEquals(visit.Context, DataContext) &&
        visit.DraftVisit == (DataContext as MainWindowViewModel)?.ComposerDraftVisit && IsEffectivelyVisible && IsEffectivelyEnabled;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TerminalFontSizeProperty) return;

        RetireAlternateWheelVisit();
        RetirePixelMouseGeometry();
        MeasureCellMetrics();
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        _wheelRowRemainder = 0;
        // The single and split layouts share sessions. An invisible canvas must
        // not resize the PTY using its previous layout's dimensions.
        if (IsEffectivelyVisible) SyncViewportSize();
        InvalidateVisual();
    }

    private void MeasureCellMetrics()
    {
        var scale = TerminalFontSize / DefaultTerminalFontSize;
        var ft = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(MonoFont), TerminalFontSize, Brushes.Black);
        _cellWidth = Math.Max(6.5 * scale, ft.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(Math.Ceiling(18.0 * scale), Math.Ceiling(ft.Height + 3.0 * scale));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachPixelMouseScaling();
        RebindSession();
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        DetachPixelMouseScaling();
        DetachSession();
        base.OnDetachedFromVisualTree(e);
    }

    internal static Color SurfaceBackgroundFor(ThemeVariant? theme) => theme == ThemeVariant.Dark
        ? Color.FromRgb(23, 23, 25)
        : Color.FromRgb(252, 252, 252);

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        SyncReportedBackground();
        InvalidateVisual();
    }

    private Color? _reportedSurfaceBackground;

    private void SyncReportedBackground()
    {
        var color = SurfaceBackgroundFor(ActualThemeVariant);
        if (_reportedSurfaceBackground == color || _boundSession is not { } terminal ||
            !ReferenceEquals(terminal, Session) || !IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is null) return;
        terminal.ScreenBuffer.SetReportedBackground(color.R, color.G, color.B);
        _reportedSurfaceBackground = color;
    }

    private void RebindSession()
    {
        DetachSession();
        _boundSession = Session;
        _ownsKeyboardFocus = IsFocused;
        ResetScrollbackPosition();
        ClearTerminalSelection();
        if (_boundSession is not null)
        {
            _boundSession.ScreenBuffer.Changed += OnScreenChanged;
            _boundSession.ScreenBuffer.ResetMouseReportHistory();
            SyncReportedBackground();
            SyncViewportSize();
        }
        NotifyScrollbackViewport();
        InvalidateVisual();
    }

    internal event EventHandler? ScrollbackViewportChanged;

    internal (int History, int Offset, int Rows) ScrollbackViewport()
    {
        if (_boundSession is not { } terminal || !ReferenceEquals(terminal, Session)) return (0, 0, 1);
        var history = terminal.ScreenBuffer.ScrollbackCount;
        var rows = Math.Clamp((int)(Math.Max(0, Bounds.Height - PaddingY * 2) / _cellHeight), 5, 120);
        return (history, Math.Clamp(_scrollOffset, 0, history), rows);
    }

    internal void SetScrollbackFromBar(int fromOldest)
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null) return;
        var (history, _, _) = ScrollbackViewport();
        if (history <= 0) return;
        var next = history - Math.Clamp(fromOldest, 0, history);
        if (_scrollOffset == next) return;
        RetireStandaloneCompilerNavigation();
        RetireTrackedWheelVisit();
        _scrollOffset = next;
        _wheelRowRemainder = 0;
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        ClearTerminalSelection(preserveRetained: true);
        InvalidateVisual();
        NotifyScrollbackViewport();
    }

    private void NotifyScrollbackViewport() => ScrollbackViewportChanged?.Invoke(this, EventArgs.Empty);

    private void ResetScrollbackPosition()
    {
        ClearCompilerHover();
        _wheelRowRemainder = 0;
        if (_scrollOffset == 0) return;
        RetireTrackedWheelVisit();
        _scrollOffset = 0;
        NotifyScrollbackViewport();
        // Input need not produce any echo to repaint the live viewport or restart its cursor.
        InvalidateVisual();
    }

    private void DetachSession()
    {
        RetireAlternateWheelVisit();
        RetireStandaloneCompilerNavigation();
        RetireTerminalMouse();
        _reportedSurfaceBackground = null;
        StopCursorBlink();
        if (_cursorTimer is not null) _cursorTimer.Tick -= BlinkCursor;
        _cursorTimer = null;
        ClearCompilerHover();
        _terminalAttachmentVisit++;
        CancelCompilerPress();
        CancelPrintedWebPress();
        var pointer = _selectionPointer;
        _selectionPointer = null;
        _selecting = false;
        _dragAnchorLost = false;
        ClearTerminalSelection();
        pointer?.Capture(null);
        _inputAttachment.Invalidate();
        if (_boundSession is not null)
        {
            _boundSession.ScreenBuffer.Changed -= OnScreenChanged;
            _boundSession = null;
        }
    }

    private void OnScreenChanged()
    {
        Interlocked.Increment(ref _printedWebScreenRevision);
        if (Interlocked.Exchange(ref _invalidatePending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            ClearCompilerHover();
            Interlocked.Exchange(ref _invalidatePending, 0);
            if (_retainedSelection is { } retained &&
                !retained.Visit.Session.ScreenBuffer.IsCurrentRetainedSelection(retained.Capture))
                _retainedSelection = null;
            StopCursorBlink();
            NotifyScrollbackViewport();
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        RetireTrackedWheelVisit();
        base.OnSizeChanged(e);
        RetirePixelMouseGeometry();
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        SyncViewportSize();
    }

    private void SyncViewportSize()
    {
        if (_boundSession is null) return;
        var usableW = Math.Max(0, Bounds.Width - PaddingX * 2);
        var usableH = Math.Max(0, Bounds.Height - PaddingY * 2);
        if (usableW < 40 || usableH < 20) return;
        var cols = Math.Clamp((int)(usableW / _cellWidth), 20, 240);
        var rows = Math.Clamp((int)(usableH / _cellHeight), 5, 120);
        _boundSession.Resize(cols, rows);
        NotifyScrollbackViewport();
    }

    private void StopCursorBlink()
    {
        _cursorTimer?.Stop();
        _cursorOff = false;
    }

    private bool CanBlinkCursor => IsFocused && IsEffectivelyVisible && Bounds.Width > 0 && Bounds.Height > 0 &&
        _boundSession is not null && TopLevel.GetTopLevel(this) is not null && !DesktopWindowChrome.PrefersReducedMotion();

    private void BlinkCursor(object? sender, EventArgs e)
    {
        if (_cursorTimer is not { IsEnabled: true } timer || !ReferenceEquals(timer, sender)) return;
        if (CanBlinkCursor) _cursorOff = !_cursorOff;
        else StopCursorBlink();
        InvalidateVisual();
    }

    private bool CursorOn(TerminalRenderSnapshot snap)
    {
        if (!snap.CursorVisible || !snap.CursorBlinking || !CanBlinkCursor)
            StopCursorBlink();
        else
        {
            if (_cursorTimer is null)
            {
                _cursorTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
                _cursorTimer.Tick += BlinkCursor;
            }
            if (!_cursorTimer.IsEnabled) _cursorTimer.Start();
        }
        return snap.CursorVisible && !_cursorOff;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        int? startRow = null;
        int? endRow = null;
        var snap = _boundSession?.ScreenBuffer.GetAlignedDragSnapshot(_scrollOffset, _dragStartRow, _dragEndRow,
            out startRow, out endRow);
        var programBackground = snap?.DisplayBackgroundRgb is { } backgroundRgb ? FromDisplayRgb(backgroundRgb) : (Color?)null;
        var bgBrush = new SolidColorBrush(programBackground ?? SurfaceBackgroundFor(ActualThemeVariant));
        var defaultFg = snap?.DisplayForegroundRgb is { } foregroundRgb
            ? FromDisplayRgb(foregroundRgb)
            : isDark ? Color.Parse("#E4E4E7") : Color.Parse("#18181B");
        var inverseDefaultBg = programBackground ?? (isDark ? Color.Parse("#171719") : Colors.White);
        var selectionColor = isDark ? Color.FromArgb(95, 56, 189, 248) : Color.FromArgb(51, 37, 63, 99);
        var cursorColor = isDark ? Color.FromArgb(200, 228, 228, 231) : Color.Parse("#26384E");

        context.FillRectangle(bgBrush, new Rect(Bounds.Size));
        // Keep the existing configured-theme query response separate from
        // per-session program colors in the current rendered snapshot.
        SyncReportedBackground();
        if (snap is null) return;
        var cursorOn = CursorOn(snap);
        var palette = isDark ? DarkAnsi16 : LightAnsi16;
        var hasSelection = TryGetOrderedSelection(startRow, endRow, out var sr, out var sc, out var er, out var ec);
        if (_retainedSelection is { } retained && OwnsTerminalMenuVisit(retained.Visit) &&
            retained.Capture.Version == snap.RetainedSelectionVersion)
        {
            var firstVisible = snap.ScrollbackCount - Math.Clamp(_scrollOffset, 0, snap.ScrollbackCount);
            (sr, sc, er, ec) = (-firstVisible, 0, retained.Capture.LastRow - firstVisible, retained.Capture.LastColumn);
            hasSelection = er >= 0;
        }
        if (hasSelection && _completedSelectionText is { } expected &&
            !string.Equals(VtScreenBuffer.CaptureTextInSnapshot(snap, sr, sc, er, ec, _scrollOffset).Text,
                expected, StringComparison.Ordinal))
        {
            ClearTerminalSelection();
            hasSelection = false;
        }

        for (var r = 0; r < snap.Rows; r++)
        {
            var y = PaddingY + r * _cellHeight;
            if (y > Bounds.Height) break;
            var row = snap.Lines[r];

            // 1. Backgrounds & selection highlights
            for (var c = 0; c < snap.Columns; c++)
            {
                var cell = row[c];
                var x = PaddingX + c * _cellWidth;
                var selected = hasSelection && IsCellSelected(r, c, sr, sc, er, ec);

                Color? cellBg = null;
                if ((cell.Flags & TerminalCellFlags.Inverse) != 0)
                    cellBg = ResolveColor(cell.Fg, defaultFg, palette, isDark, (cell.Flags & TerminalCellFlags.Bold) != 0);
                else if (cell.Bg != 0)
                    cellBg = ResolveColor(cell.Bg, Colors.Transparent, palette, isDark, false);

                if (cellBg is { A: > 0 } bg)
                    context.FillRectangle(new SolidColorBrush(bg), new Rect(x, y, _cellWidth + 0.5, _cellHeight));
                if (selected)
                    context.FillRectangle(new SolidColorBrush(selectionColor), new Rect(x, y, _cellWidth + 0.5, _cellHeight));
            }

            // A filled cursor belongs behind the glyph, not over its ink.
            var cursorRow = cursorOn && r == snap.CursorRow && (uint)snap.CursorCol < (uint)snap.Columns;
            var block = cursorRow && IsFocused && snap.CursorBlock ? snap.CursorCol : -1;
            if (block >= 0)
            {
                if (block > 0 && (row[block].Flags & TerminalCellFlags.WideContinuation) != 0) block--;
                var wide = block + 1 < row.Length && (row[block + 1].Flags & TerminalCellFlags.WideContinuation) != 0;
                context.FillRectangle(new SolidColorBrush(cursorColor),
                    new Rect(PaddingX + block * _cellWidth, y + 1, wide ? 2 * _cellWidth : _cellWidth, _cellHeight - 2));
            }

            // 2. Batched text runs by style for crisp rendering & high performance
            var cIdx = 0;
            while (cIdx < snap.Columns)
            {
                var cell = row[cIdx];
                // Conceal is a visual style, not a mutation of the retained
                // terminal text. Keep backgrounds, selection and the cursor
                // rectangle, but never draw concealed glyphs or decorations.
                if ((cell.Flags & TerminalCellFlags.Concealed) != 0)
                {
                    cIdx++;
                    continue;
                }
                if ((cell.Flags & TerminalCellFlags.WideContinuation) != 0 || cell.Char == ' ' || cell.Char == '\0')
                {
                    if ((cell.Flags & TerminalDecorationFlags) != 0)
                    {
                        var fg = ResolveCellForeground(cell, defaultFg, inverseDefaultBg, palette, isDark);
                        DrawTerminalDecorations(context, cell.Flags, fg, PaddingX + cIdx * _cellWidth,
                            PaddingX + (cIdx + 1) * _cellWidth, y);
                    }
                    cIdx++;
                    continue;
                }

                var startCol = cIdx;
                var fgVal = cell.Fg;
                var bgVal = cell.Bg;
                var flags = cell.Flags & ~TerminalCellFlags.WideContinuation;
                var sb = new StringBuilder();
                var spanCols = 0;
                var cursorInk = -1;
                var cursorInkLength = 1;

                while (cIdx < snap.Columns)
                {
                    var cur = row[cIdx];
                    if ((cur.Flags & TerminalCellFlags.Concealed) != 0) break;
                    if ((cur.Flags & TerminalCellFlags.WideContinuation) != 0)
                    {
                        cIdx++;
                        spanCols++;
                        continue;
                    }
                    var curFlags = cur.Flags & ~TerminalCellFlags.WideContinuation;
                    if (cur.Fg != fgVal || cur.Bg != bgVal || curFlags != flags || cur.Char == '\0' ||
                        (cur.HasWideScalar && spanCols != 0))
                        break;
                    if (cIdx == block && cur.Char != ' ')
                    {
                        cursorInk = sb.Length;
                        cursorInkLength = cur.DisplayInkLength;
                    }
                    cur.AppendDisplayInk(sb);
                    cIdx++;
                    spanCols++;
                    if (cur.HasWideScalar)
                    {
                        if (cIdx < snap.Columns && (row[cIdx].Flags & TerminalCellFlags.ScalarContinuation) != 0)
                        {
                            cIdx++;
                            spanCols++;
                        }
                        break;
                    }
                }

                var text = sb.ToString();
                if (text.Length == 0) continue;

                var fgColor = ResolveCellForeground(cell, defaultFg, inverseDefaultBg, palette, isDark);
                var weight = (flags & TerminalCellFlags.Bold) != 0 ? FontWeight.SemiBold : FontWeight.Normal;
                var style = (flags & TerminalCellFlags.Italic) != 0 ? FontStyle.Italic : FontStyle.Normal;
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(MonoFont, style, weight), TerminalFontSize, new SolidColorBrush(fgColor));

                if (cursorInk >= 0)
                {
                    if (!cell.HasWideScalar && cursorInk > 0 && char.IsSurrogatePair(text, cursorInk - 1)) cursorInk--;
                    ft.SetForegroundBrush(bgBrush, cursorInk, !cell.HasWideScalar && char.IsSurrogatePair(text, cursorInk) ? 2 : cursorInkLength);
                }

                var drawX = PaddingX + startCol * _cellWidth;
                if (cell.HasWideScalar)
                {
                    using (context.PushClip(new Rect(drawX, y, spanCols * _cellWidth, _cellHeight)))
                        context.DrawText(ft, new Point(drawX, y + 1));
                }
                else context.DrawText(ft, new Point(drawX, y + 1));

                if ((flags & TerminalDecorationFlags) != 0)
                    DrawTerminalDecorations(context, flags, fgColor, drawX, drawX + spanCols * _cellWidth, y);
            }

            // 3. Bar or unfocused outline.
            if (cursorRow && block < 0)
            {
                var cx = PaddingX + snap.CursorCol * _cellWidth;
                if (IsFocused)
                    context.FillRectangle(new SolidColorBrush(cursorColor), new Rect(cx, y + 1, 2, _cellHeight - 2));
                else
                    context.DrawRectangle(new Pen(new SolidColorBrush(cursorColor), 1), new Rect(cx, y + 1, _cellWidth, _cellHeight - 2));
            }
        }
    }

    private const TerminalCellFlags TerminalDecorationFlags =
        TerminalCellFlags.Underline | TerminalCellFlags.Strikethrough | TerminalCellFlags.Overline;

    private void DrawTerminalDecorations(DrawingContext context, TerminalCellFlags flags,
        Color foreground, double left, double right, double y)
    {
        if ((flags & TerminalCellFlags.Concealed) != 0) return;
        var pen = new Pen(new SolidColorBrush(foreground), 1);
        if ((flags & TerminalCellFlags.Underline) != 0)
            context.DrawLine(pen, new Point(left, y + _cellHeight - 2), new Point(right, y + _cellHeight - 2));
        if ((flags & TerminalCellFlags.Strikethrough) != 0)
            context.DrawLine(pen, new Point(left, y + _cellHeight * .55), new Point(right, y + _cellHeight * .55));
        if ((flags & TerminalCellFlags.Overline) != 0)
            context.DrawLine(pen, new Point(left, y + 1), new Point(right, y + 1));
    }

    private static Color FromDisplayRgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color ResolveCellForeground(TerminalCell cell, Color defaultFg, Color defaultBg, Color[] palette, bool isDark)
    {
        Color color;
        if ((cell.Flags & TerminalCellFlags.Inverse) != 0)
            color = cell.Bg == 0 ? defaultBg : ResolveColor(cell.Bg, defaultBg, palette, isDark, false);
        else
            color = ResolveColor(cell.Fg, defaultFg, palette, isDark, (cell.Flags & TerminalCellFlags.Bold) != 0);

        // For explicit RGB on both sides, the inverse/faint foreground is
        // the opaque post-inverse color blend, not translucent glyph ink
        // whose color would vary with the selection backdrop.
        if ((cell.Flags & (TerminalCellFlags.Dim | TerminalCellFlags.Inverse)) ==
                (TerminalCellFlags.Dim | TerminalCellFlags.Inverse) &&
            (cell.Fg >> 24) == 2 && (cell.Bg >> 24) == 2)
        {
            var background = ResolveColor(cell.Fg, defaultFg, palette, isDark, false);
            return Color.FromRgb(Blend(color.R, background.R), Blend(color.G, background.G),
                Blend(color.B, background.B));
        }

        if ((cell.Flags & TerminalCellFlags.Dim) != 0)
            color = Color.FromArgb((byte)(color.A * 0.55), color.R, color.G, color.B);

        static byte Blend(byte front, byte back) => (byte)((front * 155 + back * 100) / 255);
        return color;
    }

    private static Color ResolveColor(uint encoded, Color fallback, Color[] palette, bool isDark, bool boldBright)
    {
        if (encoded == 0) return fallback;
        var kind = encoded >> 24;
        if (kind == 2)
            return Color.FromRgb((byte)((encoded >> 16) & 0xFF), (byte)((encoded >> 8) & 0xFF), (byte)(encoded & 0xFF));

        var idx = (int)(encoded & 0xFF);
        if (idx < 16)
        {
            if (boldBright && idx < 8) idx += 8;
            return palette[idx];
        }
        if (idx < 232)
        {
            var n = idx - 16;
            var r = (n / 36) % 6;
            var g = (n / 6) % 6;
            var b = n % 6;
            static byte Level(int v) => v == 0 ? (byte)0 : (byte)(55 + v * 40);
            var c = Color.FromRgb(Level(r), Level(g), Level(b));
            if (!isDark && c.R > 205 && c.G > 205 && c.B > 205)
                return Color.FromRgb(120, 126, 135);
            return c;
        }
        var gray = (byte)(8 + (idx - 232) * 10);
        if (!isDark && gray > 195) gray = 135;
        return Color.FromRgb(gray, gray, gray);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (ReferenceEquals(e.Source, this))
        {
            ReportTerminalFocus(focused: true);
            InvalidateVisual();
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (ReferenceEquals(e.Source, this))
        {
            RetireAlternateWheelVisit();
            StopCursorBlink();
            CancelCompilerPress();
            RetireTerminalMouse();
            ReportTerminalFocus(focused: false);
            InvalidateVisual();
        }
    }

    private void ReportTerminalFocus(bool focused)
    {
        if (_ownsKeyboardFocus == focused) return;
        _ownsKeyboardFocus = focused;
        if (_boundSession?.ScreenBuffer.FocusReportingMode != true) return;
        // These are opt-in PTY control frames, queued on the same attachment
        // as keys so they cannot be written into a bracketed paste or a new tab.
        QueueTerminalInput(focused, static (target, focus) =>
        {
            if (target.ScreenBuffer.FocusReportingMode)
                target.SendBytes([0x1b, (byte)'[', focus ? (byte)'I' : (byte)'O']);
        });
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        RetireAlternateWheelVisit();
        unchecked { _compilerPointerVisit++; }
        RetireStandaloneCompilerNavigation();
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        base.OnPointerPressed(e);
        Focus();
        if (TryReportMousePress(e)) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var cell = PointToCell(e.GetPosition(this));
            if (BeginPrintedWebPress(e, cell) is { } webPress) ArmPrintedWebPress(webPress);
            if (_printedWebPress is null && BeginCompilerPress(e, cell) is { } compilerPress)
                ArmCompilerPress(compilerPress);
            _selecting = true;
            _retainedSelection = null;
            _completedSelectionText = null;
            _dragAnchorLost = false;
            _dragStartRow = _dragEndRow = _boundSession?.ScreenBuffer.CaptureDragRow(cell.Row, _scrollOffset);
            _selStart = cell;
            _selEnd = cell;
            _clickSpanAnchor = null;
            _wordDrag = null;
            if (e.ClickCount is 2 or 3 && _boundSession is { } session)
            {
                var snapshot = session.ScreenBuffer.GetAlignedDragSnapshot(_scrollOffset, _dragStartRow, null,
                    out var mapped, out _);
                if ((uint)cell.Row < (uint)snapshot.Lines.Length &&
                    TerminalClickSelection.Resolve(snapshot.Lines[cell.Row], cell.Col, e.ClickCount) is { } span)
                {
                    _selStart = (cell.Row, span.Start);
                    _selEnd = (cell.Row, span.End);
                    _clickSpanAnchor = cell;
                    // Extend only the proven ordinary native word mode. Wrapped
                    // rows, Unicode and other click modes retain their old path.
                    if (OperatingSystem.IsLinux() && e.ClickCount == 2 && e.Pointer.Type == PointerType.Mouse &&
                        e.KeyModifiers == KeyModifiers.None && mapped == cell.Row &&
                        IsOrdinaryWordRow(snapshot, cell.Row) && IsOrdinaryWordCell(snapshot.Lines[cell.Row][cell.Col]))
                        _wordDrag = new(span.Start, span.End, snapshot.Lines[cell.Row]);
                }
            }
            _selectionPointer = e.Pointer;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_selecting)
        {
            if (TryReportMouseMotion(e)) return;
            UpdateCompilerHover(e);
            return;
        }
        if (!ProjectDraggingSelection()) return;
        var end = PointToCell(e.GetPosition(this));
        if (_compilerPress is { } press && (end != press.Cell ||
            !ContainsPrintedWebPoint(e.GetPosition(this)) || !ReferenceEquals(e.Pointer, press.Pointer)))
            CancelCompilerPress();
        if (_printedWebPress is { } webPress && (end != webPress.Cell ||
            !ContainsPrintedWebPoint(e.GetPosition(this)) || !ReferenceEquals(e.Pointer, webPress.Pointer)))
            CancelPrintedWebPress();
        if (_wordDrag is not null)
        {
            if (!ReferenceEquals(e.Pointer, _selectionPointer) || !ReferenceEquals(e.Pointer.Captured, this)) return;
            if (TryExtendWordDrag(end)) return;
            _wordDrag = null;
        }
        if (_clickSpanAnchor is { } anchor)
        {
            if (end == anchor) return;
            _selStart = anchor;
            _clickSpanAnchor = null;
        }
        if (_boundSession is { } terminal)
        {
            // A captured pointer may leave the viewport vertically. Keep
            // selecting through its edge instead of discarding the drag.
            _dragEndRow = terminal.ScreenBuffer.CaptureDragEndRow(end.Row, _scrollOffset, out var visibleRow);
            end.Row = visibleRow;
        }
        _selEnd = end;
        InvalidateVisual();
    }

    private bool TryExtendWordDrag((int Row, int Col) end)
    {
        if (_wordDrag is not { } word || _dragStartRow is not { } origin ||
            _clickSpanAnchor is not { } click || _boundSession is not { } terminal) return false;
        var target = terminal.ScreenBuffer.CaptureDragEndRow(end.Row, _scrollOffset, out var requestedRow);
        var frame = terminal.ScreenBuffer.GetAlignedDragSnapshot(_scrollOffset, origin, target,
            out var originRow, out var targetRow);
        // Align both physical rows in one current snapshot. Do not select a
        // replacement row or resurrect the origin after an intervening rewrite.
        if (originRow is not { } first || !frame.Lines[first].AsSpan().SequenceEqual(word.Origin))
        {
            _dragAnchorLost = true;
            ClearTerminalSelection();
            InvalidateVisual();
            return true;
        }
        if (targetRow is not { } last || last != requestedRow)
        {
            _dragAnchorLost = true;
            ClearTerminalSelection();
            InvalidateVisual();
            return true;
        }
        if ((uint)end.Col >= (uint)frame.Columns || !AreOrdinaryWordRows(frame, first, last) ||
            TerminalClickSelection.Resolve(frame.Lines[last], end.Col, 2) is not { } range)
            return false;
        var before = last < first || last == first && end.Col < word.Start;
        _clickSpanAnchor = (first, click.Col);
        _selStart = (first, before ? word.End : word.Start);
        _selEnd = (last, before ? range.Start : range.End);
        _dragEndRow = target;
        _wordDrag = word with { Endpoint = frame.Lines[last] };
        InvalidateVisual();
        return true;
    }

    private static bool AreOrdinaryWordRows(TerminalRenderSnapshot frame, int first, int last) =>
        Math.Abs(first - last) <= 32 && Enumerable.Range(Math.Min(first, last), Math.Abs(first - last) + 1)
            .All(row => IsOrdinaryWordRow(frame, row));

    private static bool IsOrdinaryWordCell(TerminalCell cell) =>
        char.IsAsciiLetterOrDigit(cell.Char) || cell.Char == '_';

    private static bool IsOrdinaryWordRow(TerminalRenderSnapshot snapshot, int row) =>
        (snapshot.RowWraps.Count == 0 || snapshot.RowWraps[row] == default) &&
        snapshot.Lines[row].All(cell => cell.Char is >= ' ' and <= '~' && cell.CombiningSuffix is null &&
            (cell.Flags & (TerminalCellFlags.WideContinuation | TerminalCellFlags.ScalarContinuation)) == 0);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (TryReportMouseRelease(e)) return;
        var click = _compilerPress;
        var ownsCompilerCapture = ReferenceEquals(e.Pointer.Captured, this) && ReferenceEquals(e.Pointer, _selectionPointer);
        var webClick = ReferenceEquals(e.Pointer.Captured, this) ? _printedWebPress : null;
        var transferStandaloneWatch = click?.Link.IsStandaloneRelativeFile == true ? _standaloneVisibilityAncestors : null;
        CancelCompilerPress(keepStandaloneWatch: transferStandaloneWatch is not null);
        CancelPrintedWebPress();
        try { FinishPointerRelease(e, click, ownsCompilerCapture, webClick); }
        finally
        {
            if (transferStandaloneWatch is not null && _standaloneCompilerNavigation is null &&
                ReferenceEquals(transferStandaloneWatch, _standaloneVisibilityAncestors))
                StopStandaloneVisibilityWatch();
        }
    }

    private void FinishPointerRelease(PointerReleasedEventArgs e, CompilerPress? click, bool ownsCompilerCapture,
        PrintedWebPress? webClick)
    {
        if (!_selecting) return;
        var completingWord = _wordDrag is not null;
        if (_wordDrag is { } word)
        {
            if (!ReferenceEquals(e.Pointer, _selectionPointer) || !ReferenceEquals(e.Pointer.Captured, this) ||
                e.InitialPressMouseButton != MouseButton.Left) return;
            // A release may race output even without another pointer move.
            // Freeze text from the SAME aligned frame that proves both row
            // receipts and ordinary geometry, not a second capture that could
            // accidentally authorize replacement text.
            if (_dragStartRow is { } origin && _dragEndRow is { } destination &&
                _boundSession is { } wordTerminal && ReferenceEquals(wordTerminal, Session))
            {
                var offset = _scrollOffset;
                var frame = wordTerminal.ScreenBuffer.GetAlignedDragSnapshot(offset, origin, destination,
                    out var mapped, out var mappedEnd);
                if (mapped is { } row && mappedEnd is { } endRow &&
                    frame.Lines[row].AsSpan().SequenceEqual(word.Origin) &&
                    frame.Lines[endRow].AsSpan().SequenceEqual(word.Endpoint ?? word.Origin) &&
                    AreOrdinaryWordRows(frame, row, endRow) &&
                    TryGetOrderedSelection(mapped, mappedEnd, out var sr, out var sc, out var er, out var ec))
                    _completedSelectionText = VtScreenBuffer.CaptureTextInSnapshot(frame, sr, sc, er, ec, offset).Text;
                else
                    ClearTerminalSelection();
            }
            else
                ClearTerminalSelection();
            _wordDrag = null;
        }
        ProjectDraggingSelection();
        _selecting = false;
        _selectionPointer = null;
        e.Pointer.Capture(null);
        if (click is { } press && ownsCompilerCapture && ReferenceEquals(e.Pointer, press.Pointer) &&
            e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == TerminalLocationModifier &&
            ContainsPrintedWebPoint(e.GetPosition(this)) && PointToCell(e.GetPosition(this)) == press.Cell &&
            OwnsCompilerPress(press, requirePressRevision: true))
        {
            if (press.Link.IsStandaloneRelativeFile) StartStandaloneCompilerNavigation(press);
            else _ = press.Workspace.OpenTerminalCompilerLocationAsync(press.Session, press.Link,
                () => OwnsCompilerPress(press, requirePressRevision: false));
        }
        if (webClick is not null) OpenPrintedWebPress(webClick, e);
        if (click is not null || webClick is not null || (_selStart == _selEnd && _clickSpanAnchor is null &&
            ReferenceEquals(_dragStartRow, _dragEndRow)))
            ClearTerminalSelection();
        else if (!completingWord && _boundSession is { } terminal)
            _completedSelectionText = CaptureTerminalSelection(terminal)?.Text;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(_mouseDown?.Pointer, e.Pointer)) RetireTerminalMouse();
        if (!ReferenceEquals(_selectionPointer, e.Pointer)) return;
        _selectionPointer = null;
        CancelCompilerPress();
        CancelPrintedWebPress();
        _selecting = false;
        ClearTerminalSelection();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var alternateWheel = CaptureAlternateWheelVisit(e, out var trackedCell);
        RetireStandaloneCompilerNavigation();
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        base.OnPointerWheelChanged(e);
        if (alternateWheel is not null)
        {
            HandleAlternateWheel(e, alternateWheel, trackedCell);
            return;
        }
        if (_boundSession is not { } terminal || e.Delta.Y is 0 || !double.IsFinite(e.Delta.Y)) return;
        // Avalonia normalizes a wheel notch to 1. Keep the existing three-row
        // notch speed, but never round a high-resolution trackpad event alone.
        var maxScroll = terminal.ScreenBuffer.ScrollbackCount;
        var current = Math.Min(_scrollOffset, maxScroll);
        var scaled = Math.Clamp(e.Delta.Y * 3, -maxScroll, maxScroll);
        // Native integer detents retain the established three-row speed.
        // High-resolution deltas instead combine with the signed remainder
        // before truncation, so a small reversal does not scroll prematurely.
        var isDiscrete = e.Delta.Y == Math.Truncate(e.Delta.Y);
        var total = isDiscrete ? scaled : scaled + _wheelRowRemainder;
        var delta = (int)total;
        var next = Math.Clamp(current + delta, 0, maxScroll);
        var remainder = isDiscrete ? _wheelRowRemainder : total - delta;
        // Don't bank motion beyond an edge: reversing direction should start promptly.
        _wheelRowRemainder = (next == 0 && remainder < 0 || next == maxScroll && remainder > 0)
            ? 0
            : remainder;
        if (next != _scrollOffset)
        {
            _scrollOffset = next;
            NotifyScrollbackViewport();
            InvalidateVisual();
        }
        // Keep fractional vertical gestures in a terminal with available history
        // instead of moving an outer scroller before one terminal row accrues.
        e.Handled = maxScroll > 0 || Math.Abs(e.Delta.Y) > 1d / 6;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        var text = e.Text;
        if (_boundSession is null || string.IsNullOrEmpty(text)) return;
        ResetScrollbackPosition();
        ClearTerminalSelection();
        QueueTerminalInput(text, static (target, value) => target.SendText(value));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_boundSession is null) return;

        // Selection is local rendering state only. Ordinary Ctrl+A stays
        // shell input, and the existing explicit copy gesture remains separate.
        if (OwnsKeyboardSelectAllShortcut(e) && CaptureTerminalMenuVisit() is { } visit)
        {
            SelectRetainedTerminalText(visit);
            e.Handled = true;
            return;
        }

        var mods = e.KeyModifiers;
        var cmdOrCtrlShift = OperatingSystem.IsMacOS()
            ? mods.HasFlag(KeyModifiers.Meta)
            : mods.HasFlag(KeyModifiers.Control) && mods.HasFlag(KeyModifiers.Shift);

        // On a non-Latin layout the physical C key may report only a
        // translated letter. Keep logical shortcuts, AltGr and IME separate.
        var translatedCopy = !OperatingSystem.IsMacOS() && mods == (KeyModifiers.Control | KeyModifiers.Shift) &&
            e.PhysicalKey == PhysicalKey.C && e.Key == Key.None && e.KeySymbol is { Length: 1 } symbol &&
            !char.IsAscii(symbol[0]) && char.IsLetter(symbol[0]);
        // Exact Ctrl+Insert is the Linux copy chord. Do not consume the
        // modified Insert input below or accidentally forward empty copy.
        var insertCopy = OperatingSystem.IsLinux() && e.Key == Key.Insert && mods == KeyModifiers.Control;
        if (cmdOrCtrlShift && e.Key == Key.C || translatedCopy || insertCopy)
        {
            _ = CopySelectionAsync();
            e.Handled = true;
            return;
        }
        // Match only the Linux clipboard chord; Ctrl+Insert is copy and the
        // other Insert combinations retain their existing terminal handling.
        var insertPaste = OperatingSystem.IsLinux() && e.Key == Key.Insert && mods == KeyModifiers.Shift;
        if ((cmdOrCtrlShift && e.Key == Key.V) || insertPaste)
        {
            _ = PasteClipboardAsync();
            e.Handled = true;
            return;
        }
        if (OperatingSystem.IsMacOS() && mods.HasFlag(KeyModifiers.Meta) && e.Key == Key.K)
        {
            _boundSession.ScreenBuffer.ClearAll();
            ResetScrollbackPosition();
            e.Handled = true;
            return;
        }

        // Exact paging / history endpoint gestures are only local when the
        // primary screen has history; full-screen applications still receive CSI.
        var pageHistory = mods == KeyModifiers.Shift && e.Key is Key.PageUp or Key.PageDown;
        var endpointModifiers = KeyModifiers.Shift |
            (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        var jumpHistory = mods == endpointModifiers && e.Key is Key.Home or Key.End;
        if (pageHistory || jumpHistory)
        {
            var terminal = _boundSession;
            var maxScroll = terminal.ScreenBuffer.ScrollbackCount;
            if (maxScroll > 0)
            {
                RetireTrackedWheelVisit();
                if (jumpHistory)
                    _scrollOffset = e.Key == Key.Home ? maxScroll : 0;
                else
                {
                    var page = Math.Max(1, terminal.ScreenBuffer.GetSnapshot(0).Rows);
                    _scrollOffset = Math.Clamp(
                        _scrollOffset + (e.Key == Key.PageUp ? page : -page), 0, maxScroll);
                }
                CancelCompilerPress();
                CancelPrintedWebPress();
                ClearCompilerHover();
                ClearTerminalSelection(preserveRetained: true);
                NotifyScrollbackViewport();
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        // Use the layout-provided symbol for Ctrl+@ rather than treating
        // the US keyboard's Shift+2 as an at sign on every layout.
        var ctrlNul = OperatingSystem.IsLinux() &&
            (mods == KeyModifiers.Control && e.Key == Key.Space ||
             (mods == KeyModifiers.Control || mods == (KeyModifiers.Control | KeyModifiers.Shift)) && e.KeySymbol == "@");
        // Ctrl+A..Z continue to produce their existing control bytes.
        if (ctrlNul || (mods == KeyModifiers.Control && e.Key is >= Key.A and <= Key.Z))
        {
            var ctrlByte = ctrlNul ? (byte)0 : (byte)(e.Key - Key.A + 1);
            ResetScrollbackPosition();
            ClearTerminalSelection();
            if (ctrlByte == 3 && _boundSession is { } target)
            {
                // Revoke the old paste and its pending keys. The fresh interrupt waits only for
                // the already-started frame plus closure on the same session, not the whole clipboard.
                _inputAttachment.Invalidate();
                _ = _inputAttachment.Enqueue((_, token) => target.SendInterruptAsync(token));
            }
            else
                QueueTerminalInput(ctrlByte, static (target, value) => target.SendBytes([value]));
            e.Handled = true;
            return;
        }

        // Only the proven X11 route cancels its derived TextInput when the raw key is handled.
        // Leave layout-consumed modifiers, compose results and independent IME commits to text input.
        if (OperatingSystem.IsLinux() && !e.Handled && IsFocused && IsEffectivelyVisible &&
            ReferenceEquals(e.Source, this) && TopLevel.GetTopLevel(this) is Window { IsActive: true } metaWindow &&
            ReferenceEquals(_boundSession, Session) && _boundSession is { RemoteHost: null, LifecycleRoute: null, InteractiveRoute: null or { Host: null } } metaTab &&
            mods == KeyModifiers.Alt && e.KeyDeviceType == KeyDeviceType.Keyboard &&
            e.PlatformKeyInfo is { Format: KnownPlatformKeyInfoFormats.X11 } &&
            e.ConsumedModifiers is { } consumed && (consumed & KeyModifiers.Alt) == 0 &&
            e.Key is >= Key.A and <= Key.Z &&
            e.KeySymbol is { Length: 1 } metaLetter && char.IsAsciiLetter(metaLetter[0]) &&
            e.KeyText == metaLetter && e.AlternateKeyText == metaLetter &&
            TryDispatchOwnedLinuxRawKey(e, metaTab, metaWindow, () => "\u001b" + metaLetter, requireCycleOwner: false))
            return;

        if (TryHandleLinuxApplicationKeypad(e)) return;

        // This exact Ctrl+vertical cursor sequence already existed below.
        // Capture only its admitted local Linux owner before the synchronous
        // scrollback publication, never send the old key to a replacement.
        // Other modifiers, cursor keys, platforms and remote transports keep
        // their existing routes and recognition.
        if (OperatingSystem.IsLinux() && mods == KeyModifiers.Control && e.Key is Key.Up or Key.Down &&
            !e.Handled && IsFocused && IsEffectivelyVisible && ReferenceEquals(e.Source, this) &&
            TopLevel.GetTopLevel(this) is Window { IsActive: true } controlWindow &&
            ReferenceEquals(_boundSession, Session) && _boundSession is { RemoteHost: null, LifecycleRoute: null,
                InteractiveRoute: null or { Host: null } } controlTab)
        {
            var direction = e.Key == Key.Up ? 'A' : 'B';
            if (!TryDispatchOwnedLinuxRawKey(e, controlTab, controlWindow, () =>
                TerminalCursorKeyEncoding.Encode(direction, controlTab.ScreenBuffer.ApplicationCursorKeys, true),
                requireCycleOwner: false))
                e.Handled = true; // Never fall through to the old unowned local queue route.
            return;
        }
        var appCursor = _boundSession.ScreenBuffer.ApplicationCursorKeys;
        string? seq = e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7F",
            // xterm-256color advertises kcbt (CSI Z). Keep this exact local
            // Shift-only chord distinct from ordinary Tab and other modifiers.
            Key.Tab when OperatingSystem.IsLinux() && mods == KeyModifiers.Shift && !e.Handled && IsFocused &&
                IsEffectivelyVisible && ReferenceEquals(e.Source, this) && TopLevel.GetTopLevel(this) is not null &&
                ReferenceEquals(_boundSession, Session) && _boundSession is { RemoteHost: null, LifecycleRoute: null,
                    InteractiveRoute: null or { Host: null } } => "\x1B[Z",
            Key.Tab => "\t",
            Key.Escape => "\x1B",
            // The local Linux PTY advertises xterm-256color. Send its plain
            // function keys only for the exact current focused canvas; other
            // modifiers, transports and workspace commands stay unchanged.
            >= Key.F1 and <= Key.F12 when OperatingSystem.IsLinux() && mods == KeyModifiers.None && !e.Handled &&
                IsFocused && IsEffectivelyVisible && ReferenceEquals(e.Source, this) &&
                TopLevel.GetTopLevel(this) is not null && ReferenceEquals(_boundSession, Session) &&
                _boundSession is { RemoteHost: null, LifecycleRoute: null, InteractiveRoute: null or { Host: null } } =>
                    e.Key switch
                    {
                        Key.F1 => "\u001bOP", Key.F2 => "\u001bOQ", Key.F3 => "\u001bOR", Key.F4 => "\u001bOS",
                        Key.F5 => "\u001b[15~", Key.F6 => "\u001b[17~", Key.F7 => "\u001b[18~", Key.F8 => "\u001b[19~",
                        Key.F9 => "\u001b[20~", Key.F10 => "\u001b[21~", Key.F11 => "\u001b[23~", Key.F12 => "\u001b[24~",
                        _ => null
                    },
            Key.Up when OperatingSystem.IsLinux() && mods == KeyModifiers.Alt && IsFocused && !e.Handled =>
                TerminalCursorKeyEncoding.EncodeLinuxAltVertical('A'),
            Key.Down when OperatingSystem.IsLinux() && mods == KeyModifiers.Alt && IsFocused && !e.Handled =>
                TerminalCursorKeyEncoding.EncodeLinuxAltVertical('B'),
            Key.Up => TerminalCursorKeyEncoding.Encode('A', appCursor, mods == KeyModifiers.Control),
            Key.Down => TerminalCursorKeyEncoding.Encode('B', appCursor, mods == KeyModifiers.Control),
            Key.Right when OperatingSystem.IsMacOS() && mods is (KeyModifiers.Alt or KeyModifiers.Meta) =>
                _boundSession.ScreenBuffer.EncodeMacHorizontalCursorKey('C', mods == KeyModifiers.Meta),
            Key.Left when OperatingSystem.IsMacOS() && mods is (KeyModifiers.Alt or KeyModifiers.Meta) =>
                _boundSession.ScreenBuffer.EncodeMacHorizontalCursorKey('D', mods == KeyModifiers.Meta),
            Key.Right => TerminalCursorKeyEncoding.Encode('C', appCursor, mods == KeyModifiers.Control, mods == KeyModifiers.Alt),
            Key.Left => TerminalCursorKeyEncoding.Encode('D', appCursor, mods == KeyModifiers.Control, mods == KeyModifiers.Alt),
            // The local Linux xterm-256color application cursor mode uses
            // SS3 for plain Home/End, just as for the cursor arrows. Keep all
            // modified history shortcuts and other transports unchanged.
            Key.Home or Key.End when appCursor && OperatingSystem.IsLinux() && mods == KeyModifiers.None &&
                !e.Handled && IsFocused && IsEffectivelyVisible && ReferenceEquals(e.Source, this) &&
                TopLevel.GetTopLevel(this) is not null && ReferenceEquals(_boundSession, Session) &&
                _boundSession is { RemoteHost: null, LifecycleRoute: null, InteractiveRoute: null or { Host: null } } =>
                    e.Key == Key.Home ? "\x1BOH" : "\x1BOF",
            Key.Home => "\x1B[H",
            Key.End => "\x1B[F",
            // Plain local Insert is xterm-256color kich1, not a clipboard
            // gesture. Exact modified Insert routes remain separate.
            Key.Insert when OperatingSystem.IsLinux() && mods == KeyModifiers.None && !e.Handled && IsFocused &&
                IsEffectivelyVisible && ReferenceEquals(e.Source, this) && TopLevel.GetTopLevel(this) is not null &&
                ReferenceEquals(_boundSession, Session) && _boundSession is { RemoteHost: null, LifecycleRoute: null,
                    InteractiveRoute: null or { Host: null } } => "\x1B[2~",
            Key.Insert when OperatingSystem.IsLinux() && mods == (KeyModifiers.Control | KeyModifiers.Alt) => "\x1B[2;7~",
            Key.Delete => "\x1B[3~",
            Key.PageUp => "\x1B[5~",
            Key.PageDown => "\x1B[6~",
            _ => null
        };

        if (seq is not null)
        {
            ResetScrollbackPosition();
            ClearTerminalSelection();
            QueueTerminalInput(seq, static (target, value) => target.SendText(value));
            e.Handled = true;
        }
    }

    private async Task CopySelectionAsync()
    {
        if (_retainedSelection is { } retained)
        {
            if (!OwnsTerminalMenuVisit(retained.Visit) ||
                !retained.Visit.Session.ScreenBuffer.IsCurrentRetainedSelection(retained.Capture))
            {
                _retainedSelection = null;
                InvalidateVisual();
                return;
            }
            if (retained.Visit.Window.Clipboard is { } retainedClipboard)
                await retainedClipboard.SetTextAsync(retained.Capture.Text);
            return;
        }
        if (_boundSession is not { } terminal || CaptureTerminalSelection(terminal) is not { Text.Length: > 0 } selected) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(selected.Text);
    }

    private Task PasteClipboardAsync() => TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard
        ? PasteFromAsync(async () => await clipboard.TryGetTextAsync())
        : Task.CompletedTask;

    private Task PasteFromAsync(Func<Task<string?>> readText)
    {
        if (_boundSession is not { } target) return Task.CompletedTask;
        var pendingText = ReadClipboardTextAsync(readText);
        return _inputAttachment.Enqueue(async (owner, cancellation) =>
        {
            var text = await pendingText.WaitAsync(cancellation);
            if (!_inputAttachment.IsCurrent(owner) || string.IsNullOrEmpty(text)) return;
            ResetScrollbackPosition();
            var normalized = NormalizeClipboardPaste(text);
            if (target.ScreenBuffer.BracketedPasteMode)
                await target.SendBracketedPasteAsync(normalized, cancellation);
            else if (!await target.TrySendLargePlainPasteAsync(normalized, cancellation) &&
                _inputAttachment.IsCurrent(owner) && !cancellation.IsCancellationRequested)
                target.SendOwnedClipboardText(normalized, cancellation);
        });
    }

    private static string NormalizeClipboardPaste(string text)
    {
        // Replace pasted C0/DEL controls, including the escape in a paste delimiter.
        // Keep tabs and the existing CR convention. Ordinary typing does not enter here.
        var lines = text.Replace("\r\n", "\r").Replace('\n', '\r');
        foreach (var c in lines)
        {
            if (!ReplaceControl(c)) continue;
            return string.Create(lines.Length, lines, static (output, input) =>
            {
                for (var i = 0; i < input.Length; i++)
                    output[i] = ReplaceControl(input[i]) ? ' ' : input[i];
            });
        }
        return lines;

        static bool ReplaceControl(char value) => value == '\u007f' || value < ' ' && value is not ('\t' or '\r');
    }

    private static async Task<string?> ReadClipboardTextAsync(Func<Task<string?>> readText)
    {
        try { return await readText(); }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or IOException) { return null; }
    }

    private void QueueTerminalInput<T>(T input, Action<TerminalTab, T> send)
    {
        if (_boundSession is not { } target) return;
        _inputAttachment.Send(target, input, send, static error => AppDiagnostics.Event("terminal.input_dispatch_failed", error));
    }

    private (int Row, int Col) PointToCell(Point p)
    {
        var row = Math.Max(0, (int)((p.Y - PaddingY) / _cellHeight));
        var col = Math.Max(0, (int)((p.X - PaddingX) / _cellWidth));
        return (row, col);
    }

    private bool ProjectDraggingSelection()
    {
        if (!_selecting || _dragAnchorLost) return !_dragAnchorLost;
        if (_dragStartRow is not { } anchor) return true;
        if (_selStart is not { } start || _boundSession?.ScreenBuffer.FindDragRow(anchor, _scrollOffset) is not { } row)
        {
            _dragAnchorLost = true;
            ClearTerminalSelection();
            return false;
        }

        _selStart = (row, start.Col);
        if (_clickSpanAnchor is { } clicked)
            _clickSpanAnchor = (row, clicked.Col);
        return true;
    }

    private void ClearTerminalSelection(bool preserveRetained = false)
    {
        if (_selecting) _dragAnchorLost = true;
        _dragStartRow = _dragEndRow = null;
        _selStart = _selEnd = _clickSpanAnchor = null;
        _wordDrag = null;
        if (!preserveRetained) _retainedSelection = null;
        _completedSelectionText = null;
    }

    private (int LineStart, int LineEnd, string Text)? CaptureTerminalSelection(TerminalTab terminal)
    {
        var offset = _scrollOffset;
        var frame = terminal.ScreenBuffer.GetAlignedDragSnapshot(offset, _dragStartRow, _dragEndRow,
            out var first, out var last);
        if (!TryGetOrderedSelection(first, last, out var sr, out var sc, out var er, out var ec))
            return null;
        var selected = VtScreenBuffer.CaptureTextInSnapshot(frame, sr, sc, er, ec, offset);
        // A PTY write can race the next paint. Never export new content from
        // the same physical rows on the strength of an older selection.
        if (_completedSelectionText is not { } expected ||
            string.Equals(selected.Text, expected, StringComparison.Ordinal))
            return selected;
        ClearTerminalSelection();
        InvalidateVisual();
        return null;
    }

    private bool TryGetOrderedSelection(int? first, int? last, out int sr, out int sc, out int er, out int ec)
    {
        sr = sc = er = ec = 0;
        if (_dragAnchorLost || _selStart is not { } a || _selEnd is not { } b ||
            _dragStartRow is not null && first is null || _dragEndRow is not null && last is null) return false;
        a.Row = first ?? a.Row;
        b.Row = last ?? b.Row;
        if (a == b && _clickSpanAnchor is null) return false;
        if (a.Row < b.Row || (a.Row == b.Row && a.Col <= b.Col))
            (sr, sc, er, ec) = (a.Row, a.Col, b.Row, b.Col);
        else
            (sr, sc, er, ec) = (b.Row, b.Col, a.Row, a.Col);
        return true;
    }

    private static bool IsCellSelected(int r, int c, int sr, int sc, int er, int ec)
    {
        if (r < sr || r > er) return false;
        if (r == sr && c < sc) return false;
        if (r == er && c > ec) return false;
        return true;
    }
}
