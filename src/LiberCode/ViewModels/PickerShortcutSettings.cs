using System.Data.Common;
using Avalonia.Input;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string PickerShortcutHelp = "例如 mod+shift+m；留空恢复默认，输入 off 停用。macOS 上 mod 表示 Command，其他平台表示 Ctrl。";
    private static readonly string[] PickerShortcutRows =
        ["打开或关闭模型选择器", "聚焦推理强度", "上一个模型提供方", "下一个模型提供方",
         "选中第 1 个模型", "选中第 2 个模型", "选中第 3 个模型", "选中第 4 个模型", "选中第 5 个模型",
         "选中第 6 个模型", "选中第 7 个模型", "选中第 8 个模型", "选中第 9 个模型", "模型选择器备用快捷键"];

    private static readonly IReadOnlyDictionary<string, string> PickerShortcutLabels =
        ModelPickerShortcuts.LocalBindings.Select((binding, index) => (binding.Command, Label: PickerShortcutRows[index]))
            .ToDictionary(item => item.Command, item => item.Label, StringComparer.Ordinal);

    internal event Action? PickerShortcutsChanged;
    internal string PickerJumpShortcutHint(int index) => index < 9 ? PickerShortcuts.Display(ModelPickerShortcuts.Jump(index)) : "";

    private ModelPickerShortcuts? _pickerShortcuts;
    private ModelPickerShortcuts PickerShortcuts => _pickerShortcuts ??= new(OperatingSystem.IsMacOS());

    private static SettingsCard BuildPickerShortcutCard() => new("模型选择器",
        ModelPickerShortcuts.LocalBindings.Select((binding, index) =>
            new SettingRowViewModel(PickerShortcutRows[index], PickerShortcutHelp, binding.Default)
            { CanRecordPickerShortcut = true })
            .OrderBy(row => row.Name == PickerShortcutRows[0] ? 0 : row.Name == PickerShortcutRows[^1] ? 1 : 2)
            .ToArray());

    private Func<string, string?>? _readPickerShortcut;
    private bool _reloadingPickerShortcuts;
    private SqliteOrchestrationEngine? _pickerShortcutStore;
    private readonly Dictionary<string, string> _lastPickerBinding = new(StringComparer.Ordinal);

    private readonly Dictionary<SettingRowViewModel, Action> _retryPickerRecording = [];
    private SettingRowViewModel? _recordingShortcutRow;
    private int _pickerBindingGeneration;
    private int _pickerReloadRevision;

    internal void ApplyRecordedPickerShortcut(SettingRowViewModel row, string chord)
    {
        _recordingShortcutRow = row;
        try
        {
            // Rejected manual text can already equal the new recording. In that
            // case Value will not raise PropertyChanged, but ownership may have changed.
            if (row.Value != chord) row.Value = chord;
            else if (_retryPickerRecording.TryGetValue(row, out var retry)) retry();
        }
        finally { _recordingShortcutRow = null; }
    }

    // Reset all local shortcut owners together. The alternate may currently
    // own the primary default, so sequential per-row TrySet calls are unsafe.
    private void ResetLocalShortcuts(SqliteOrchestrationEngine store)
    {
        try
        {
            store.WriteSettings(ModelPickerShortcuts.LocalBindings
                .Select(binding => ("keybindings:" + binding.Command, binding.Default))
                .Prepend((PaletteBindingKey, DefaultPaletteBinding))
                .Prepend((DrawerShortcutKey, "false"))
                .Prepend((ThreadPanelShortcutKey, "false"))
                .Prepend((SidebarToggleShortcutKey, "true"))
                .Prepend((ThreadNextKey, "off"))
                .Prepend((ThreadPreviousKey, "off")));
        }
        catch (DbException)
        {
            _pickerImportStatus = "无法保存快捷键配置。";
            RefreshPickerShortcutFileProperties();
            return;
        }
        _pickerImportUndo = null;
        CancelPickerShortcutFilePreview();
        try
        {
            BindLocalShortcutSwitches(store.ReadSetting, store.WriteSetting);
            ReloadPickerShortcuts();
            BindThreadNavigationShortcuts(store.ReadSetting, store.WriteSetting);
            SetPaletteBinding(DefaultPaletteBinding);
            PickerShortcutsChanged?.Invoke();
        }
        catch (DbException)
        {
            _pickerImportStatus = "无法刷新快捷键，请重新打开应用。";
            RefreshPickerShortcutFileProperties();
        }
    }

    internal void BindPickerShortcuts(Func<string, string?> read, Action<string, string> write,
        SqliteOrchestrationEngine? store = null)
    {
        var generation = ++_pickerBindingGeneration;
        _retryPickerRecording.Clear();
        BindLocalShortcutSwitches(read, write);
        _readPickerShortcut = read;
        _pickerShortcutStore = store;
        ReloadPickerShortcuts();
        foreach (var (binding, index) in ModelPickerShortcuts.LocalBindings.Select((value, index) => (value, index)))
        {
            var (command, fallback) = binding;
            var row = FindDeviceRow("Keybindings", PickerShortcutRows[index]);
            var revision = 0;
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingRowViewModel.Value)) Save();
            };
            _retryPickerRecording[row] = () =>
            {
                if (row.Value != _lastPickerBinding[command]) Save();
            };

            void Save()
            {
                if (generation != _pickerBindingGeneration || _reloadingPickerShortcuts) return;
                var request = ++revision;
                var reload = _pickerReloadRevision;
                var input = row.Value;
                var value = input.Trim();
                var proposed = value.Length == 0 ? fallback : value;
                if (!PickerShortcuts.TrySet(command, proposed, out var error, out var conflictingCommand))
                {
                    ShowPickerShortcutIssue(row, command, error, conflictingCommand);
                    // Manual typing may be incomplete. Only a finished recording
                    // should discard its rejected text and allow an identical retry.
                    if (ReferenceEquals(row, _recordingShortcutRow)) RevertDisplay();
                    return;
                }
                try
                {
                    write("keybindings:" + command, value);
                    _lastPickerBinding[command] = proposed;
                    row.SetInformationalHelpIfChanged(PickerShortcutHelp);
                    PickerShortcutsChanged?.Invoke();
                }
                catch (DbException)
                {
                    PickerShortcuts.TrySet(command, _lastPickerBinding[command], out var ignored);
                    row.SetInformationalHelpIfChanged("无法保存快捷键；上次有效绑定仍然生效。");
                    RevertDisplay();
                }

                void RevertDisplay() => Dispatcher.UIThread.Post(() =>
                {
                    if (generation != _pickerBindingGeneration || request != revision ||
                        reload != _pickerReloadRevision || row.Value != input) return;
                    _reloadingPickerShortcuts = true;
                    try { row.Value = _lastPickerBinding[command]; }
                    finally { _reloadingPickerShortcuts = false; }
                });
            }
        }
    }

    private void ReloadPickerShortcuts()
    {
        if (_readPickerShortcut is not { } read) return;
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (command, _) in ModelPickerShortcuts.LocalBindings)
            if (read("keybindings:" + command) is { Length: > 0 } value) saved[command] = value;
        ++_pickerReloadRevision;
        var issues = PickerShortcuts.Restore(saved);
        _reloadingPickerShortcuts = true;
        try
        {
            for (var i = 0; i < PickerShortcutRows.Length; i++)
            {
                var (command, fallback) = ModelPickerShortcuts.LocalBindings[i];
                var row = FindDeviceRow("Keybindings", PickerShortcutRows[i]);
                row.Value = saved.TryGetValue(command, out var savedValue) ? savedValue : fallback;
                if (issues.TryGetValue(command, out var issue))
                    ShowPickerShortcutIssue(row, command, issue.Reason, issue.ConflictingCommand);
                else
                    row.SetInformationalHelpIfChanged(PickerShortcutHelp);
                _lastPickerBinding[command] = issue is null ? row.Value : fallback;
            }
        }
        finally { _reloadingPickerShortcuts = false; }
    }

    private void ShowPickerShortcutIssue(SettingRowViewModel row, string command, string? reason, string? conflictingCommand)
    {
        var currentKey = PickerShortcuts.Display(command);
        if (conflictingCommand is not null && PickerShortcutLabels.TryGetValue(conflictingCommand, out var label))
        {
            var conflictingKey = PickerShortcuts.Display(conflictingCommand);
            if (currentKey.Length > 0)
                row.SetInformationalHelpIfChanged("与“{0}”的 {1} 冲突，仍使用 {2}。", UiText.T(label), conflictingKey, currentKey);
            else
                row.SetInformationalHelpIfChanged("与“{0}”的 {1} 冲突，此动作仍停用。", UiText.T(label), conflictingKey);
            return;
        }
        if (reason == "unsupported")
        {
            if (currentKey.Length > 0)
                row.SetInformationalHelpIfChanged("模型选择器不支持此按键，仍使用 {0}。", currentKey);
            else
                row.SetInformationalHelpIfChanged("模型选择器不支持此按键，此动作仍停用。");
            return;
        }
        row.SetInformationalHelpIfChanged(reason == "reserved"
            ? "此快捷键已保留给应用或文本编辑。"
            : "快捷键格式无效；上次有效绑定仍然生效。");
    }

    internal string? ResolvePickerShortcut(KeyEventArgs args, bool pickerOpen, bool terminalFocus = false, bool composing = false)
    {
        if (LiberCode.Views.WorkspaceShortcutKeys.IsAltGraphText(args)) return null;
        return PickerShortcuts.Resolve(ReadPickerShortcutEvent(args), pickerOpen, terminalFocus, composing);
    }

    internal bool MatchesThreadPanelShortcut(KeyEventArgs args) =>
        KeybindingMatching.MatchesThreadPanel(ReadPickerShortcutEvent(args), _alternateThreadPanelShortcut, OperatingSystem.IsMacOS());

    private static PickerShortcut ReadPickerShortcutEvent(KeyEventArgs args)
    {
        var flags = PickerShortcutModifiers.None;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) flags |= PickerShortcutModifiers.Control;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) flags |= PickerShortcutModifiers.Meta;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) flags |= PickerShortcutModifiers.Shift;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) flags |= PickerShortcutModifiers.Alt;
        return PickerShortcut.FromKeyboardEvent(args.Key.ToString(), args.PhysicalKey.ToString(), args.KeySymbol, flags);
    }

    internal static string? ReadRecordedPickerShortcut(KeyEventArgs args, bool allowSpace)
    {
        if (args.Key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin ||
            LiberCode.Views.WorkspaceShortcutKeys.IsAltGraphText(args)) return null;
        var chord = ReadPickerShortcutEvent(args);
        if (!allowSpace && chord.Key == "space") return null;
        var localMod = OperatingSystem.IsMacOS() ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        var flags = chord.Modifiers;
        var text = ((flags & localMod) != 0 ? "mod+" : "") +
            (OperatingSystem.IsMacOS() && flags.HasFlag(PickerShortcutModifiers.Control) ? "ctrl+" : "") +
            (!OperatingSystem.IsMacOS() && flags.HasFlag(PickerShortcutModifiers.Meta) ? "meta+" : "") +
            (flags.HasFlag(PickerShortcutModifiers.Alt) ? "alt+" : "") +
            (flags.HasFlag(PickerShortcutModifiers.Shift) ? "shift+" : "") + chord.Key;
        return PickerShortcut.TryParse(text, OperatingSystem.IsMacOS(), out var parsed) && parsed == chord ? text : null;
    }
}
