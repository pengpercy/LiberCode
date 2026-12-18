using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed class InspectorReopenFlight(MainWindowViewModel workspace, string threadId, ProjectOption project, long visit)
    {
        public MainWindowViewModel Workspace { get; } = workspace;
        public string ThreadId { get; } = threadId;
        public ProjectOption Project { get; } = project;
        public long Visit { get; } = visit;
        public bool Queued { get; set; }
    }

    private (PhysicalKey Physical, Key Logical)? _inspectorReopenKey;
    private InspectorReopenFlight? _inspectorReopenFlight;

    private static bool IsInspectorReopenChord(KeyEventArgs args) =>
        args.Key is not (Key.ImeProcessed or Key.DeadCharProcessed) &&
        WorkspaceShortcutKeys.MatchesPrimary(args, "t", shift: true);

    private static bool IsInspectorReopenUnclaimed(MainWindowViewModel workspace, KeyEventArgs args) =>
        !(workspace.Settings.HasCustomPaletteShortcut && workspace.Settings.MatchesPaletteShortcut(args)) &&
        !workspace.Settings.MatchesThreadPanelShortcut(args) &&
        !workspace.Settings.MatchesComposerAlternate(args) && !workspace.Settings.MatchesComposerBackground(args) &&
        workspace.IsLocalShortcutUnclaimed(args);

    private void ReleaseInspectorReopenKey(KeyEventArgs args)
    {
        if (_inspectorReopenKey is { } held &&
            (held.Physical != PhysicalKey.None && args.PhysicalKey != PhysicalKey.None
                ? held.Physical == args.PhysicalKey : held.Logical == args.Key))
            _inspectorReopenKey = null;
    }

    private void ObserveInspectorReopenKeyDown(KeyEventArgs args)
    {
        if (_inspectorReopenFlight is not { } flight ||
            (args.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin or
                Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)) return;
        if (!IsInspectorReopenChord(args) || !IsInspectorReopenUnclaimed(flight.Workspace, args) ||
            !OwnsInspectorReopen(flight))
            _inspectorReopenFlight = null;
    }

    private bool TryHandleInspectorReopenShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!IsInspectorReopenChord(args) || !IsInspectorReopenUnclaimed(workspace, args) ||
            workspace.ActiveThread is not { } thread ||
            workspace.LocalInspectorShortcutProject is not { } project ||
            !CanUseInspectorReopenShortcut(workspace) ||
            !CanReopenFromFocus(args.Source as Visual) ||
            !CanReopenFromFocus(FocusManager?.GetFocusedElement() as Visual)) return false;
        if (_inspectorReopenKey is not null)
        {
            args.Handled = true;
            return true;
        }

        if (_inspectorReopenFlight is { } current && OwnsInspectorReopen(current))
        {
            // One deliberate press may wait for the current local restore.
            // A held key never adds to this queue.
            current.Queued = true;
        }
        else
        {
            if (!workspace.CanReopenLocalInspectorTabFromShortcut) return false;
            var flight = new InspectorReopenFlight(workspace, thread.ThreadId, project, workspace.ComposerDraftVisit);
            _inspectorReopenFlight = flight;
            _ = RunInspectorReopenAsync(flight);
        }
        _inspectorReopenKey = (args.PhysicalKey, args.Key);
        args.Handled = true;
        return true;
    }

    private async Task RunInspectorReopenAsync(InspectorReopenFlight flight)
    {
        try
        {
            while (OwnsInspectorReopen(flight))
            {
                flight.Queued = false;
                if (!await flight.Workspace.ReopenLocalInspectorTabFromShortcutAsync(() => OwnsInspectorReopen(flight)) ||
                    !flight.Queued || !CanReopenFromFocus(FocusManager?.GetFocusedElement() as Visual)) break;
            }
        }
        finally
        {
            if (ReferenceEquals(_inspectorReopenFlight, flight)) _inspectorReopenFlight = null;
        }
    }

    private bool OwnsInspectorReopen(InspectorReopenFlight flight) =>
        ReferenceEquals(_inspectorReopenFlight, flight) && ReferenceEquals(_workspace, flight.Workspace) &&
        flight.Workspace.ActiveThread?.ThreadId == flight.ThreadId &&
        ReferenceEquals(flight.Workspace.LocalInspectorShortcutProject, flight.Project) &&
        flight.Workspace.ComposerDraftVisit == flight.Visit && CanUseInspectorReopenShortcut(flight.Workspace) &&
        CanReopenFromFocus(FocusManager?.GetFocusedElement() as Visual);

    private bool CanUseInspectorReopenShortcut(MainWindowViewModel workspace) =>
        IsVisible && IsActive && !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
        !workspace.IsAddProjectOpen && !workspace.IsComposerMenuOpen && !DeleteConversationOverlay.IsVisible &&
        !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
        AddPanelButton.Flyout is not Flyout { IsOpen: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);

    private static bool CanReopenFromFocus(Visual? origin)
    {
        if (IsSidebarShortcutOwnedByTerminal(origin)) return false;
        var editor = origin as TextBox ?? origin?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        return editor?.GetVisualDescendants().OfType<TextPresenter>().Any(
            presenter => presenter.PreeditText is { Length: > 0 }) != true;
    }
}
