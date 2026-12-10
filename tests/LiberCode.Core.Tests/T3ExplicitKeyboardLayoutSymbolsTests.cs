using LiberCode.Core.Orchestration;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class T3ExplicitKeyboardLayoutSymbolsTests
{
    private const Mods OptionShift = Mods.Alt | Mods.Shift;
    private const Mods MacChord = Mods.Meta | OptionShift;

    [Fact]
    public void ExplicitLatinEventCharacterWinsAndTheNextSampleDoesNotReuseIt()
    {
        // The layout character is already supplied to the native matcher.
        // No OS layout lookup, capture, focus tracker or command dispatcher.
        var previous = new ShortcutKeyboardEvent("a", "KeyQ", MacChord);
        var later = previous with { Key = "q" };
        Assert.True(Has(previous, "a"));
        Assert.False(Has(previous, "q"));
        Assert.True(Has(later, "q"));
        Assert.False(Has(later, "a"));
        Assert.True(Has(previous, "a"));
    }

    [Fact]
    public void MacOptionSymbolAloneUsesTheKnownPhysicalFallbackWithoutAnInferredLayout()
    {
        var optionSymbol = new ShortcutKeyboardEvent("Æ", "KeyQ", MacChord);
        Assert.True(Has(optionSymbol, "æ"));
        Assert.True(Has(optionSymbol, "q"));
        Assert.False(Has(optionSymbol, "a"));
        Assert.False(Has(optionSymbol with { Modifiers = Mods.Control | OptionShift }, "q"));
    }

    private static bool Has(ShortcutKeyboardEvent sample, string key) =>
        KeybindingMatching.Matches(sample, key, OptionShift, usePrimary: true, isMac: true);
}
