namespace LiberCode.Core.Orchestration;

/// <summary>Small native remap surface for the two explicit composer actions.</summary>
public static class ComposerActionShortcutPolicy
{
    public static PickerShortcut? Parse(string? text, bool isMac)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        return parts is [var alt, { Length: 1 } letter] && alt.Equals("alt", StringComparison.OrdinalIgnoreCase) &&
            char.IsAsciiLetter(letter[0]) ? new PickerShortcut(letter.ToLowerInvariant(), PickerShortcutModifiers.Alt) : null;
    }

    public static (PickerShortcut? Alternate, PickerShortcut? Background) Resolve(string? alternate, string? background, bool isMac)
    {
        var a = Parse(alternate, isMac);
        var b = Parse(background, isMac);
        return a is not null && a == b ? (null, null) : (a, b);
    }
}
