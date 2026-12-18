using System.Data.Common;
using Avalonia.Input;
using LiberCode.Views;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string ThreadNextKey = "keybindings:thread.next";
    private const string ThreadPreviousKey = "keybindings:thread.previous";
    private const string ThreadNextChord = "ctrl+e";
    private const string ThreadPreviousChord = "ctrl+q";
    private Action<string, string>? _writeThreadNavigationShortcuts;

    public SettingRowViewModel ThreadNextShortcutRow { get; } = new("下一个会话", "可录制 Ctrl+E；仅在主输入框使用。", "off");
    public SettingRowViewModel ThreadPreviousShortcutRow { get; } = new("上一个会话", "可录制 Ctrl+Q；仅在主输入框使用。", "off");
    public bool CanRecordThreadNavigationShortcuts => _writeThreadNavigationShortcuts is not null;

    internal void BindThreadNavigationShortcuts(Func<string, string?> read, Action<string, string> write)
    {
        _writeThreadNavigationShortcuts = write;
        ThreadNextShortcutRow.Value = read(ThreadNextKey) == ThreadNextChord ? ThreadNextChord : "off";
        ThreadPreviousShortcutRow.Value = read(ThreadPreviousKey) == ThreadPreviousChord ? ThreadPreviousChord : "off";
        OnPropertyChanged(nameof(CanRecordThreadNavigationShortcuts));
    }

    internal bool OwnsThreadNavigationShortcutRow(SettingRowViewModel row) =>
        ReferenceEquals(row, ThreadNextShortcutRow) || ReferenceEquals(row, ThreadPreviousShortcutRow);

    internal static string? ReadThreadNavigationShortcut(KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.Control ||
            (args.ConsumedModifiers.GetValueOrDefault() & KeyModifiers.Control) != 0 ||
            WorkspaceShortcutKeys.IsAltGraphText(args)) return null;
        return args.Key switch { Key.E => ThreadNextChord, Key.Q => ThreadPreviousChord, _ => null };
    }

    internal int ResolveThreadNavigationShortcut(KeyEventArgs args)
    {
        if (!CanRecordThreadNavigationShortcuts || MatchesUsageOpenShortcut(args) || MatchesPaletteShortcut(args) ||
            ResolvePickerShortcut(args, pickerOpen: false) is not null) return 0;
        return ReadThreadNavigationShortcut(args) switch
        {
            ThreadNextChord when ThreadNextShortcutRow.Value == ThreadNextChord => 1,
            ThreadPreviousChord when ThreadPreviousShortcutRow.Value == ThreadPreviousChord => -1,
            _ => 0
        };
    }

    internal void ApplyThreadNavigationShortcut(SettingRowViewModel row, string binding)
    {
        if (!OwnsThreadNavigationShortcutRow(row) || _writeThreadNavigationShortcuts is not { } write) return;
        var isNext = ReferenceEquals(row, ThreadNextShortcutRow);
        if (binding != "off" && binding != (isNext ? ThreadNextChord : ThreadPreviousChord)) return;
        try { write(isNext ? ThreadNextKey : ThreadPreviousKey, binding); }
        catch (DbException)
        {
            row.SetInformationalHelpIfChanged(UiText.T("无法保存快捷键；上次有效绑定仍然生效。"));
            return;
        }
        row.Value = binding;
        row.SetInformationalHelpIfChanged(UiText.T(isNext ? "可录制 Ctrl+E；仅在主输入框使用。" : "可录制 Ctrl+Q；仅在主输入框使用。"));
    }
}
