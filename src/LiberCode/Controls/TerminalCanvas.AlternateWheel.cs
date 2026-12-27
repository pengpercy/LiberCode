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
        Visual[] ancestors, TerminalAlternateWheelMode mode, object inputAttachment, int attachmentVisit)
    {
        internal MainWindowViewModel Workspace { get; } = workspace;
        internal TerminalTab Tab { get; } = tab;
        internal Window Window { get; } = window;
        internal Visual[] Ancestors { get; } = ancestors;
        internal TerminalAlternateWheelMode Mode { get; } = mode;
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

    private AlternateWheelVisit? CaptureAlternateWheelVisit(PointerWheelEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.Handled || args.Pointer.Type != PointerType.Mouse ||
            args.KeyModifiers != KeyModifiers.None || !double.IsFinite(args.Delta.Y) || args.Delta.Y == 0 ||
            !ReferenceEquals(args.Source, this) || args.Pointer.Captured is not null ||
            DataContext is not MainWindowViewModel workspace || _boundSession is not { } tab ||
            TopLevel.GetTopLevel(this) is not Window window || !OwnsWheelTarget(workspace, tab, window) ||
            !OwnsWheelPoint(args.GetPosition(this), window) ||
            tab.ScreenBuffer.CaptureAlternateWheelMode() is not { } mode)
        {
            RetireAlternateWheelVisit();
            return null;
        }

        if (_alternateWheelVisit is { } current && current.Mode == mode && CurrentAlternateWheel(current))
            return current;
        RetireAlternateWheelVisit();
        var ancestors = this.GetVisualAncestors().Prepend(this).Distinct().ToArray();
        var visit = new AlternateWheelVisit(workspace, tab, window, ancestors, mode,
            _inputAttachment.Capture(), _terminalAttachmentVisit);
        _alternateWheelVisit = visit;
        foreach (var ancestor in ancestors) ancestor.PropertyChanged += AlternateWheelVisibilityChanged;
        window.Deactivated += AlternateWheelWindowDeactivated;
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
        visit.Mode == visit.Tab.ScreenBuffer.CaptureAlternateWheelMode();

    private void HandleAlternateWheel(PointerWheelEventArgs args, AlternateWheelVisit visit)
    {
        // A once-admitted wheel action cannot move or write to a replacement
        // after earlier pointer/hover or synchronous viewport callbacks.
        if (args.Handled) { RetireExactAlternateWheel(visit); return; }
        args.Handled = true;
        if (!CurrentAlternateWheel(visit) || !OwnsWheelPoint(args.GetPosition(this), visit.Window))
        {
            RetireExactAlternateWheel(visit);
            return;
        }

        // Preserve the established native three-rows/detent normalization.
        // No more than one current viewport of arrows per event, even for
        // extreme finite deltas. Fractions belong only to this exact visit.
        var scaled = Math.Clamp(args.Delta.Y * 3, -visit.Mode.Rows, visit.Mode.Rows);
        var total = Math.Clamp(scaled + visit.Remainder, -visit.Mode.Rows, visit.Mode.Rows);
        var rows = (int)total;
        visit.Remainder = total - rows;
        if (rows == 0) return;

        ResetScrollbackPosition();
        if (!CurrentAlternateWheel(visit) || !OwnsWheelPoint(args.GetPosition(this), visit.Window))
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
                            sent = visit.Tab.SendOwnedAlternateWheelAsync(visit.Mode, rows, linked.Token);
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
