using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _diffReadingOwner;
    private MainWindowViewModel.DiffReadingScope? _visibleDiffReadingRoute;
    private MainWindowViewModel.DiffReadingMemoryScope? _visibleDiffReadingScope;
    private int? _restoredDiffReadingFrame;
    private bool _diffReadingRestored;
    private sealed record PendingReadingBody(MainWindowViewModel Owner, MainWindowViewModel.DiffReadingMemoryScope Scope,
        long Visit, int FrameRequest);
    private PendingReadingBody? _pendingReadingBody;
    private sealed record ProvisionalReadingInput(MainWindowViewModel Owner, MainWindowViewModel.DiffReadingScope Route,
        long Visit, int FrameRequest);
    private ProvisionalReadingInput? _provisionalReadingInput;

    private void WireDiffReadingInput()
    {
        var scroll = InspectorDiffScroll;
        scroll.AddHandler(PointerWheelChangedEvent, (_, args) =>
        {
            if (args.Delta.Y != 0 && (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == 0 &&
                args.Source is Visual source && source.FindAncestorOfType<ScrollViewer>(includeSelf: true) is { } nearest &&
                (ReferenceEquals(nearest, scroll) || IsCurrentDiffWrapWheelSource(nearest)))
                KeepUserPosition();
        }, RoutingStrategies.Tunnel);
        scroll.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.GetCurrentPoint(scroll).Properties.IsLeftButtonPressed && args.Source is Visual source &&
                source.FindAncestorOfType<ScrollBar>(includeSelf: true) is { Orientation: Avalonia.Layout.Orientation.Vertical } bar &&
                bar.FindAncestorOfType<ScrollViewer>() == scroll) KeepUserPosition();
        }, RoutingStrategies.Tunnel);

        // A tracked-only frame already scrolls. User input supersedes both
        // the pending jump and remount restoration; geometry changes do not.
        void KeepUserPosition()
        {
            if (!scroll.IsEffectivelyVisible || scroll.ScrollBarMaximum.Y <= 0 ||
                _workspace is not { CurrentDiffReadingScope: { } scope } owner) return;
            var memory = owner.CurrentDiffReadingMemoryScope;
            var pendingBody = owner.CurrentDiffReadingMemoryFrame is { } complete && memory is { } key &&
                _pendingReadingBody == new PendingReadingBody(owner, key, owner.ComposerDraftVisit, complete);
            var cancelledReveal = owner.CancelDeferredDiffReveal();
            if (memory is null && owner.CurrentDiffBodyFrameRequest is { } provisional)
                _provisionalReadingInput = new(owner, scope, owner.ComposerDraftVisit, provisional);
            if (!cancelledReveal && !pendingBody) return;
            _pendingReadingBody = null;
            if (memory is not { } owned || owner.CurrentDiffReadingMemoryFrame is not { } frame) return;
            _diffReadingOwner = owner;
            _visibleDiffReadingRoute = scope;
            _visibleDiffReadingScope = owned;
            _restoredDiffReadingFrame = frame;
            _diffReadingRestored = true;
        }
    }

    private void RestoreDiffReadingOffset(object? sender, EventArgs args)
    {
        var scroll = InspectorDiffScroll;
        var route = _workspace?.CurrentDiffReadingScope;
        if (!ReferenceEquals(_diffReadingOwner, _workspace) || _visibleDiffReadingRoute != route)
        {
            _diffReadingOwner = _workspace;
            _visibleDiffReadingRoute = route;
            _visibleDiffReadingScope = null;
            _restoredDiffReadingFrame = null;
            _diffReadingRestored = false;
            _pendingReadingBody = null;
            _provisionalReadingInput = null;
        }

        // An intervening foreign tracked-only frame can clamp the viewport even
        // if it never completes. Returning to the prior comparison must still
        // restore its last real position, unlike an ordinary same-scope refresh.
        if (_visibleDiffReadingScope is { } visible && _workspace?.CurrentProvisionalDiffReadingScope is { } provisional &&
            provisional != visible)
        {
            _restoredDiffReadingFrame = null;
            _diffReadingRestored = false;
            _pendingReadingBody = null;
        }

        if (route is null || !scroll.IsEffectivelyVisible || !scroll.IsAttachedToVisualTree() ||
            _workspace is not { CurrentDiffReadingMemoryScope: { } memory, CurrentDiffReadingMemoryFrame: { } frame } owner ||
            scroll.Viewport.Height <= 0 || !scroll.IsArrangeValid) return;

        if (_visibleDiffReadingScope != memory)
        {
            _visibleDiffReadingScope = memory;
            _restoredDiffReadingFrame = null;
            _diffReadingRestored = false;
            _pendingReadingBody = null;
        }
        if (_pendingReadingBody is { } pendingReading && pendingReading.FrameRequest != frame)
            _pendingReadingBody = null;
        // A real user scroll in the tracked frame of this exact request wins
        // over restoration, but that frame itself cannot update the memory.
        if (_provisionalReadingInput == new ProvisionalReadingInput(owner, route.Value, owner.ComposerDraftVisit, frame))
            _diffReadingRestored = true;
        _provisionalReadingInput = null;
        if (owner.DeferredDiffPath is { } path)
        {
            // Only the final scoped projection can resolve this request. An
            // absent, filtered or ambiguous path must not jump on a later edit.
            var matches = owner.InspectorDiffFiles.Where(row => row.PreviewPath is { } candidate &&
                ProjectWorkspace.PathComparer.Equals(path, candidate)).Take(2).ToArray();
            if (matches is [{ IsShown: true } target])
            {
                if (owner.DeferredDiffAddition is { } addition)
                    TryRevealDiffAddition(owner, route.Value, memory, frame, target, addition.Receipt, addition.Number);
                else
                    TryRevealDiffHeader(owner, route.Value, target);
                return; // Pending if the requested native body or header isn't arranged.
            }
            owner.CancelDeferredDiffReveal();
        }
        _pendingDiffAddition = null;
        if (_diffReadingRestored)
        {
            _restoredDiffReadingFrame = frame;
            return;
        }
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var remembered = owner.GetDiffReadingPosition(memory);
        var currentBodyFrame = scroll.IsArrangeValid && owner.CurrentDiffBodyFrameRequest is not null;
        // A fresh authoritative projection may now fit entirely. Keep the
        // initial-layout guard for provisional or non-deferred projections.
        if (max == 0 && remembered.Offset > 0 && !currentBodyFrame) return;
        var offset = remembered.Offset;
        if (remembered.Anchor is { } anchor)
        {
            // A retained line anchor is not absent just because its expanded
            // file body has not yet been presented. Bring its header into the
            // viewport so the bounded presentation pass can do the work, then
            // use the existing exact line/marker restoration on the next layout.
            var candidate = owner.InspectorDiffFiles.Where(row => row.IsShown &&
                string.Equals(row.RelativePath, anchor.Path, StringComparison.Ordinal)).Take(2).ToArray();
            if (candidate is [{ IsDiffBodyPresentationPending: true } pending] &&
                owner.CurrentDiffBodyFrameRequest == frame)
            {
                _pendingReadingBody = new(owner, memory, owner.ComposerDraftVisit, frame);
                if (FindArrangedDiffHeader(pending)?.TranslatePoint(default, scroll) is { } pendingOrigin &&
                    double.IsFinite(pendingOrigin.Y))
                    scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + pendingOrigin.Y, 0, max));
                return;
            }
            // If a line vanished or is ambiguous, keep the existing pixel fallback.
            var matching = VisibleDiffLines(scroll).Where(line =>
                line.Path == anchor.Path && line.Number == anchor.Number && line.Marker == anchor.Marker).Take(2).ToArray();
            if (matching.Length == 1)
                offset = scroll.Offset.Y + matching[0].Top - anchor.Top;
        }
        _pendingReadingBody = null;
        _restoredDiffReadingFrame = frame;
        _diffReadingRestored = true;
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(offset, 0, max));
    }

    private sealed record DiffJumpOpening(Flyout Flyout, StackPanel Content, MainWindowViewModel Workspace,
        MainWindowViewModel.DiffReadingScope Scope, long Visit, string Compare, int Frame);
    private DiffJumpOpening? _diffJumpOpening;

    private void DiffJumpOpened(object? sender, EventArgs args)
    {
        _diffJumpOpening = null;
        if (sender is not Flyout { IsOpen: true, Content: StackPanel content } flyout ||
            !ReferenceEquals(flyout, DiffJumpToFile.Flyout) ||
            _workspace is not { CurrentDiffJumpFrame: { } frame, CurrentDiffReadingScope: { } scope } owner) return;
        var opening = new DiffJumpOpening(flyout, content, owner, scope, owner.ComposerDraftVisit,
            owner.DiffCompareRef, frame);
        _diffJumpOpening = opening;
        RefreshDiffJumpBatch(opening);
        var initialFocus = TopLevel.GetTopLevel(content)?.FocusManager?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsDiffJumpOpening(opening)) return;
            var focus = TopLevel.GetTopLevel(content)?.FocusManager?.GetFocusedElement();
            if (focus is Visual focused && content.IsVisualAncestorOf(focused) &&
                !ReferenceEquals(focus, initialFocus) && focused is not CheckBox { Name: "DiffFolderCollapseMode" })
                return;
            if (CurrentDiffJumpButtons(opening).FirstOrDefault() is { } first)
                FocusDiffJumpRow(first);
        }, DispatcherPriority.Input);
    }

    private void DiffJumpClosed(object? sender, EventArgs args)
    {
        if (_diffJumpOpening is { } opening && ReferenceEquals(sender, opening.Flyout))
        {
            ClearDiffJumpBatch(opening);
            _diffJumpOpening = null;
        }
    }

    private bool OwnsDiffJumpOpening(DiffJumpOpening opening) =>
        HasCurrentDiffJumpOpening(opening) && opening.Content.IsEffectivelyVisible;

    private bool HasCurrentDiffJumpOpening(DiffJumpOpening opening) =>
        ReferenceEquals(opening, _diffJumpOpening) && ReferenceEquals(opening.Workspace, _workspace) &&
        ReferenceEquals(opening.Flyout, DiffJumpToFile.Flyout) && opening.Flyout.IsOpen &&
        ReferenceEquals(opening.Flyout.Content, opening.Content) &&
        opening.Workspace.CurrentDiffJumpFrame == opening.Frame &&
        opening.Workspace.CurrentDiffReadingScope == opening.Scope &&
        opening.Workspace.ComposerDraftVisit == opening.Visit && opening.Workspace.DiffCompareRef == opening.Compare;

    private void RetireDiffJumpOpening()
    {
        if (_diffJumpOpening is not { } opening) return;
        _diffJumpOpening = null;
        ClearDiffJumpBatch(opening);
        if (opening.Flyout.IsOpen) opening.Flyout.Hide();
    }

    private static Button? DiffJumpBatchButton(DiffJumpOpening opening) =>
        opening.Content.Children.OfType<Button>().SingleOrDefault(button => button.Name == "ToggleAllDiffJumpFolders");

    private static void ClearDiffJumpBatch(DiffJumpOpening opening)
    {
        if (DiffJumpBatchButton(opening) is not { } button) return;
        button.Tag = null;
        button.IsEnabled = false;
        button.IsVisible = false;
    }

    private void RefreshDiffJumpBatch(DiffJumpOpening opening)
    {
        if (!HasCurrentDiffJumpOpening(opening) ||
            DiffJumpBatchButton(opening) is not { } button) return;
        if (opening.Workspace.DiffJumpBatchExpand is not { } expand)
        {
            ClearDiffJumpBatch(opening);
            return;
        }
        var label = UiText.T(expand ? "展开所有文件夹" : "折叠所有文件夹");
        button.Tag = expand;
        button.Content = label;
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        button.IsEnabled = true;
        button.IsVisible = true;
    }

    private void ToggleAllDiffJumpFoldersClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: bool expand } button ||
            _diffJumpOpening is not { } opening || !OwnsDiffJumpOpening(opening) ||
            !ReferenceEquals(button, DiffJumpBatchButton(opening)) || !button.IsAttachedToVisualTree() ||
            !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible || !opening.Content.IsVisualAncestorOf(button))
            return;
        opening.Workspace.ToggleAllDiffJumpFolders(expand);
    }

    private static IEnumerable<Button> CurrentDiffJumpButtons(DiffJumpOpening opening)
    {
        var owner = opening.Workspace;
        var currentFiles = new HashSet<DiffFileGroupViewModel>(owner.InspectorDiffFiles, ReferenceEqualityComparer.Instance);
        foreach (var button in opening.Content.GetVisualDescendants().OfType<Button>())
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || !button.Focusable ||
                !button.GetVisualAncestors().OfType<Grid>().Any(row => row.Name == "DiffJumpRow"))
                continue;
            if (button is ToggleButton { Name: "ToggleDiffJumpDirectory", DataContext: DiffJumpRow directory } &&
                owner.OwnsCurrentDiffJumpDirectory(directory) ||
                button is { Name: "DiffJumpFile", DataContext: DiffFileGroupViewModel { IsShown: true } file } &&
                currentFiles.Contains(file))
                yield return button;
        }
    }

    private static void FocusDiffJumpRow(Button target)
    {
        if (target.Focus(NavigationMethod.Directional)) target.BringIntoView();
    }

    private void HandleDiffJumpKeys(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.KeyModifiers != KeyModifiers.None || args.Key is not (Key.Up or Key.Down) ||
            _diffJumpOpening is not { } opening || !ReferenceEquals(sender, opening.Content) ||
            !OwnsDiffJumpOpening(opening) ||
            TopLevel.GetTopLevel(opening.Content)?.FocusManager?.GetFocusedElement() is not Button focused)
            return;
        var buttons = CurrentDiffJumpButtons(opening).ToArray();
        var index = Array.IndexOf(buttons, focused);
        if (index < 0) return;
        args.Handled = true;
        var next = Math.Clamp(index + (args.Key == Key.Up ? -1 : 1), 0, buttons.Length - 1);
        if (next != index) FocusDiffJumpRow(buttons[next]);
    }

    private void ToggleDiffJumpDirectoryClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { DataContext: DiffJumpRow row } button ||
            _diffJumpOpening is not { } restore || !OwnsDiffJumpOpening(restore) ||
            !CurrentDiffJumpButtons(restore).Contains(button)) return;
        var restoreFocus = button.IsFocused;
        restore.Workspace.ToggleDiffJumpFolder(row);
        if (!restoreFocus) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsDiffJumpOpening(restore)) return;
            var focus = TopLevel.GetTopLevel(restore.Content)?.FocusManager?.GetFocusedElement();
            if (focus is Visual focused && !ReferenceEquals(focus, sender) && restore.Content.IsVisualAncestorOf(focused))
                return;
            var replacement = CurrentDiffJumpButtons(restore).OfType<ToggleButton>().FirstOrDefault(button =>
                button.DataContext is DiffJumpRow candidate && candidate.Node.Path == row.Node.Path);
            if (replacement is not null) FocusDiffJumpRow(replacement);
        }, DispatcherPriority.Input);
    }

    private void JumpToDiffFileClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: DiffFileGroupViewModel { IsShown: true } file } button ||
            _diffJumpOpening is not { } opening || !OwnsDiffJumpOpening(opening) ||
            !CurrentDiffJumpButtons(opening).Contains(button)) return;
        if (TryRevealDiffHeader(opening.Workspace, opening.Scope, file)) opening.Flyout.Hide();
    }

    private bool TryRevealDiffHeader(MainWindowViewModel owner, MainWindowViewModel.DiffReadingScope scope,
        DiffFileGroupViewModel file)
    {
        var scroll = InspectorDiffScroll;
        if (!scroll.IsEffectivelyVisible || scroll.Viewport.Height <= 0 || !scroll.IsArrangeValid ||
            !ReferenceEquals(_workspace, owner) || owner.CurrentDiffReadingScope != scope ||
            owner.CurrentDiffReadingMemoryScope is not { } memory || owner.CurrentDiffReadingMemoryFrame is not { } frame ||
            !file.IsShown || !owner.InspectorDiffFiles.Contains(file)) return false;
        if (FindArrangedDiffHeader(file)?.TranslatePoint(default, scroll) is not { } origin ||
            !double.IsFinite(origin.Y)) return false;

        // Navigate the existing diff viewport, not the selection, file viewer
        // or disclosure. Equal basenames or display labels never choose a row.
        var y = Math.Clamp(scroll.Offset.Y + origin.Y, 0, scroll.ScrollBarMaximum.Y);
        owner.CancelDeferredDiffReveal();
        _pendingReadingBody = null;
        _diffReadingOwner = owner;
        _visibleDiffReadingRoute = scope;
        _visibleDiffReadingScope = memory;
        _restoredDiffReadingFrame = frame;
        _diffReadingRestored = true;
        owner.SetDiffReadingPosition(memory, y, anchor: null);
        scroll.Offset = new Vector(scroll.Offset.X, y);
        return true;
    }

    private StackPanel? FindArrangedDiffHeader(DiffFileGroupViewModel file) =>
        InspectorDiffScroll.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(panel =>
            panel.Name == "DiffChangeFileRow" && panel.IsEffectivelyVisible && panel.IsArrangeValid &&
            panel.Bounds.Height > 0 && ReferenceEquals(panel.DataContext, file));

    private void RememberDiffReadingOffset(object? sender, ScrollChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || !ReferenceEquals(args.Source, scroll) ||
            _diffNoWrap || _diffWrapAnchor is not null || !scroll.IsEffectivelyVisible || !_diffReadingRestored ||
            !ReferenceEquals(_diffReadingOwner, _workspace) ||
            _workspace is not { CurrentDiffReadingMemoryScope: { } scope, CurrentDiffReadingMemoryFrame: { } frame } owner ||
            scope != _visibleDiffReadingScope || frame != _restoredDiffReadingFrame ||
            args.OffsetDelta.Y == 0 || args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0) return;

        // Geometry-only changes can clamp the offset but don't choose a new reading location.
        var anchor = VisibleDiffLines(scroll, inViewport: true)
            .Select(line => (MainWindowViewModel.DiffReadingAnchor?)line).FirstOrDefault();
        owner.SetDiffReadingPosition(scope, scroll.Offset.Y, anchor);
    }

    private static IEnumerable<MainWindowViewModel.DiffReadingAnchor> VisibleDiffLines(ScrollViewer scroll, bool inViewport = false)
    {
        foreach (var row in scroll.GetVisualDescendants().OfType<Grid>())
        {
            if (row.Name != "DiffChangeLineRow" || !row.IsEffectivelyVisible || row.Bounds.Height <= 0 ||
                row.DataContext is not DiffLine { Number.Length: > 0 } line ||
                row.TranslatePoint(default, scroll) is not { } point ||
                (inViewport && (point.Y + row.Bounds.Height <= 0 || point.Y >= scroll.Viewport.Height))) continue;
            if (row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")
                    ?.DataContext is DiffFileGroupViewModel file)
                yield return new(file.RelativePath, line.Number, line.Marker, point.Y);
        }
    }
}
