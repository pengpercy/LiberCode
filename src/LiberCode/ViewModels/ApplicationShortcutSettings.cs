using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal static KeyGesture? ParseProjectGesture(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return KeyGesture.Parse(ApplicationShortcutPolicy.ExpandProjectModifierAlias(text, OperatingSystem.IsMacOS())); }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static string FormatStoredProjectGesture(string? text)
    {
        if (text is null) return "";
        if (ParseProjectGesture(text) is not { } gesture ||
            !ApplicationShortcutPolicy.IsProjectGesture(ProjectChord(gesture.Key, gesture.KeyModifiers)))
            return text; // Leave invalid legacy text available for correction.

        return FormatProjectGesture(gesture);
    }

    internal static string FormatProjectGesture(KeyGesture gesture)
    {
        var modifiers = gesture.KeyModifiers;
        return ((modifiers & KeyModifiers.Control) != 0 ? "Ctrl+" : "") +
            ((modifiers & KeyModifiers.Alt) != 0 ? "Alt+" : "") +
            ((modifiers & KeyModifiers.Shift) != 0 ? "Shift+" : "") +
            ((modifiers & KeyModifiers.Meta) != 0 ? "Meta+" : "") + gesture.Key;
    }

    internal static PickerShortcut ProjectChord(Key key, KeyModifiers modifiers)
    {
        var flags = PickerShortcutModifiers.None;
        if ((modifiers & KeyModifiers.Control) != 0) flags |= PickerShortcutModifiers.Control;
        if ((modifiers & KeyModifiers.Meta) != 0) flags |= PickerShortcutModifiers.Meta;
        if ((modifiers & KeyModifiers.Alt) != 0) flags |= PickerShortcutModifiers.Alt;
        if ((modifiers & KeyModifiers.Shift) != 0) flags |= PickerShortcutModifiers.Shift;
        return PickerShortcut.FromKey(key.ToString(), flags);
    }

    internal static PickerShortcut? ReadProjectChord(string text) =>
        ParseProjectGesture(text) is { } gesture ? ProjectChord(gesture.Key, gesture.KeyModifiers) : null;

    private bool IsReservedProjectChord(PickerShortcut chord) =>
        ApplicationShortcutPolicy.IsReserved(chord, OperatingSystem.IsMacOS(),
            PickerShortcuts.Resolve(chord, pickerOpen: false, terminalFocus: false, composing: false) is not null);
}
