using System.ComponentModel;
using System.Data.Common;
using Avalonia.Input;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string DrawerShortcutKey = "client.shortcuts.localTerminalDrawer";
    private PropertyChangedEventHandler? _drawerShortcutBinding;
    internal bool DrawerShortcutsEnabled { get; private set; }

    // This local preference is independent of picker profile import and undo.
    private void BindDrawerShortcuts(Func<string, string?> read, Action<string, string> write)
    {
        const string key = DrawerShortcutKey;
        var row = FindDeviceRow("Keybindings", "本机终端快捷键");
        row.PropertyChanged -= _drawerShortcutBinding;
        row.IsEnabled = DrawerShortcutsEnabled = read(key) == "true";
        row.SetInformationalHelpIfChanged(row.Description);
        var reverting = false;
        long revision = 0;
        _drawerShortcutBinding = Save;
        row.PropertyChanged += _drawerShortcutBinding;

        void Save(object? sender, PropertyChangedEventArgs change)
        {
            if (reverting || change.PropertyName != nameof(SettingRowViewModel.IsEnabled)) return;
            var request = ++revision;
            var desired = row.IsEnabled;
            try
            {
                write(key, desired ? "true" : "false");
                DrawerShortcutsEnabled = desired;
                row.SetInformationalHelpIfChanged(row.Description);
            }
            catch (DbException)
            {
                row.SetInformationalHelpIfChanged("无法保存终端快捷键，仍使用上次保存的设置。");
                // Finish the two-way binding's source update before restoring the switch.
                // A newer click or a new store binding owns its own state.
                Dispatcher.UIThread.Post(() =>
                {
                    if (_drawerShortcutBinding != Save || request != revision || row.IsEnabled != desired) return;
                    reverting = true;
                    try { row.IsEnabled = DrawerShortcutsEnabled; }
                    finally { reverting = false; }
                });
            }
        }
    }
}

public sealed partial class MainWindowViewModel
{
    internal bool OwnsDrawerShortcut(KeyEventArgs args)
    {
        if (!IsTerminalOpen || IsInspectorTerminal || _pendingTerminalWorktree is not null ||
            _hostLifetime.IsCancellationRequested || _worktreeMaintenance.CurrentCount == 0 ||
            !CanWriteMainConversation || IsScheduledWorker || ActiveThread is not { IsSettled: false } thread ||
            _archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null ||
            CurrentProject is not { IsArchived: false, IsRemote: false } project ||
            ActiveTerminal is not { } current || !Owned(current) ||
            SecondaryTerminal is { } secondary && !Owned(secondary) ||
            !IsStaticPreview && !Directory.Exists(InspectorWorkingDirectory)) return false;

        // A duplicate legacy project chord intentionally resolves to no action.
        // Do not reinterpret this as permission to launch a terminal.
        var chord = SettingsViewModel.ProjectChord(args.Key, args.KeyModifiers);
        return Settings.ResolvePickerShortcut(args, pickerOpen: false) is null &&
            !Settings.ActionsFor(project).Any(action => action?.Shortcut is { } shortcut &&
                SettingsViewModel.ReadProjectChord(shortcut) == chord);

        bool Owned(TerminalTab tab) => tab is { InteractiveRoute.Host: null, RemoteHost: null, LifecycleRoute: null } &&
            Terminals.Contains(tab) && CanShowActionTerminal(tab);
    }
}
