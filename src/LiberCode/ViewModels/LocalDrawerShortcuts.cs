using System.ComponentModel;
using System.Data.Common;
using Avalonia.Input;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string DrawerShortcutKey = "client.shortcuts.localTerminalDrawer";
    private const string ThreadPanelShortcutKey = "client.shortcuts.threadPanelAlternate";
    private const string SidebarToggleShortcutKey = "client.shortcuts.sidebarToggle";
    private const string SidebarToggleShortcutLabel = "侧边栏切换快捷键";
    private const string ThreadPanelShortcutLabel = "会话详情使用备用快捷键";
    private readonly Dictionary<string, PropertyChangedEventHandler> _shortcutSwitchBindings = [];
    internal bool DrawerShortcutsEnabled { get; private set; }
    internal bool SidebarToggleShortcutEnabled { get; private set; } = true;
    private bool _alternateThreadPanelShortcut;

    // Local shortcut switches are independent of picker profile import and undo.
    private void BindLocalShortcutSwitches(Func<string, string?> read, Action<string, string> write)
    {
        BindShortcutSwitch(DrawerShortcutKey, "本机终端快捷键", "无法保存终端快捷键，仍使用上次保存的设置。",
            enabled => DrawerShortcutsEnabled = enabled, read, write);
        BindShortcutSwitch(ThreadPanelShortcutKey, ThreadPanelShortcutLabel, "无法保存快捷键；上次有效绑定仍然生效。",
            enabled => _alternateThreadPanelShortcut = enabled, read, write);
        BindShortcutSwitch(SidebarToggleShortcutKey, SidebarToggleShortcutLabel, "无法保存快捷键；上次有效绑定仍然生效。",
            enabled => SidebarToggleShortcutEnabled = enabled, read, write, enabledByDefault: true);
    }

    private void BindShortcutSwitch(string key, string label, string error, Action<bool> apply,
        Func<string, string?> read, Action<string, string> write, bool enabledByDefault = false)
    {
        var row = FindDeviceRow("Keybindings", label);
        var saved = read(key);
        var committed = enabledByDefault ? saved != "false" : saved == "true";
        if (_shortcutSwitchBindings.Remove(key, out var old)) row.PropertyChanged -= old;
        row.IsEnabled = committed;
        apply(committed);
        row.SetInformationalHelpIfChanged(row.Description);
        var reverting = false;
        long revision = 0;
        _shortcutSwitchBindings[key] = Save;
        row.PropertyChanged += Save;

        void Save(object? sender, PropertyChangedEventArgs change)
        {
            if (reverting || change.PropertyName != nameof(SettingRowViewModel.IsEnabled)) return;
            var request = ++revision;
            var desired = row.IsEnabled;
            try
            {
                write(key, desired ? "true" : "false");
                apply(committed = desired);
                row.SetInformationalHelpIfChanged(row.Description);
            }
            catch (DbException)
            {
                row.SetInformationalHelpIfChanged(error);
                // Finish the two-way binding's source update before restoring the switch.
                // A newer click or a new store binding owns its own state.
                Dispatcher.UIThread.Post(() =>
                {
                    if (_shortcutSwitchBindings.GetValueOrDefault(key) != Save || request != revision || row.IsEnabled != desired) return;
                    reverting = true;
                    try { row.IsEnabled = committed; }
                    finally { reverting = false; }
                });
            }
        }
    }
}

public sealed partial class MainWindowViewModel
{
    internal bool IsLocalShortcutUnclaimed(KeyEventArgs args)
    {
        var chord = SettingsViewModel.ProjectChord(args.Key, args.KeyModifiers);
        return Settings.ResolvePickerShortcut(args, pickerOpen: false) is null &&
            (CurrentProject is not { } project || !Settings.ActionsFor(project).Any(action =>
                action?.Shortcut is { } shortcut && SettingsViewModel.ReadProjectChord(shortcut) == chord));
    }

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
        return IsLocalShortcutUnclaimed(args);

        bool Owned(TerminalTab tab) => tab is { InteractiveRoute.Host: null, RemoteHost: null, LifecycleRoute: null } &&
            Terminals.Contains(tab) && CanShowActionTerminal(tab);
    }
}
