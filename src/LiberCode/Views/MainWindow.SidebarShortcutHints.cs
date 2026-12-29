using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private readonly HashSet<Key> _heldSidebarHintKeys = [];
    private DispatcherTimer? _sidebarHintTimer;

    // Visual affordance only. Numbered navigation continues through the
    // existing immediate keyboard route, independently of this delay.
    private void ObserveSidebarShortcutHintKeyDown(KeyEventArgs args)
    {
        if (!IsSidebarPrimaryKey(args.Key))
        {
            CancelSidebarShortcutHint();
            return;
        }
        var firstKey = _heldSidebarHintKeys.Count == 0;
        if (!_heldSidebarHintKeys.Add(args.Key) || !firstKey) return;
        var primary = _macSidebarShortcuts ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers != primary || _workspace is not { } owner ||
            IsSidebarShortcutOwnedByTerminal(args.Source as Visual) || !CanShowSidebarShortcutHints(owner)) return;
        var visit = owner.ComposerDraftVisit;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _sidebarHintTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(_sidebarHintTimer, timer)) return;
            _sidebarHintTimer = null;
            if (_heldSidebarHintKeys.Count > 0 && owner.ComposerDraftVisit == visit && CanShowSidebarShortcutHints(owner))
                Sidebar.SetSidebarShortcutBadges(true);
        };
        timer.Start();
    }

    private bool CanShowSidebarShortcutHints(MainWindowViewModel owner) =>
        ReferenceEquals(_workspace, owner) && ReferenceEquals(DataContext, owner) &&
        ReferenceEquals(Sidebar.DataContext, owner) && IsActive && IsVisible && Sidebar.IsEffectivelyVisible &&
        Sidebar.IsAttachedToVisualTree() && !owner.IsOverlayOpen && !owner.IsModelPickerOpen &&
        !owner.IsSearchingThreads && !owner.IsSettingsOpen && !owner.IsComposerMenuOpen &&
        !owner.IsAddProjectOpen && !owner.IsThreadFindOpen && !Sidebar.IsSearchFocused &&
        !DeleteConversationOverlay.IsVisible && !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
        !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) &&
        !IsSidebarShortcutOwnedByTerminal(FocusManager?.GetFocusedElement() as Visual);

    private void ReleaseSidebarShortcutHintKey(Key key)
    {
        _heldSidebarHintKeys.Remove(key);
        if (_heldSidebarHintKeys.Count == 0) CancelSidebarShortcutHint();
    }

    // Retire the delayed intent, but keep the held key identity until release.
    // Autorepeat cannot rearm a hold after a chord or route transition.
    private void CancelSidebarShortcutHint()
    {
        var timer = _sidebarHintTimer;
        _sidebarHintTimer = null;
        timer?.Stop();
        Sidebar.SetSidebarShortcutBadges(false);
    }

    private void ResetSidebarShortcutHint()
    {
        _heldSidebarHintKeys.Clear();
        CancelSidebarShortcutHint();
    }
}
