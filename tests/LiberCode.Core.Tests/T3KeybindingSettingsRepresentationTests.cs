using LiberCode.Core.Orchestration;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class T3KeybindingSettingsRepresentationTests
{
    // T3 KeybindingsSettings.logic.test.ts:40; native text config parses an
    // equivalent chord, rather than recording/serializing an actual keypress.
    [Theory]
    [InlineData(true, Mods.Meta)]
    [InlineData(false, Mods.Control)]
    public void PlatformNeutralConfigTextAgreesWithTheSynthesizedChord(bool isMac, Mods mod)
    {
        var chord = PickerShortcut.FromKeyboardEvent("K", "K", "K", mod | Mods.Shift);
        Assert.True(PickerShortcut.TryParse("mod+shift+k", isMac, out var configured));
        Assert.Equal(configured, chord);
    }

    // :71; compare native normalization with its portable text representation.
    [Fact]
    public void ShiftedDigitGlyphNormalizesToThePhysicalDigit()
    {
        var chord = PickerShortcut.FromKeyboardEvent("None", "Digit2", "@", Mods.Meta | Mods.Shift);
        Assert.True(PickerShortcut.TryParse("mod+shift+2", isMac: true, out var configured));
        Assert.Equal(new PickerShortcut("2", Mods.Meta | Mods.Shift), chord);
        Assert.Equal(configured, chord);
    }

    // :90; passive matching only, no recording, upsert, or command resolution.
    [Theory]
    [InlineData("#", "Backslash", Mods.None, "#")]
    [InlineData("'", "Backslash", Mods.Shift, "'")]
    [InlineData("¡", "Digit1", Mods.Alt, "1")]
    [InlineData("π", "KeyP", Mods.Alt, "p")]
    [InlineData("¬", "KeyP", Mods.Alt, "¬")]
    [InlineData("æ", "KeyQ", Mods.Alt, "æ")]
    public void LogicalPunctuationAndPhysicalAltFormsCanBeComparedAsData(
        string glyph, string physical, Mods modifiers, string expected)
    {
        var input = new ShortcutKeyboardEvent(glyph, physical, modifiers);
        Assert.True(KeybindingMatching.Matches(input, expected, modifiers, usePrimary: false, isMac: true));
    }
}
