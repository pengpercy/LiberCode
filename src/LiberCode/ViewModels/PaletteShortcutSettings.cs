using System.Data.Common;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string PaletteBindingHelp = "自定义快捷键仅在未编辑文本时触发。";
    private const string PaletteBindingKey = "keybindings:commandPalette.toggle";
    internal const string DefaultPaletteBinding = "mod+shift+p";
    private Action<string, string>? _writePaletteBinding;

    public SettingRowViewModel PaletteShortcutRow { get; } = new("命令面板", PaletteBindingHelp, DefaultPaletteBinding);
    public string PaletteShortcutText => PaletteShortcutRow.Value;
    internal bool HasCustomPaletteShortcut => PaletteShortcutText != DefaultPaletteBinding;
    internal bool PaletteUsesSearchShortcut =>
        ParsePaletteChord("mod+k") is { } search && ParsePaletteChord(PaletteShortcutText) == search;

    internal void BindPaletteShortcut(Func<string, string?> read, Action<string, string> write)
    {
        _writePaletteBinding = write;
        var saved = read(PaletteBindingKey);
        if (saved is not null && CanUsePaletteChord(saved)) SetPaletteBinding(saved);
    }

    private static PickerShortcut? ParsePaletteChord(string text) =>
        PickerShortcut.TryParse(text, OperatingSystem.IsMacOS(), out var chord) && chord is { Key: not "space" }
            ? chord : null;

    private bool CanUsePaletteChord(string value)
    {
        if (value == DefaultPaletteBinding || value == "off") return true;
        if (ParsePaletteChord(value) is not { } chord ||
            (chord.Modifiers & (PickerShortcutModifiers.Control | PickerShortcutModifiers.Meta)) == 0 ||
            chord == ParsePaletteChord("mod+b") || chord == ParsePaletteChord("mod+l"))
            return false;
        var mac = OperatingSystem.IsMacOS();
        return chord == ParsePaletteChord("mod+k") ||
            !ApplicationShortcutPolicy.IsReserved(chord, mac,
                PickerShortcuts.Resolve(chord, pickerOpen: true, terminalFocus: false, composing: false) is not null);
    }

    internal bool MatchesPaletteShortcut(KeyEventArgs args) =>
        args.Key is not (Key.ImeProcessed or Key.DeadCharProcessed) &&
        !Views.WorkspaceShortcutKeys.IsAltGraphText(args) &&
        ParsePaletteChord(PaletteShortcutText) is { } chord && ReadPickerShortcutEvent(args) == chord;

    internal void ApplyPaletteShortcut(string value)
    {
        if (!CanUsePaletteChord(value))
        {
            PaletteShortcutRow.SetInformationalHelpIfChanged("此快捷键已保留给应用或文本编辑。");
            return;
        }
        try { _writePaletteBinding?.Invoke(PaletteBindingKey, value); }
        catch (DbException)
        {
            PaletteShortcutRow.SetInformationalHelpIfChanged("无法保存快捷键；上次有效绑定仍然生效。");
            return;
        }
        SetPaletteBinding(value);
    }

    private void SetPaletteBinding(string value)
    {
        PaletteShortcutRow.Value = value;
        PaletteShortcutRow.SetInformationalHelpIfChanged(PaletteBindingHelp);
        OnPropertyChanged(nameof(PaletteShortcutText));
    }
}
