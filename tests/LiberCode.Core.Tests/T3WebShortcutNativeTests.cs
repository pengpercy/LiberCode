using LiberCode.Core.Orchestration;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class T3WebShortcutNativeTests
{
    [Theory] // Frozen T3 apps/web/src/keybindings.test.ts:422.
    [InlineData("@", "Quote", "'", true)]
    [InlineData("\"", "Digit2", "'", false)]
    [InlineData(";", "Comma", ",", true)]
    [InlineData(";", "Slash", ",", false)]
    [InlineData("ArrowRight", "Comma", ",", false)]
    public void LayoutSymbolAndPhysicalPunctuationMatchOnlyTheirOwnChord(
        string key, string code, string target, bool expected)
    {
        Assert.Equal(expected, KeybindingMatching.Matches(new(key, code, Mods.Meta | Mods.Shift),
            target, Mods.Shift, usePrimary: true, isMac: true));
    }

    [Theory] // Frozen T3 apps/web/src/keybindings.test.ts:444/455/466.
    [InlineData("∫", "KeyB", "b", true, true)]
    [InlineData("в", "KeyD", "d", false, true)]
    [InlineData("a", "KeyD", "d", false, false)]
    [InlineData("d", "KeyL", "d", false, true)]
    public void NonLatinCanUsePhysicalLetterButLatinLayoutIsAuthoritative(
        string key, string code, string target, bool alt, bool expected)
    {
        var additional = alt ? Mods.Alt : Mods.None;
        Assert.Equal(expected, KeybindingMatching.Matches(new(key, code, Mods.Meta | additional),
            target, additional, usePrimary: true, isMac: true));
    }

    [Theory] // Frozen T3 apps/web/src/keybindings.test.ts:626 (Windows and Linux both use Control).
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ProvenAltGraphDoesNotTriggerAnOtherwiseValidEffortChord(bool altGraph, bool expected)
    {
        var input = new ShortcutKeyboardEvent("€", "KeyE", Mods.Control | Mods.Alt, altGraph);
        Assert.Equal(expected, KeybindingMatching.Matches(input, "e", Mods.Alt, usePrimary: true, isMac: false));
    }

    [Fact] // Native side of the frozen T3 desktop picker routing at :293.
    public void ConfiguredPickerNumberDoesNotArbitrateAClosedPicker()
    {
        var picker = new ModelPickerShortcuts(isMac: true);
        var key = new PickerShortcut("3", Mods.Meta);
        Assert.Equal(ModelPickerShortcuts.Jump(2), picker.Resolve(key, pickerOpen: true, terminalFocus: false, composing: false));
        Assert.Null(picker.Resolve(key, pickerOpen: false, terminalFocus: false, composing: false));
    }
}
