using Avalonia.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

internal static class WorkspaceShortcutKeys
{
    internal static bool MatchesPrimary(KeyEventArgs args, string key, bool shift = false)
    {
        const KeyModifiers known = KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt;
        if ((args.KeyModifiers & ~known) != 0) return false;
        var isMac = OperatingSystem.IsMacOS();
        var modifiers = PickerShortcutModifiers.None;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= PickerShortcutModifiers.Control;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= PickerShortcutModifiers.Meta;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= PickerShortcutModifiers.Shift;
        if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= PickerShortcutModifiers.Alt;
        var required = shift ? PickerShortcutModifiers.Shift : PickerShortcutModifiers.None;
        if (!KeybindingMatching.MatchesModifiers(modifiers, required, usePrimary: true, isMac)) return false;

        // Only treat layout text as AltGraph when Avalonia positively reports
        // that both modifiers contributed to text, not simply from Ctrl+Alt.
        const KeyModifiers ctrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
        var altText = args.AlternateKeyText ?? args.KeyText;
        var altGraph = !isMac && args.ConsumedModifiers is { } consumed && (consumed & ctrlAlt) == ctrlAlt &&
            altText is { Length: 1 } && !char.IsControl(altText[0]);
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
