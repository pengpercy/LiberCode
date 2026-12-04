using System.Data.Common;
using Avalonia.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string PickerShortcutHelp = "例如 mod+shift+m；留空恢复默认，输入 off 停用。macOS 上 mod 表示 Command，其他平台表示 Ctrl。";
    private static readonly string[] PickerShortcutRows =
        ["打开或关闭模型选择器", "聚焦推理强度", "上一个模型提供方", "下一个模型提供方",
         "选中第 1 个模型", "选中第 2 个模型", "选中第 3 个模型", "选中第 4 个模型", "选中第 5 个模型",
         "选中第 6 个模型", "选中第 7 个模型", "选中第 8 个模型", "选中第 9 个模型"];

    internal event Action? PickerShortcutsChanged;
    internal string PickerJumpShortcutHint(int index) => index < 9 ? PickerShortcuts.Display(ModelPickerShortcuts.Jump(index)) : "";

    private ModelPickerShortcuts? _pickerShortcuts;
    private ModelPickerShortcuts PickerShortcuts => _pickerShortcuts ??= new(OperatingSystem.IsMacOS());

    private static SettingsCard BuildPickerShortcutCard() => new("模型选择器",
        ModelPickerShortcuts.Defaults.Select((binding, index) =>
            new SettingRowViewModel(PickerShortcutRows[index], PickerShortcutHelp, binding.Default)).ToArray());

    internal void BindPickerShortcuts(Func<string, string?> read, Action<string, string> write)
    {
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < PickerShortcutRows.Length; i++)
        {
            var (command, _) = ModelPickerShortcuts.Defaults[i];
            if (read("keybindings:" + command) is { Length: > 0 } value) saved[command] = value;
        }
        PickerShortcuts.Restore(saved);
        for (var i = 0; i < PickerShortcutRows.Length; i++)
        {
            var (command, fallback) = ModelPickerShortcuts.Defaults[i];
            var row = FindDeviceRow("Keybindings", PickerShortcutRows[i]);
            if (saved.TryGetValue(command, out var savedValue)) row.Value = savedValue;
            var last = row.Value;
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SettingRowViewModel.Value)) return;
                // Clearing the field restores the T3 default; "off" explicitly removes the binding.
                var value = row.Value.Trim();
                var proposed = value.Length == 0 ? fallback : value;
                if (!PickerShortcuts.TrySet(command, proposed, out var error))
                {
                    row.SetInformationalHelp(error switch
                    {
                        "reserved" => "此快捷键已保留给应用或文本编辑。",
                        "conflict" => "此快捷键已绑定到另一个模型选择器动作。",
                        _ => "快捷键格式无效；上次有效绑定仍然生效。"
                    });
                    return;
                }
                try
                {
                    write("keybindings:" + command, value);
                    last = proposed;
                    row.SetInformationalHelp(PickerShortcutHelp);
                    PickerShortcutsChanged?.Invoke();
                }
                catch (DbException)
                {
                    PickerShortcuts.TrySet(command, last, out var ignored);
                    row.SetInformationalHelp("无法保存快捷键；上次有效绑定仍然生效。");
                }
            };
        }
    }

    internal string? ResolvePickerShortcut(KeyEventArgs args, bool pickerOpen, bool terminalFocus = false, bool composing = false)
    {
        var flags = PickerShortcutModifiers.None;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) flags |= PickerShortcutModifiers.Control;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) flags |= PickerShortcutModifiers.Meta;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) flags |= PickerShortcutModifiers.Shift;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) flags |= PickerShortcutModifiers.Alt;
        return PickerShortcuts.Resolve(PickerShortcut.FromKey(args.Key.ToString(), flags), pickerOpen, terminalFocus, composing);
    }
}
