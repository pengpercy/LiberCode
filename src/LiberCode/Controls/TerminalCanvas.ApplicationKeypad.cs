using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class TerminalCanvas
{
    // Installed Avalonia X11 reports native keysym in VirtualKey. KP_0..9
    // have exact logical/physical numeric key identities and ASCII text.
    // Only X11 suppresses its derived TextInput when the raw key is handled;
    // an independent committed TextInput is never suppressed by this route.
    private bool TryHandleLinuxApplicationKeypad(KeyEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.ConsumedModifiers is not KeyModifiers.None || args.KeyDeviceType != KeyDeviceType.Keyboard ||
            args.PlatformKeyInfo is not { Format: KnownPlatformKeyInfoFormats.X11, VirtualKey: { } keySym } ||
            _boundSession is not { RemoteHost: null, LifecycleRoute: null,
                InteractiveRoute: null or { Host: null } } tab ||
            TopLevel.GetTopLevel(this) is not Window { IsActive: true } window) return false;

        return TryDispatchOwnedLinuxRawKey(args, tab, window, Encode);

        string? Encode()
        {
            const uint keypadBegin = 0xff9d;
            const uint keypadZero = 0xffb0;
            // KP_Begin has no direct X11 logical mapping in Avalonia 12.2;
            // its physical-key fallback is NumPad5. The frozen DOM calls it Clear.
            // No ordinary Clear/NumPad5 or nonkeypad text acquires this route.
            if (keySym == keypadBegin && args.PhysicalKey == PhysicalKey.NumPad5 &&
                args.Key is Key.NumPad5 or Key.Clear && string.IsNullOrEmpty(args.KeyText) &&
                string.IsNullOrEmpty(args.AlternateKeyText) && string.IsNullOrEmpty(args.KeySymbol))
                return tab.ScreenBuffer.EncodePlainKeypadCenter();

            if (keySym < keypadZero || keySym > keypadZero + 9) return null;
            var digit = (int)(keySym - keypadZero);
            if (args.Key != (Key)((int)Key.NumPad0 + digit) ||
                args.PhysicalKey != (PhysicalKey)((int)PhysicalKey.NumPad0 + digit)) return null;
            var text = ((char)('0' + digit)).ToString();
            if (args.KeySymbol != text || args.KeyText != text || args.AlternateKeyText != text) return null;
            // Numeric keysym plus these exact metadata prove the numeric
            // representation, without guessing which modifier is NumLock.
            return tab.ScreenBuffer.EncodeApplicationKeypadDigit(digit);
        }
    }

    // Reuse the keypad admission boundary for the existing X11 Meta-letter
    // route. This does not add key recognition or any new terminal route.
    private bool TryDispatchOwnedLinuxRawKey(KeyEventArgs args, TerminalTab tab, Window window, Func<string?> encode,
        bool requireCycleOwner = true)
    {
        // ResetScrollbackPosition can synchronously publish a viewport change.
        // Capture the exact input attachment and workspace/route before that
        // publication, never read a replacement bound session afterward.
        var attachment = _inputAttachment.Capture();
        var attachmentVisit = _terminalAttachmentVisit;
        var context = DataContext;
        var route = tab.InteractiveRoute;
        var workspaceVisit = (context as MainWindowViewModel)?.ComposerDraftVisit;
        // Meta already supported an ordinary local project draft (no
        // thread ID), scratch, and the existing legacy displayed route.
        // The keypad admission remains its original stricter cycle owner.
        var metaRoute = requireCycleOwner ? null : (context as MainWindowViewModel)?.CaptureInspectorTerminalFocusOwner();
        if (!Current() || encode() is not { } sequence) return false;
        args.Handled = true;
        // The viewport event is synchronous and may temporarily lose or
        // restore this same attachment/focus. The final ordinary predicates
        // alone cannot distinguish an ABA. Observe just this admission's
        // synchronous reset; do not alter the lifecycle of ordinary queued
        // keys or keep long-lived handlers on idle terminal panes.
        var retired = 0;
        var ancestors = this.GetVisualAncestors().Prepend(this).Distinct().ToArray();
        var workspace = context as MainWindowViewModel;
        var menu = ContextMenu;
        foreach (var ancestor in ancestors) ancestor.PropertyChanged += VisibilityChanged;
        LostFocus += FocusLost;
        DataContextChanged += ContextChanged;
        DetachedFromVisualTree += Detached;
        window.Deactivated += ContextChanged;
        if (menu is not null) menu.Opened += MenuOpened;
        if (workspace is not null)
        {
            workspace.PropertyChanged += WorkspaceChanged;
            workspace.Terminals.CollectionChanged += CollectionChanged;
            workspace.Projects.CollectionChanged += CollectionChanged;
        }
        try { ResetScrollbackPosition(); }
        finally
        {
            foreach (var ancestor in ancestors) ancestor.PropertyChanged -= VisibilityChanged;
            LostFocus -= FocusLost;
            DataContextChanged -= ContextChanged;
            DetachedFromVisualTree -= Detached;
            window.Deactivated -= ContextChanged;
            if (menu is not null) menu.Opened -= MenuOpened;
            if (workspace is not null)
            {
                workspace.PropertyChanged -= WorkspaceChanged;
                workspace.Terminals.CollectionChanged -= CollectionChanged;
                workspace.Projects.CollectionChanged -= CollectionChanged;
            }
        }
        // A stale raw key stays consumed: derived plain text must not leak
        // into a replacement even when one is focused in the same canvas.
        // Recheck mode as well if the synchronous callback changed VT state.
        if (Volatile.Read(ref retired) != 0 || !Current() || encode() != sequence) return true;
        ClearTerminalSelection();
        _inputAttachment.Send(tab, sequence, static (target, value) => target.SendText(value),
            static error => AppDiagnostics.Event("terminal.input_dispatch_failed", error));
        return true;

        bool Current() => attachmentVisit == _terminalAttachmentVisit && _inputAttachment.IsCurrent(attachment) &&
            ReferenceEquals(args.Source, this) && IsFocused && IsEffectivelyVisible && IsEffectivelyEnabled &&
            this.IsAttachedToVisualTree() && window.IsActive && ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(window.FocusManager?.GetFocusedElement(), this) && ContextMenu?.IsOpen != true &&
            ReferenceEquals(_boundSession, tab) && ReferenceEquals(Session, tab) && ReferenceEquals(DataContext, context) &&
            ReferenceEquals(tab.InteractiveRoute, route) && tab.RemoteHost is null && tab.LifecycleRoute is null &&
            (context is not MainWindowViewModel owner || owner.ComposerDraftVisit == workspaceVisit &&
                (requireCycleOwner ? owner.OwnsInspectorCycleTerminal(tab) : OwnsMetaWorkspace(owner)) &&
                !owner.IsOverlayOpen && !owner.IsSettingsOpen &&
                !owner.IsModelPickerOpen && !owner.IsComposerMenuOpen && !owner.HasProviderQuestion &&
                !owner.HasPendingPreviewAction);

        bool OwnsMetaWorkspace(MainWindowViewModel owner) =>
            owner.IsAssistantProgressHostOpen && metaRoute is { } captured &&
            captured == owner.CaptureInspectorTerminalFocusOwner() &&
            owner.Terminals.Contains(tab) &&
            (ReferenceEquals(owner.ActiveTerminal, tab) || ReferenceEquals(owner.SecondaryTerminal, tab)) &&
            owner.CanFocusInspectorTerminal(tab);

        void Retire() => Interlocked.Exchange(ref retired, 1);
        void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Visual.IsVisibleProperty || change.Property == InputElement.IsEnabledProperty)
                Retire();
        }
        void FocusLost(object? sender, FocusChangedEventArgs change)
        {
            if (ReferenceEquals(change.Source, this)) Retire();
        }
        void ContextChanged(object? sender, EventArgs change) => Retire();
        void Detached(object? sender, VisualTreeAttachmentEventArgs change) => Retire();
        void MenuOpened(object? sender, RoutedEventArgs change) => Retire();
        void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs change) => Retire();
        void WorkspaceChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName is null or "" or "CurrentProject" or "InspectorWorkingDirectory" or
                nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject) or
                nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveTerminal) or
                nameof(MainWindowViewModel.SecondaryTerminal) or nameof(MainWindowViewModel.IsTerminalOpen) or
                nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.ActiveRightPanelTab) or
                nameof(MainWindowViewModel.IsInspectorTerminal) or nameof(MainWindowViewModel.Overlay) or
                nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsSettingsOpen) or
                nameof(MainWindowViewModel.IsModelPickerOpen) or nameof(MainWindowViewModel.IsComposerMenuOpen) or
                nameof(MainWindowViewModel.HasProviderQuestion) or nameof(MainWindowViewModel.HasPendingPreviewAction) or
                nameof(MainWindowViewModel.IsTerminalSplitHorizontal) or nameof(MainWindowViewModel.IsTerminalSplitVertical))
                Retire();
        }

    }
}
