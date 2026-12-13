using System.Data.Common;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string PickerShortcutHelp = "例如 mod+shift+m；留空恢复默认，输入 off 停用。macOS 上 mod 表示 Command，其他平台表示 Ctrl。";
    private static readonly string[] PickerShortcutRows =
        ["打开或关闭模型选择器", "聚焦推理强度", "上一个模型提供方", "下一个模型提供方",
         "选中第 1 个模型", "选中第 2 个模型", "选中第 3 个模型", "选中第 4 个模型", "选中第 5 个模型",
         "选中第 6 个模型", "选中第 7 个模型", "选中第 8 个模型", "选中第 9 个模型"];

    private static readonly IReadOnlyDictionary<string, string> PickerShortcutLabels =
        ModelPickerShortcuts.Defaults.Select((binding, index) => (binding.Command, Label: PickerShortcutRows[index]))
            .ToDictionary(item => item.Command, item => item.Label, StringComparer.Ordinal);

    internal event Action? PickerShortcutsChanged;
    internal string PickerJumpShortcutHint(int index) => index < 9 ? PickerShortcuts.Display(ModelPickerShortcuts.Jump(index)) : "";

    private ModelPickerShortcuts? _pickerShortcuts;
    private ModelPickerShortcuts PickerShortcuts => _pickerShortcuts ??= new(OperatingSystem.IsMacOS());

    private static SettingsCard BuildPickerShortcutCard() => new("模型选择器",
        ModelPickerShortcuts.Defaults.Select((binding, index) =>
            new SettingRowViewModel(PickerShortcutRows[index], PickerShortcutHelp, binding.Default)
            { CanRecordPickerShortcut = true }).ToArray());

    private Func<string, string?>? _readPickerShortcut;
    private bool _reloadingPickerShortcuts;
    private SqliteOrchestrationEngine? _pickerShortcutStore;
    private readonly Dictionary<string, string> _lastPickerBinding = new(StringComparer.Ordinal);

    internal void BindPickerShortcuts(Func<string, string?> read, Action<string, string> write,
        SqliteOrchestrationEngine? store = null)
    {
        BindDrawerShortcuts(read, write);
        _readPickerShortcut = read;
        _pickerShortcutStore = store;
        ReloadPickerShortcuts();
        foreach (var (binding, index) in ModelPickerShortcuts.Defaults.Select((value, index) => (value, index)))
        {
            var (command, fallback) = binding;
            var row = FindDeviceRow("Keybindings", PickerShortcutRows[index]);
            row.PropertyChanged += (_, args) =>
            {
                if (_reloadingPickerShortcuts || args.PropertyName != nameof(SettingRowViewModel.Value)) return;
                var value = row.Value.Trim();
                var proposed = value.Length == 0 ? fallback : value;
                if (!PickerShortcuts.TrySet(command, proposed, out var error, out var conflictingCommand))
                {
                    ShowPickerShortcutIssue(row, command, error, conflictingCommand);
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
                }
            };
        }
    }

    private void ReloadPickerShortcuts()
    {
        if (_readPickerShortcut is not { } read) return;
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (command, _) in ModelPickerShortcuts.Defaults)
            if (read("keybindings:" + command) is { Length: > 0 } value) saved[command] = value;
        var issues = PickerShortcuts.Restore(saved);
        _reloadingPickerShortcuts = true;
        try
        {
            for (var i = 0; i < PickerShortcutRows.Length; i++)
            {
                var (command, fallback) = ModelPickerShortcuts.Defaults[i];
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

    private static PickerShortcut ReadPickerShortcutEvent(KeyEventArgs args)
    {
        var flags = PickerShortcutModifiers.None;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) flags |= PickerShortcutModifiers.Control;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) flags |= PickerShortcutModifiers.Meta;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) flags |= PickerShortcutModifiers.Shift;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) flags |= PickerShortcutModifiers.Alt;
        return PickerShortcut.FromKeyboardEvent(args.Key.ToString(), args.PhysicalKey.ToString(), args.KeySymbol, flags);
    }

    internal static string? ReadRecordedPickerShortcut(KeyEventArgs args)
    {
        if (args.Key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin ||
            LiberCode.Views.WorkspaceShortcutKeys.IsAltGraphText(args)) return null;
        var chord = ReadPickerShortcutEvent(args);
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
