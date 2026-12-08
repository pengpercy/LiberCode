using LiberCode.Core.Orchestration;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class T3KeybindingMatchingTests
{
    [Fact] // T3 keybindingMatching.test.ts:29–33.
    public void PunctuationAtALetterPositionCanMatchEitherBinding()
    {
        var keys = KeybindingMatching.ResolveEventKeys(new(",", "KeyW", Mods.None));
        Assert.Contains(",", keys);
        Assert.Contains("w", keys);
    }

    [Fact] // T3 keybindingMatching.test.ts:35–41.
    public void NamedNavigationFromALayoutLayerDoesNotExposeThePhysicalLetter()
    {
        var keys = KeybindingMatching.ResolveEventKeys(new("ArrowRight", "KeyF", Mods.Control | Mods.Shift));
        Assert.Contains("arrowright", keys);
        Assert.DoesNotContain("f", keys);
    }

    [Fact] // T3 keybindingMatching.test.ts:48–61.
    public void PrimaryMapsToMetaOnMacAndControlElsewhere()
    {
        Assert.True(KeybindingMatching.MatchesModifiers(Mods.Meta, Mods.None, usePrimary: true, isMac: true));
        Assert.False(KeybindingMatching.MatchesModifiers(Mods.Control, Mods.None, usePrimary: true, isMac: true));
        Assert.True(KeybindingMatching.MatchesModifiers(Mods.Control, Mods.None, usePrimary: true, isMac: false));
        Assert.False(KeybindingMatching.MatchesModifiers(Mods.Meta, Mods.None, usePrimary: true, isMac: false));
    }

    [Fact] // T3 keybindingMatching.test.ts:63–72.
    public void ExtraModifierPreventsAnOtherwiseMatchingChord()
    {
        Assert.False(KeybindingMatching.MatchesModifiers(Mods.Control | Mods.Shift | Mods.Alt,
            Mods.Control | Mods.Shift, usePrimary: false, isMac: false));
    }

    [Fact] // T3 keybindingMatching.test.ts:76–84.
    public void ExplicitAltGraphWithSymbolIsTextRatherThanCtrlAltOffMac()
    {
        var ctrlAlt = Mods.Control | Mods.Alt;
        var ordinary = new ShortcutKeyboardEvent("€", null, ctrlAlt);
        var altGraph = ordinary with { AltGraph = true };
        Assert.True(KeybindingMatching.Matches(ordinary, "€", ctrlAlt, usePrimary: false, isMac: false));
        Assert.False(KeybindingMatching.Matches(altGraph, "€", ctrlAlt, usePrimary: false, isMac: false));
        Assert.True(KeybindingMatching.Matches(altGraph, "€", ctrlAlt, usePrimary: false, isMac: true));
    }
}
