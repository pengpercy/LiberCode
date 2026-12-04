namespace LiberCode.Core.Orchestration;

[Flags]
public enum PickerShortcutModifiers { None = 0, Control = 1, Meta = 2, Shift = 4, Alt = 8 }

public readonly record struct PickerShortcut(string Key, PickerShortcutModifiers Modifiers)
{
    public static bool TryParse(string text, bool isMac, out PickerShortcut? shortcut)
    {
        shortcut = null;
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
            if (flag == PickerShortcutModifiers.None || (flags & flag) != 0) return false;
            flags |= flag;
        }

        var key = tokens[^1].ToLowerInvariant();
        if (key is "arrowup" or "arrowdown" or "arrowleft" or "arrowright") key = key[5..];
        var isFunction = key is "f1" or "f2" or "f3" or "f4" or "f5" or "f6" or "f7" or "f8" or "f9" or "f10" or "f11" or "f12";
        var known = isFunction || key is "up" or "down" or "left" or "right" or "enter" or "oemcomma"
            || (key.Length == 1 && (char.IsAsciiLetter(key[0]) || char.IsAsciiDigit(key[0])));
        // Do not swallow ordinary typing or native search navigation.
        if (!known || !isFunction && (flags & (PickerShortcutModifiers.Control | PickerShortcutModifiers.Meta)) == 0)
            return false;
        shortcut = new(key, flags);
        return true;
    }

    public static PickerShortcut FromKey(string key, PickerShortcutModifiers flags)
    {
        if (key.Length == 2 && key[0] == 'D' && char.IsAsciiDigit(key[1])) key = key[1..];
        return new PickerShortcut(key.ToLowerInvariant(), flags);
    }
}

public sealed class ModelPickerShortcuts(bool isMac)
{
    public const string Toggle = "modelPicker.toggle";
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

    private readonly Dictionary<string, PickerShortcut?> _bindings = Defaults.ToDictionary(
        row => row.Command, row => PickerShortcut.TryParse(row.Default, isMac, out var chord) ? chord : null);

    public bool TrySet(string command, string value, out string? error) =>
        TrySet(command, value, out error, out _);

    public bool TrySet(string command, string value, out string? error, out string? conflictingCommand)
    {
        error = null;
        conflictingCommand = null;
        if (!_bindings.ContainsKey(command) || !PickerShortcut.TryParse(value, isMac, out var chord))
        {
            error = "invalid";
            return false;
        }
        var localMod = isMac ? PickerShortcutModifiers.Meta : PickerShortcutModifiers.Control;
        if (chord is { } active && (active.Modifiers == localMod &&
            active.Key is "a" or "c" or "f" or "k" or "n" or "oemcomma" or "s" or "v" or "x" or "z" or "y" or "enter"
            || active.Modifiers == (localMod | PickerShortcutModifiers.Shift) && active.Key is "a" or "z"))
        {
            error = "reserved";
            return false;
        }
        if (chord is not null)
        {
            conflictingCommand = _bindings.FirstOrDefault(binding => binding.Key != command && binding.Value == chord).Key;
            if (conflictingCommand is not null)
            {
                error = "conflict";
                return false;
            }
        }
        _bindings[command] = chord;
        return true;
    }

    public void Restore(IReadOnlyDictionary<string, string> saved)
    {
        // Temporarily clear saved entries so a chord whose previous owner was
        // moved or disabled restores independent of the settings-row order.
        foreach (var command in saved.Keys.Where(_bindings.ContainsKey)) _bindings[command] = null;
        foreach (var (command, fallback) in Defaults)
            if (saved.TryGetValue(command, out var value) && !TrySet(command, value, out _))
                TrySet(command, fallback, out _);
    }

    public string? Resolve(PickerShortcut chord, bool pickerOpen, bool terminalFocus, bool composing)
    {
        if (terminalFocus || composing) return null;
        foreach (var (command, active) in _bindings)
            if (active == chord && (pickerOpen || command is Toggle or Effort))
                return command;
        return null;
    }

    public string Display(string command)
    {
        if (_bindings.GetValueOrDefault(command) is not { } binding) return "";
        var key = binding.Key switch
        {
            "up" => "↑", "down" => "↓", "left" => "←", "right" => "→",
            "oemcomma" => ",", _ => binding.Key.ToUpperInvariant()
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
