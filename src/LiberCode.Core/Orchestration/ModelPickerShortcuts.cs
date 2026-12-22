namespace LiberCode.Core.Orchestration;

[Flags]
public enum PickerShortcutModifiers { None = 0, Control = 1, Meta = 2, Shift = 4, Alt = 8 }

public readonly record struct PickerShortcut(string Key, PickerShortcutModifiers Modifiers)
{
    public static bool TryParse(string text, bool isMac, out PickerShortcut? shortcut) =>
        TryParse(text, isMac, out shortcut, out _);

    internal static bool TryParse(string text, bool isMac, out PickerShortcut? shortcut, out string? error)
    {
        shortcut = null;
        error = null;
        if (text.Trim().Equals("off", StringComparison.OrdinalIgnoreCase)) return true;
        var tokens = text.Split('+', StringSplitOptions.TrimEntries);
        var flags = PickerShortcutModifiers.None;
        foreach (var part in tokens[..^1])
        {
            var flag = part.ToLowerInvariant() switch
            {
                "mod" => isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control,
                "ctrl" or "control" => PickerShortcutModifiers.Control,
                "cmd" or "command" or "meta" or "super" => PickerShortcutModifiers.Meta,
                "shift" => PickerShortcutModifiers.Shift,
                "alt" or "option" => PickerShortcutModifiers.Alt,
                _ => PickerShortcutModifiers.None
            };
            if (flag == PickerShortcutModifiers.None || (flags & flag) != 0)
            {
                error = "invalid";
                return false;
            }
            flags |= flag;
        }

        var key = tokens[^1].ToLowerInvariant();
        if (key is "arrowup" or "arrowdown" or "arrowleft" or "arrowright") key = key[5..];
        var isFunction = key is "f1" or "f2" or "f3" or "f4" or "f5" or "f6" or "f7" or "f8" or "f9" or "f10" or "f11" or "f12";
        var localMod = isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        var modifiedSpace = key == "space" && flags == (localMod | PickerShortcutModifiers.Alt);
        var known = isFunction || modifiedSpace || key is "up" or "down" or "left" or "right" or "enter" or "oemcomma"
            || (key.Length == 1 && (char.IsAsciiLetter(key[0]) || char.IsAsciiDigit(key[0])));
        if (!known)
        {
            error = key.Length == 0 ? "invalid" : "unsupported";
            return false;
        }
        // Do not swallow ordinary typing or native search navigation.
        if (!isFunction && (flags & (PickerShortcutModifiers.Control | PickerShortcutModifiers.Meta)) == 0)
        {
            error = "invalid";
            return false;
        }
        shortcut = new(key, flags);
        return true;
    }

    public static PickerShortcut FromKeyboardEvent(string virtualKey, string physicalKey, string? layoutSymbol,
        PickerShortcutModifiers flags)
    {
        var logical = FromKey(virtualKey, flags);
        // A real Latin layout letter (AZERTY, Dvorak, etc.) wins over
        // the US key position. Some backends provide only the virtual key.
        if (layoutSymbol is { Length: 1 } && char.IsAsciiLetter(layoutSymbol[0]))
            return FromKey(layoutSymbol, flags);
        if (logical.Key.Length == 1 &&
            (char.IsAsciiDigit(logical.Key[0]) ||
             string.IsNullOrEmpty(layoutSymbol) && char.IsAsciiLetter(logical.Key[0])))
            return logical;

        // Non-Latin layouts and the punctuation printed on the number row do
        // not make the physical letter/digit shortcuts unreachable.
        if (physicalKey.Length == 1 && char.IsAsciiLetter(physicalKey[0]))
            return FromKey(physicalKey, flags);
        if (physicalKey.Length == 6 && physicalKey.StartsWith("Digit", StringComparison.Ordinal) &&
            char.IsAsciiDigit(physicalKey[5]))
            return FromKey(physicalKey[5..], flags);
        return logical;
    }

    public static PickerShortcut FromKey(string key, PickerShortcutModifiers flags)
    {
        if (key.Length == 2 && key[0] == 'D' && char.IsAsciiDigit(key[1])) key = key[1..];
        return new PickerShortcut(key.ToLowerInvariant(), flags);
    }
}

public sealed record PickerShortcutIssue(string Reason, string? ConflictingCommand = null);

public sealed class ModelPickerShortcuts(bool isMac)
{
    public const string Toggle = "modelPicker.toggle";
    public const string AlternateToggle = "modelPicker.toggle.alternate";
    public const string Effort = "composer.effort";
    public const string PreviousProvider = "modelPicker.previousProvider";
    public const string NextProvider = "modelPicker.nextProvider";
    public static string Jump(int index) => $"modelPicker.jump.{index + 1}";

    public static IReadOnlyList<(string Command, string Default)> Defaults { get; } =
    [
        (Toggle, "mod+shift+m"), (Effort, "mod+shift+e"),
        (PreviousProvider, "mod+shift+arrowup"), (NextProvider, "mod+shift+arrowdown"),
        .. Enumerable.Range(0, 9).Select(i => (Jump(i), $"mod+{i + 1}"))
    ];

    // This local slot owns a chord, not a new command in the 13-rule import format.
    public static IReadOnlyList<(string Command, string Default)> LocalBindings { get; } =
        [.. Defaults, (AlternateToggle, "off")];

