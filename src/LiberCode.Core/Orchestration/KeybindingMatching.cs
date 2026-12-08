namespace LiberCode.Core.Orchestration;

public readonly record struct ShortcutKeyboardEvent(string Key, string? Code,
    PickerShortcutModifiers Modifiers, bool AltGraph = false);

/// <summary>Local keyboard matching without view state, registered commands, or native side effects.</summary>
public static class KeybindingMatching
{
    public static IReadOnlySet<string> ResolveEventKeys(ShortcutKeyboardEvent input)
    {
        var logical = Normalize(input.Key);
        var keys = new HashSet<string>(StringComparer.Ordinal) { logical };
        if (logical == "i\u0307") keys.Add("i");
        if (IsAsciiLetter(logical)) return keys;

        // Named navigation keys keep their own meaning even if their physical
        // position ordinarily types a letter under a different layout/layer.
        if (input.Key.Length != 1 && input.Key != "Dead") return keys;
        if (input.Code is { Length: 4 } code && code.StartsWith("Key", StringComparison.Ordinal) && char.IsAsciiLetterUpper(code[3]))
            keys.Add(char.ToLowerInvariant(code[3]).ToString());
        else if (input.Code is { Length: 6 } digit && digit.StartsWith("Digit", StringComparison.Ordinal) && char.IsAsciiDigit(digit[5]))
            keys.Add(digit[5..]);
        else if (input.Code is "BracketLeft" or "BracketRight")
            keys.Add(input.Code == "BracketLeft" ? "[" : "]");
        return keys;
    }

    public static bool MatchesModifiers(PickerShortcutModifiers present, PickerShortcutModifiers requested,
        bool usePrimary, bool isMac)
    {
        var primary = isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        return present == (requested | (usePrimary ? primary : PickerShortcutModifiers.None));
    }

    public static bool Matches(ShortcutKeyboardEvent input, string key, PickerShortcutModifiers modifiers,
        bool usePrimary, bool isMac) =>
        MatchesModifiers(input.Modifiers, modifiers, usePrimary, isMac) &&
        (isMac || !input.AltGraph || input.Key.Length == 1 && char.IsAsciiLetterOrDigit(input.Key[0])) &&
        ResolveEventKeys(input).Contains(Normalize(key));

    private static bool IsAsciiLetter(string key) => key.Length == 1 && char.IsAsciiLetter(key[0]);

    private static string Normalize(string key) => key.ToLowerInvariant() switch
    {
        "esc" => "escape",
        "up" => "arrowup",
        "down" => "arrowdown",
        "left" => "arrowleft",
        "right" => "arrowright",
        "oemcomma" => ",",
        var value => value
    };
}
