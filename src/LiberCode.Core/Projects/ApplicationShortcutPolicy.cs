using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Projects;

/// <summary>Arbitrates project-action chords inside the application, not OS hotkeys.</summary>
public static class ApplicationShortcutPolicy
{
    public static string ExpandProjectModifierAlias(string gesture, bool isMac)
    {
        var parts = gesture.Split('+');
        for (var i = 0; i < parts.Length - 1; i++)
            if (parts[i].Trim().Equals("mod", StringComparison.OrdinalIgnoreCase))
                parts[i] = isMac ? "Meta" : "Ctrl";
        return string.Join('+', parts);
    }

    public static bool IsProjectGesture(PickerShortcut chord) =>
        (chord.Modifiers & (PickerShortcutModifiers.Control | PickerShortcutModifiers.Meta | PickerShortcutModifiers.Alt)) != 0 &&
        chord.Key is { Length: > 0 } and not ("none" or "imeprocessed" or "deadcharprocessed");

    public static bool IsReserved(PickerShortcut chord, bool isMac, bool usedByApplicationPicker)
    {
        if (usedByApplicationPicker) return true;
        var primary = isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        // Keep the existing workspace reservation for both explicit modifier
        // aliases instead of making saved shortcuts drift across platforms.
        if (chord.Modifiers is PickerShortcutModifiers.Control or PickerShortcutModifiers.Meta &&
            chord.Key is "f" or "k" or "n" or "oemcomma" or "enter")
            return true;
        // Native text editing, composer prompt stash and picker permission UI.
        return chord.Modifiers == primary && chord.Key is "a" or "c" or "v" or "x" or "y" or "z" or "s" ||
            chord.Modifiers == (primary | PickerShortcutModifiers.Shift) && chord.Key is "a" or "z" or "p";
    }

    public static ProjectAction? ResolveProjectAction(IEnumerable<ProjectAction> actions, PickerShortcut chord,
        Func<string, PickerShortcut?> parse, bool isMac, bool usedByApplicationPicker, bool terminalFocused, bool composingText)
    {
        if (terminalFocused || composingText || !IsProjectGesture(chord) || IsReserved(chord, isMac, usedByApplicationPicker))
            return null;
        ProjectAction? match = null;
        foreach (var action in actions)
        {
            if (action?.Shortcut is not { } shortcut || parse(shortcut) != chord) continue;
            // Old/corrupt rows can contain equivalent chords spelled differently.
            // Never let a change in row order choose which command to run.
            if (match is not null) return null;
            match = action;
        }
        return match;
    }
}