    internal static IReadOnlyList<ShortcutProfileRule> ProfileDefaults { get; } =
        Array.AsReadOnly(Defaults.Select(row => new ShortcutProfileRule(row.Command, row.Default)).ToArray());

    public static string DefaultsSignature { get; } = OrderedShortcutProfile.Signature(ProfileDefaults, Defaults.Count);

    private readonly Dictionary<string, PickerShortcut?> _bindings = LocalBindings.ToDictionary(
        row => row.Command, row => PickerShortcut.TryParse(row.Default, isMac, out var chord) ? chord : null);

    public bool TrySet(string command, string value, out string? error) =>
        TrySet(command, value, out error, out _);

    public bool TrySet(string command, string value, out string? error, out string? conflictingCommand)
    {
        conflictingCommand = null;
        if (!TryReadBinding(command, value, out var chord, out error)) return false;
        if (chord is not null)
        {
            conflictingCommand = FindOwner(command, chord);
            if (conflictingCommand is not null)
            {
                error = "conflict";
                return false;
            }
        }
        _bindings[command] = chord;
        return true;
    }

    private string? FindOwner(string command, PickerShortcut? chord) =>
        _bindings.FirstOrDefault(binding => binding.Key != command && binding.Value == chord).Key;

    private bool TryReadBinding(string command, string value, out PickerShortcut? chord, out string? error)
    {
        if (!_bindings.ContainsKey(command))
        {
            chord = null;
            error = "invalid";
            return false;
        }
        if (!PickerShortcut.TryParse(value, isMac, out chord, out error)) return false;

        var localMod = isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        if (chord is { } active && (active.Modifiers == localMod &&
            active.Key is "a" or "c" or "f" or "k" or "n" or "oemcomma" or "s" or "v" or "x" or "z" or "y" or "enter"
            || active.Modifiers == (localMod | PickerShortcutModifiers.Shift) && active.Key is "a" or "z" or "p"))
        {
            error = "reserved";
            return false;
        }
        return true;
    }

    public IReadOnlyDictionary<string, PickerShortcutIssue> Restore(IReadOnlyDictionary<string, string> saved)
    {
        var fallback = new Dictionary<string, PickerShortcut?>(StringComparer.Ordinal);
        var issues = new Dictionary<string, PickerShortcutIssue>(StringComparer.Ordinal);
        var rejected = new Dictionary<string, PickerShortcut>(StringComparer.Ordinal);
        foreach (var (command, defaultValue) in LocalBindings)
        {
            PickerShortcut.TryParse(defaultValue, isMac, out var defaultChord);
            _bindings[command] = fallback[command] = defaultChord;
            if (!saved.TryGetValue(command, out var value)) continue;
            if (TryReadBinding(command, value, out var chord, out var error))
                _bindings[command] = chord;
            else
                issues[command] = new(error ?? "invalid");
        }

        // Review proposed bindings together to allow moving two chords in one
        // persisted map. Defaults of rejected entries always keep their keys.
        while (LocalBindings.Select(row => (row.Command, Chord: _bindings[row.Command]))
                   .Where(row => row.Chord.HasValue).GroupBy(row => row.Chord!.Value)
                   .FirstOrDefault(group => group.Count() > 1) is { } conflict)
        {
            var owner = conflict.FirstOrDefault(row => fallback[row.Command] == row.Chord).Command
                ?? conflict.First().Command;
            foreach (var loser in conflict.Where(row => row.Command != owner))
            {
                rejected[loser.Command] = conflict.Key;
                _bindings[loser.Command] = fallback[loser.Command];
            }
        }
        foreach (var (command, chord) in rejected)
            issues[command] = new("conflict", FindOwner(command, chord));
        return issues;
    }

    public string? Resolve(PickerShortcut chord, bool pickerOpen, bool terminalFocus, bool composing)
    {
        if (terminalFocus || composing) return null;
        foreach (var (command, active) in _bindings)
            if (active == chord && (pickerOpen || command is Toggle or AlternateToggle or Effort))
                return command == AlternateToggle ? Toggle : command;
        return null;
    }

    public string Display(string command)
    {
        if (_bindings.GetValueOrDefault(command) is not { } binding) return "";
        var key = binding.Key switch
        {
            "up" => "↑", "down" => "↓", "left" => "←", "right" => "→",
            "oemcomma" => ",", "space" => "Space", _ => binding.Key.ToUpperInvariant()
        };
        string Part(PickerShortcutModifiers modifier, string mac, string other) =>
            (binding.Modifiers & modifier) != 0 ? isMac ? mac : other : "";
        return Part(PickerShortcutModifiers.Control, "⌃", "Ctrl+") +
            Part(PickerShortcutModifiers.Alt, "⌥", "Alt+") +
            Part(PickerShortcutModifiers.Shift, "⇧", "Shift+") +
            Part(PickerShortcutModifiers.Meta, "⌘", "Meta+") + key;
    }

    public static int? JumpIndex(string command) =>
        command.StartsWith("modelPicker.jump.", StringComparison.Ordinal) &&
        command.Length == 18 && command[^1] is >= '1' and <= '9' ? command[^1] - '1' : null;
}
