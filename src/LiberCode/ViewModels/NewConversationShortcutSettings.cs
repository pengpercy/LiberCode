using System.Data.Common;
using Avalonia.Input;
using LiberCode.Views;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string NewConversationBindingKey = "keybindings:thread.new";
    internal const string DefaultNewConversationBinding = "mod+n";
    private const string AlternateNewConversationBinding = "mod+shift+o";
    private const string NewConversationBindingHelp = "可录制 Mod+Shift+O；自定义绑定仅在主输入框生效。";
    private Action<string, string>? _writeNewConversationBinding;

    public SettingRowViewModel NewConversationShortcutRow { get; } =
        new("新建会话", NewConversationBindingHelp, DefaultNewConversationBinding);
    public string NewConversationShortcutText => NewConversationShortcutRow.Value;
    public bool CanRecordNewConversationShortcut => _writeNewConversationBinding is not null;
    internal bool HasAlternateNewConversationShortcut => NewConversationShortcutText == AlternateNewConversationBinding;

    internal void BindNewConversationShortcut(Func<string, string?> read, Action<string, string> write)
    {
        _writeNewConversationBinding = write;
        var saved = read(NewConversationBindingKey);
        SetNewConversationBinding(saved == AlternateNewConversationBinding ? saved : DefaultNewConversationBinding);
        OnPropertyChanged(nameof(CanRecordNewConversationShortcut));
    }

    internal static string? ReadNewConversationShortcut(KeyEventArgs args)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (WorkspaceShortcutKeys.IsAltGraphText(args) ||
            (args.ConsumedModifiers.GetValueOrDefault() & primary) != 0) return null;
        if (args.Key == Key.N && args.KeyModifiers == primary) return DefaultNewConversationBinding;
        if (args.Key == Key.O && args.KeyModifiers == (primary | KeyModifiers.Shift)) return AlternateNewConversationBinding;
        return null;
    }

    internal bool MatchesAlternateNewConversationShortcut(KeyEventArgs args) =>
        ReadNewConversationShortcut(args) == AlternateNewConversationBinding;

    internal void ApplyNewConversationShortcut(string? value)
    {
        if (_writeNewConversationBinding is not { } write) return;
        if (value is null ||
            value != DefaultNewConversationBinding && (value != AlternateNewConversationBinding || AlternateIsClaimed()))
        {
            NewConversationShortcutRow.SetInformationalHelpIfChanged(UiText.T("此快捷键已保留给应用或文本编辑。"));
            return;
        }

        try { write(NewConversationBindingKey, value); }
        catch (DbException)
        {
            NewConversationShortcutRow.SetInformationalHelpIfChanged(UiText.T("无法保存快捷键；上次有效绑定仍然生效。"));
            return;
        }
        SetNewConversationBinding(value);
    }

    internal static KeyEventArgs NewConversationAlternateChord()
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        return new KeyEventArgs { Key = Key.O, KeyModifiers = primary | KeyModifiers.Shift, KeySymbol = "O" };
    }

    internal bool AlternateIsClaimed()
    {
        var key = NewConversationAlternateChord();
        return MatchesPaletteShortcut(key) || MatchesThreadPanelShortcut(key) || MatchesUsageOpenShortcut(key) ||
            ResolvePickerShortcut(key, pickerOpen: false) is not null;
    }

    private void SetNewConversationBinding(string value)
    {
        NewConversationShortcutRow.Value = value;
        NewConversationShortcutRow.SetInformationalHelpIfChanged(UiText.T(NewConversationBindingHelp));
        OnPropertyChanged(nameof(NewConversationShortcutText));
    }
}
