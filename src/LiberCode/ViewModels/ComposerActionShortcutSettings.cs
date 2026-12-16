using System.Data.Common;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string AlternateComposerKey = "keybindings:composer.sendAlternate";
    private const string BackgroundComposerKey = "keybindings:composer.sendBackground";
    private string _alternateComposerBinding = "";
    private string _backgroundComposerBinding = "";
    private Action<string, string>? _persistComposerBinding;

    public SettingRowViewModel ComposerAlternateShortcutRow { get; } = new("忙碌时的替代发送", "", "");
    public SettingRowViewModel ComposerBackgroundShortcutRow { get; } = new("后台发送", "", "");
    public bool CanRecordComposerActions => OperatingSystem.IsLinux() && _persistComposerBinding is not null;

    internal void BindComposerActionShortcuts(Func<string, string?> read, Action<string, string> write)
    {
        _persistComposerBinding = write;
        _alternateComposerBinding = read(AlternateComposerKey) ?? "";
        _backgroundComposerBinding = read(BackgroundComposerKey) ?? "";
        RefreshComposerBindingRows();
    }

    private bool IsAvailableComposerBinding(PickerShortcut chord) =>
        !ApplicationShortcutPolicy.IsReserved(chord, OperatingSystem.IsMacOS(),
            PickerShortcuts.Resolve(chord, pickerOpen: true, terminalFocus: false, composing: false) is not null) &&
        ParsePaletteChord(PaletteShortcutText) != chord;

    private (PickerShortcut? Alternate, PickerShortcut? Background) ComposerBindings
    {
        get
        {
            if (!CanRecordComposerActions) return (null, null);
            var (alternate, background) = ComposerActionShortcutPolicy.Resolve(_alternateComposerBinding, _backgroundComposerBinding, false);
            return (alternate is { } a && IsAvailableComposerBinding(a) ? a : null,
                background is { } b && IsAvailableComposerBinding(b) ? b : null);
        }
    }

    // A reserved/ambiguous but syntactically valid saved remap is inert;
    // it must not silently re-enable a replaced send action.
    internal bool HasComposerAlternateRemap => CanRecordComposerActions &&
        ComposerActionShortcutPolicy.Parse(_alternateComposerBinding, false) is not null;
    internal bool HasConfiguredComposerBackgroundRemap => CanRecordComposerActions &&
        ComposerActionShortcutPolicy.Parse(_backgroundComposerBinding, false) is not null;
    internal string? CurrentComposerBackgroundRemap => ComposerBindings.Background is { } chord ? chord.Key : null;
    private static PickerShortcut? ReadComposerActionEvent(KeyEventArgs key)
    {
        if (key.KeyModifiers != KeyModifiers.Alt || key.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            Views.WorkspaceShortcutKeys.IsAltGraphText(key)) return null;
        // A layout may consume Alt as a text-composition modifier. Do not
        // convert that composition to a shortcut using the physical key.
        if ((key.ConsumedModifiers.GetValueOrDefault() & KeyModifiers.Alt) != 0) return null;
        var chord = ReadPickerShortcutEvent(key);
        return chord.Key is { Length: 1 } letter && char.IsAsciiLetter(letter[0]) ? chord : null;
    }

    internal static string? ReadRecordedComposerShortcut(KeyEventArgs key) =>
        ReadComposerActionEvent(key) is { } chord ? $"alt+{chord.Key}" : null;

    internal bool MatchesComposerAlternate(KeyEventArgs key) => ComposerBindings.Alternate is { } chord &&
        ReadComposerActionEvent(key) == chord;
    internal bool MatchesComposerBackground(KeyEventArgs key) => ComposerBindings.Background is { } chord &&
        ReadComposerActionEvent(key) == chord;

    internal bool OwnsComposerShortcutRow(SettingRowViewModel row) =>
        ReferenceEquals(row, ComposerAlternateShortcutRow) || ReferenceEquals(row, ComposerBackgroundShortcutRow);

    internal void ApplyComposerShortcut(SettingRowViewModel row, string value)
    {
        if (!OwnsComposerShortcutRow(row) || !CanRecordComposerActions) return;
        var alternate = ReferenceEquals(row, ComposerAlternateShortcutRow);
        if (value != "")
        {
            if (ComposerActionShortcutPolicy.Parse(value, false) is not { } chord || !IsAvailableComposerBinding(chord) ||
                ComposerActionShortcutPolicy.Parse(alternate ? _backgroundComposerBinding : _alternateComposerBinding, false) == chord)
            {
                row.SetInformationalHelpIfChanged(UiText.IsEnglish
                    ? "Use Alt and an unassigned letter." : "请使用 Alt 和未分配的字母。");
                return;
            }
            value = $"alt+{chord.Key}";
        }
        try { _persistComposerBinding!.Invoke(alternate ? AlternateComposerKey : BackgroundComposerKey, value); }
        catch (DbException)
        {
            row.SetInformationalHelpIfChanged(UiText.T("无法保存快捷键；上次有效绑定仍然生效。"));
            return;
        }
        if (alternate) _alternateComposerBinding = value;
        else _backgroundComposerBinding = value;
        RefreshComposerBindingRows();
    }

    private void RefreshComposerBindingRows()
    {
        var (alternate, background) = ComposerBindings;
        ComposerAlternateShortcutRow.Value = alternate is { } a ? $"Alt+{a.Key.ToUpperInvariant()}" : UiText.T("默认");
        ComposerBackgroundShortcutRow.Value = background is { } b ? $"Alt+{b.Key.ToUpperInvariant()}" : UiText.T("默认");
        ComposerAlternateShortcutRow.SetInformationalHelpIfChanged("");
        ComposerBackgroundShortcutRow.SetInformationalHelpIfChanged("");
        OnPropertyChanged(nameof(CanRecordComposerActions));
    }
}
