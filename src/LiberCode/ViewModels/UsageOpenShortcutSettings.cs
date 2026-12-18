using System.Data.Common;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Views;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string UsageOpenBindingKey = "keybindings:usage.open";
    private const string UsageOpenChord = "mod+e";
    private const string UsageOpenHelp = "仅在主输入框聚焦且该组合未被其他快捷键使用时打开用量。";
    private Action<string, string>? _writeUsageOpenShortcut;

    public SettingRowViewModel UsageOpenShortcutRow { get; } = new("在输入框打开用量", UsageOpenHelp, "off");
    public bool CanConfigureUsageOpenShortcut => _writeUsageOpenShortcut is not null;

    internal void BindUsageOpenShortcut(Func<string, string?> read, Action<string, string> write)
    {
        _writeUsageOpenShortcut = write;
        UsageOpenShortcutRow.Value = read(UsageOpenBindingKey) == UsageOpenChord ? UsageOpenChord : "off";
        OnPropertyChanged(nameof(CanConfigureUsageOpenShortcut));
    }

    internal bool MatchesUsageOpenShortcut(KeyEventArgs args) =>
        CanConfigureUsageOpenShortcut && UsageOpenShortcutRow.Value == UsageOpenChord &&
        !MatchesPaletteShortcut(args) && ResolvePickerShortcut(args, pickerOpen: false) is null &&
        !WorkspaceShortcutKeys.IsAltGraphText(args) &&
        (args.ConsumedModifiers.GetValueOrDefault() &
            (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) == 0 &&
        WorkspaceShortcutKeys.MatchesPrimary(args, "e");

    [RelayCommand]
    private void EnableUsageOpenShortcut() => SetUsageOpenShortcut(UsageOpenChord);

    [RelayCommand]
    private void DisableUsageOpenShortcut() => SetUsageOpenShortcut("off");

    private void SetUsageOpenShortcut(string binding)
    {
        if (_writeUsageOpenShortcut is not { } write) return;
        try { write(UsageOpenBindingKey, binding); }
        catch (DbException)
        {
            UsageOpenShortcutRow.SetInformationalHelpIfChanged(UiText.T("无法保存快捷键；上次有效绑定仍然生效。"));
            return;
        }
        UsageOpenShortcutRow.Value = binding;
        UsageOpenShortcutRow.SetInformationalHelpIfChanged(UiText.T(UsageOpenHelp));
    }
}
