using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private readonly HashSet<Key> _heldDrawerKeys = [];

    // Called only after picker/project dispatch and the terminal/IME focus guards.
    private bool TryHandleDrawerShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!workspace.Settings.DrawerShortcutsEnabled || !workspace.IsTerminalOpen) return false;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var split = args.KeyModifiers == primary &&
            (args.KeySymbol == "\\" || string.IsNullOrEmpty(args.KeySymbol) && args.Key is Key.OemPipe or Key.OemBackslash);
        if (!split && !WorkspaceShortcutKeys.MatchesPrimary(args, "n", shift: true)) return false;

        if (!IsActive || !IsVisible || workspace.IsOverlayOpen || workspace.IsComposerMenuOpen ||
            workspace.IsSearchingThreads || DetailsPopup.IsOpen || _commandPalette is { IsVisible: true } ||
            AddPanelButton.Flyout?.IsOpen == true || Terminal.IsKeyboardFocusWithin ||
            !ReferenceEquals(Terminal.DataContext, workspace) || !Terminal.IsAttachedToVisualTree() ||
            !Terminal.IsEffectivelyVisible || !Terminal.IsEffectivelyEnabled || TerminalPane.Bounds.Height <= 0 ||
            !workspace.OwnsDrawerShortcut(args) ||
            !Terminal.GetVisualDescendants().OfType<TerminalCanvas>().Any(canvas =>
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && canvas.Bounds.Height > 0 &&
                canvas.Bounds.Width > 0 && ReferenceEquals(canvas.Session, workspace.ActiveTerminal))) return false;

        if (_heldDrawerKeys.Add(args.Key))
        {
            if (split) workspace.SplitTerminalRightCommand.Execute(null);
            else workspace.AddTerminalCommand.Execute(null);
        }
        return true;
    }
}
