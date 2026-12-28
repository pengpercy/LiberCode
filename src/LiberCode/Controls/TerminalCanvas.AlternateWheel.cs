using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class TerminalCanvas
{
    private sealed class AlternateWheelVisit(MainWindowViewModel workspace, TerminalTab tab, Window window,
        Visual[] ancestors, TerminalAlternateWheelMode? mode, TerminalTrackedWheelMode? trackedMode,
        Size mountedSize, double cellWidth, double cellHeight, object inputAttachment, int attachmentVisit)
    {
        internal MainWindowViewModel Workspace { get; } = workspace;
        internal TerminalTab Tab { get; } = tab;
        internal Window Window { get; } = window;
        internal Visual[] Ancestors { get; } = ancestors;
        internal TerminalAlternateWheelMode? Mode { get; } = mode;
        internal TerminalTrackedWheelMode? TrackedMode { get; } = trackedMode;
        internal int Rows => TrackedMode?.Rows ?? Mode!.Value.Rows;
        internal Size MountedSize { get; } = mountedSize;
        internal double CellWidth { get; } = cellWidth;
        internal double CellHeight { get; } = cellHeight;
        internal double Scaling { get; } = window.RenderScaling;
        internal object Attachment { get; } = inputAttachment;
        internal int AttachmentVisit { get; } = attachmentVisit;
        internal long WorkspaceVisit { get; } = workspace.ComposerDraftVisit;
        internal object? Route { get; } = tab.InteractiveRoute;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal double Remainder;
        internal int Pending;
        internal bool Canceling;
    }
    private AlternateWheelVisit? _alternateWheelVisit;
    private int _alternateWheelPending;

    private AlternateWheelVisit? CaptureAlternateWheelVisit(PointerWheelEventArgs args, out (int Row, int Col)? trackedCell)
    {
        trackedCell = null;
        if (!OperatingSystem.IsLinux() || args.Handled || args.Pointer.Type != PointerType.Mouse ||
            args.KeyModifiers != KeyModifiers.None || !double.IsFinite(args.Delta.Y) || args.Delta.Y == 0 ||
            !ReferenceEquals(args.Source, this) || args.Pointer.Captured is not null ||
            DataContext is not MainWindowViewModel workspace || _boundSession is not { } tab ||
            TopLevel.GetTopLevel(this) is not Window window || !OwnsWheelTarget(workspace, tab, window) ||
            !OwnsWheelPoint(args.GetPosition(this), window))
        {
            RetireAlternateWheelVisit();
            return null;
        }

        // Application tracking takes precedence over alternate cursor input.
        // Only the painted live SGR cell route is admitted here; other mouse
        // encodings and an explicitly scrolled-back viewport stay unchanged.
        var trackedMode = tab.ScreenBuffer.CaptureTrackedWheelMode();
        var mode = trackedMode is null ? tab.ScreenBuffer.CaptureAlternateWheelMode() : null;
        if (trackedMode is { } tracked)
        {
            if (_scrollOffset != 0 || !TryTrackedWheelCell(args.GetPosition(this), tracked, out var cell))
            {
                RetireAlternateWheelVisit();
                return null;
            }
            trackedCell = cell;
        }
        else if (mode is null)
        {
            RetireAlternateWheelVisit();
            return null;
        }
        if (_alternateWheelVisit is { } current && current.Mode == mode && current.TrackedMode == trackedMode &&
            CurrentAlternateWheel(current)) return current;
        RetireAlternateWheelVisit();
        var ancestors = this.GetVisualAncestors().Prepend(this).Distinct().ToArray();
        var visit = new AlternateWheelVisit(workspace, tab, window, ancestors, mode, trackedMode,
            Bounds.Size, _cellWidth, _cellHeight, _inputAttachment.Capture(), _terminalAttachmentVisit);
        _alternateWheelVisit = visit;
        foreach (var ancestor in ancestors) ancestor.PropertyChanged += AlternateWheelVisibilityChanged;
        window.Deactivated += AlternateWheelWindowDeactivated;
        if (trackedMode is not null) window.ScalingChanged += TrackedWheelWindowScalingChanged;
        workspace.PropertyChanged += AlternateWheelWorkspaceChanged;
        workspace.Terminals.CollectionChanged += AlternateWheelCollectionChanged;
        workspace.Projects.CollectionChanged += AlternateWheelCollectionChanged;
        return visit;
    }

    private bool OwnsWheelTarget(MainWindowViewModel owner, TerminalTab tab, Window window) =>
        ReferenceEquals(DataContext, owner) && ReferenceEquals(_boundSession, tab) && ReferenceEquals(Session, tab) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), window) && window.IsActive && IsFocused &&
        ReferenceEquals(window.FocusManager?.GetFocusedElement(), this) && IsEffectivelyVisible &&
        IsEffectivelyEnabled && this.IsAttachedToVisualTree() && ContextMenu?.IsOpen != true &&
        !_selecting && _mouseDown is null && owner.OwnsInspectorCycleTerminal(tab) &&
        owner.OwnsLocalTerminalMouse(tab);

    private bool OwnsWheelPoint(Point point, Window root) =>
        ContainsPrintedWebPoint(point) && this.TranslatePoint(point, root) is { } rootPoint &&
        ReferenceEquals(root.InputHitTest(rootPoint), this);

    private bool CurrentAlternateWheel(AlternateWheelVisit visit) =>
        ReferenceEquals(_alternateWheelVisit, visit) && visit.AttachmentVisit == _terminalAttachmentVisit &&
        _inputAttachment.IsCurrent(visit.Attachment) && visit.Workspace.ComposerDraftVisit == visit.WorkspaceVisit &&
        ReferenceEquals(visit.Route, visit.Tab.InteractiveRoute) && OwnsWheelTarget(visit.Workspace, visit.Tab, visit.Window) &&
        (visit.TrackedMode is { } tracked
            ? _scrollOffset == 0 && tracked == visit.Tab.ScreenBuffer.CaptureTrackedWheelMode() &&
                visit.MountedSize == Bounds.Size && visit.CellWidth == _cellWidth && visit.CellHeight == _cellHeight &&
                visit.Scaling == visit.Window.RenderScaling
            : visit.Mode == visit.Tab.ScreenBuffer.CaptureAlternateWheelMode());

    private bool TryTrackedWheelCell(Point point, TerminalTrackedWheelMode mode, out (int Row, int Col) cell)
    {
        cell = default;
        if (_cellWidth is not (> 0 and <= 64) || _cellHeight is not (> 0 and <= 64) ||
            !ContainsPrintedWebPoint(point)) return false;
        var x = point.X - PaddingX;
        var y = point.Y - PaddingY;
        if (!(x >= 0 && x < mode.Columns * _cellWidth && y >= 0 && y < mode.Rows * _cellHeight))
            return false;
        cell = ((int)(y / _cellHeight), (int)(x / _cellWidth));
        return true;
    }

    private bool CurrentWheelPoint(PointerWheelEventArgs args, AlternateWheelVisit visit, (int Row, int Col)? trackedCell)
    {
        var point = args.GetPosition(this);
        return OwnsWheelPoint(point, visit.Window) && (visit.TrackedMode is { } tracked
            ? trackedCell is not null && TryTrackedWheelCell(point, tracked, out var cell) && cell == trackedCell.Value
            : trackedCell is null);
    }

    private void HandleAlternateWheel(PointerWheelEventArgs args, AlternateWheelVisit visit, (int Row, int Col)? trackedCell)
    {
        // A once-admitted wheel action cannot move or write to a replacement
        // after earlier pointer/hover or synchronous viewport callbacks.
        if (args.Handled) { RetireExactAlternateWheel(visit); return; }
        args.Handled = true;
        if (!CurrentAlternateWheel(visit) || !CurrentWheelPoint(args, visit, trackedCell))
        {
            RetireExactAlternateWheel(visit);
            return;
        }

        // Preserve the established native three-rows/detent normalization.
        // No more than one current viewport of arrows per event, even for
        // extreme finite deltas. Fractions belong only to this exact visit.
        var scaled = Math.Clamp(args.Delta.Y * 3, -visit.Rows, visit.Rows);
        var total = Math.Clamp(scaled + visit.Remainder, -visit.Rows, visit.Rows);
        var rows = (int)total;
        visit.Remainder = total - rows;
        if (rows == 0) return;

        if (visit.TrackedMode is null) ResetScrollbackPosition();
        if (!CurrentAlternateWheel(visit) || !CurrentWheelPoint(args, visit, trackedCell))
        {
            RetireExactAlternateWheel(visit);
            return;
        }
        if (_alternateWheelPending >= 8) return;
        ClearTerminalSelection();
        ++_alternateWheelPending;
        ++visit.Pending;
        _ = Write();

        async Task Write()
        {
            try
            {
                await _inputAttachment.Enqueue(async (attachment, token) =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, visit.Cancellation.Token);
                    Task? sent = null;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!linked.IsCancellationRequested && ReferenceEquals(attachment, visit.Attachment) &&
                            CurrentAlternateWheel(visit))
                            sent = visit.TrackedMode is { } tracked && trackedCell is { } cell
                                ? visit.Tab.SendOwnedTrackedWheelAsync(tracked, cell.Row, cell.Col, rows, linked.Token)
                                : visit.Mode is { } ordinary ? visit.Tab.SendOwnedAlternateWheelAsync(ordinary, rows, linked.Token)
                                    : null;
                    });
                    if (sent is not null) await sent;
                });
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
            finally
            {
                --_alternateWheelPending;
                if (--visit.Pending == 0 && !ReferenceEquals(_alternateWheelVisit, visit) && !visit.Canceling)
                    visit.Cancellation.Dispose();
            }
        }
    }

    private void AlternateWheelVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if ((change.Property == Visual.IsVisibleProperty || change.Property == InputElement.IsEnabledProperty) && sender is Visual visual &&
            _alternateWheelVisit is { } visit && visit.Ancestors.Any(owner => ReferenceEquals(owner, visual)))
            RetireExactAlternateWheel(visit);
    }

    private void AlternateWheelWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_alternateWheelVisit is not { } visit || !ReferenceEquals(sender, visit.Workspace)) return;
        // Exact owner changes retire the visit even if a later synchronous
        // callback restores value-equal state before the PTY gate opens.
        if (args.PropertyName is null or "" or "CurrentProject" or "InspectorWorkingDirectory" or
            nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject) or
            nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveTerminal) or
            nameof(MainWindowViewModel.SecondaryTerminal) or nameof(MainWindowViewModel.IsTerminalOpen) or
            nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsInspectorTerminal) or
            nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.Overlay) or nameof(MainWindowViewModel.IsOverlayOpen) or
            nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsModelPickerOpen) or
            nameof(MainWindowViewModel.IsComposerMenuOpen) or nameof(MainWindowViewModel.HasProviderQuestion) or
            nameof(MainWindowViewModel.HasPendingPreviewAction) or nameof(MainWindowViewModel.IsTerminalSplitHorizontal) or
            nameof(MainWindowViewModel.IsTerminalSplitVertical) or "IsImportedPreview" or "IsStaticPreview" or
            "IsOrchestrationClosing")
            RetireExactAlternateWheel(visit);
    }

    private void AlternateWheelCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_alternateWheelVisit is { } visit && (ReferenceEquals(sender, visit.Workspace.Terminals) ||
            ReferenceEquals(sender, visit.Workspace.Projects))) RetireExactAlternateWheel(visit);
    }

    private void AlternateWheelWindowDeactivated(object? sender, EventArgs args)
    {
        if (_alternateWheelVisit is { } visit && ReferenceEquals(sender, visit.Window)) RetireExactAlternateWheel(visit);
    }

    private void TrackedWheelWindowScalingChanged(object? sender, EventArgs args)
    {
        if (_alternateWheelVisit is { TrackedMode: not null } visit && ReferenceEquals(sender, visit.Window))
            RetireExactAlternateWheel(visit);
    }

    private void RetireTrackedWheelVisit()
    {
        if (_alternateWheelVisit is { TrackedMode: not null } visit) RetireExactAlternateWheel(visit);
    }

    private void RetireExactAlternateWheel(AlternateWheelVisit visit)
    {
        if (ReferenceEquals(_alternateWheelVisit, visit)) RetireAlternateWheelVisit();
    }

    private void RetireAlternateWheelVisit()
    {
        if (_alternateWheelVisit is not { } visit) return;
        _alternateWheelVisit = null;
        foreach (var ancestor in visit.Ancestors) ancestor.PropertyChanged -= AlternateWheelVisibilityChanged;
        visit.Window.Deactivated -= AlternateWheelWindowDeactivated;
        if (visit.TrackedMode is not null) visit.Window.ScalingChanged -= TrackedWheelWindowScalingChanged;
        visit.Workspace.PropertyChanged -= AlternateWheelWorkspaceChanged;
        visit.Workspace.Terminals.CollectionChanged -= AlternateWheelCollectionChanged;
        visit.Workspace.Projects.CollectionChanged -= AlternateWheelCollectionChanged;
        if (visit.Pending == 0) visit.Cancellation.Dispose();
        else
        {
            visit.Canceling = true;
            try { visit.Cancellation.Cancel(); }
            finally
            {
                visit.Canceling = false;
                if (visit.Pending == 0) visit.Cancellation.Dispose();
            }
        }
    }
}
