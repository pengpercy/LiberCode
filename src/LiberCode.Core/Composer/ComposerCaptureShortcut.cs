using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

/// <summary>Bounded Linux in-app capture chord and familiar desktop hint formatting.
/// Does not install, register, inspect or edit a desktop accelerator.</summary>
public readonly record struct ComposerCaptureShortcut(char Digit)
{
    public PickerShortcut Chord => new(Digit.ToString(), PickerShortcutModifiers.Control | PickerShortcutModifiers.Shift);
    public string Stored => $"ctrl+shift+{Digit}";
    public string Display => $"Ctrl+Shift+{Digit}";
    public string[] Keycaps => ["Ctrl", "⇧", Digit.ToString()];

    public static bool TryParse(string? text, out ComposerCaptureShortcut? shortcut)
    {
        shortcut = null;
        if (text is null || text.Length > 64) return false;
        var value = text.Trim();
        if (value.Equals("off", StringComparison.OrdinalIgnoreCase)) return true;

        // T3's Linux desktop-approved hint may use angle tokens. Only the
        // exact two supported modifiers and one number-row digit are parsed.
        if (value.StartsWith("Press ", StringComparison.OrdinalIgnoreCase)) value = value[6..];
        if (value.StartsWith('<'))
        {
            string? prefix = value.StartsWith("<Shift><Control>", StringComparison.OrdinalIgnoreCase)
                ? "<Shift><Control>" : value.StartsWith("<Control><Shift>", StringComparison.OrdinalIgnoreCase)
                    ? "<Control><Shift>" : null;
            if (prefix is null || value.Length != prefix.Length + 1) return false;
            value = "ctrl+shift+" + value[^1];
        }
        if (!PickerShortcut.TryParse(value, false, out var chord) ||
            chord is not { Key.Length: 1 } exact ||
            exact.Modifiers != (PickerShortcutModifiers.Control | PickerShortcutModifiers.Shift) || exact.Key[0] is < '1' or > '9') return false;
        shortcut = new(exact.Key[0]);
        return true;
    }
}
