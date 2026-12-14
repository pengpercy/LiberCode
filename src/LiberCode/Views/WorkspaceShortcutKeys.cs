using Avalonia.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

internal static class WorkspaceShortcutKeys
{
    internal static bool IsAltGraphText(KeyEventArgs args) =>
        ReadAltGraphText(args) is { } text &&
        KeybindingMatching.IsAltGraphText(text, altGraph: true, OperatingSystem.IsMacOS());

    private static string? ReadAltGraphText(KeyEventArgs args)
    {
        // Do not confuse an ordinary Ctrl+Alt shortcut with layout text.
        const KeyModifiers ctrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
        var text = args.AlternateKeyText ?? args.KeyText;
        return !OperatingSystem.IsMacOS() && (args.KeyModifiers & ctrlAlt) == ctrlAlt &&
            args.ConsumedModifiers is { } consumed && (consumed & ctrlAlt) == ctrlAlt &&
            text is { Length: 1 } && !char.IsControl(text[0]) ? text : null;
    }

    internal static bool MatchesPrimary(KeyEventArgs args, string key, bool shift = false, bool? macPrimary = null)
    {
        const KeyModifiers known = KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt;
        if ((args.KeyModifiers & ~known) != 0) return false;
        var isMac = macPrimary ?? OperatingSystem.IsMacOS();
        var modifiers = PickerShortcutModifiers.None;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= PickerShortcutModifiers.Control;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= PickerShortcutModifiers.Meta;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= PickerShortcutModifiers.Shift;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= PickerShortcutModifiers.Alt;
        var required = shift ? PickerShortcutModifiers.Shift : PickerShortcutModifiers.None;
        if (!KeybindingMatching.MatchesModifiers(modifiers, required, usePrimary: true, isMac)) return false;

        var altText = ReadAltGraphText(args);
        var altGraph = altText is not null;
        var logical = args.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Enter or Key.Escape or
                          Key.Tab or Key.Home or Key.End or Key.PageDown or Key.PageUp or Key.Delete or
                          Key.Back or Key.ImeProcessed or Key.DeadCharProcessed
            ? args.Key.ToString()
            : altGraph ? altText! : !string.IsNullOrEmpty(args.KeySymbol) ? args.KeySymbol : args.Key.ToString();
        var physical = args.PhysicalKey.ToString();
        if (physical.Length == 1 && char.IsAsciiLetterUpper(physical[0])) physical = "Key" + physical;
        return KeybindingMatching.Matches(new(logical, physical, modifiers, altGraph),
            key, required, usePrimary: true, isMac);
    }
}
