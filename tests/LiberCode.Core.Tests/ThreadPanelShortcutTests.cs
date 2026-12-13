using LiberCode.Core.Orchestration;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class ThreadPanelShortcutTests
{
    [Fact] // Frozen keybindings.test.ts:319–342 (MacIntel keyboard events, not a physical macOS run).
    public void ConfiguredThreadPanelShortcutReplacesDefaultOnMac()
    {
        var configured = PickerShortcut.FromKeyboardEvent("B", "B", "b", Mods.Meta | Mods.Alt | Mods.Shift);
        var original = configured with { Modifiers = Mods.Meta | Mods.Shift };
        Assert.True(KeybindingMatching.MatchesThreadPanel(configured, alternate: true, isMac: true));
        Assert.False(KeybindingMatching.MatchesThreadPanel(original, alternate: true, isMac: true));
        Assert.False(KeybindingMatching.MatchesThreadPanel(configured, alternate: false, isMac: true));
        Assert.True(KeybindingMatching.MatchesThreadPanel(original, alternate: false, isMac: true));
        Assert.False(KeybindingMatching.MatchesThreadPanel(configured, alternate: true, isMac: false));
    }

    [Fact]
    public void ThreadPanelRequiresExactControlChordOffMac()
    {
        var plain = new PickerShortcut("b", Mods.Control | Mods.Shift);
        var custom = plain with { Modifiers = plain.Modifiers | Mods.Alt };
        Assert.True(KeybindingMatching.MatchesThreadPanel(plain, alternate: false, isMac: false));
        Assert.False(KeybindingMatching.MatchesThreadPanel(plain, alternate: true, isMac: false));
        Assert.True(KeybindingMatching.MatchesThreadPanel(custom, alternate: true, isMac: false));
        Assert.False(KeybindingMatching.MatchesThreadPanel(custom with { Key = "n" }, alternate: true, isMac: false));
        Assert.False(KeybindingMatching.MatchesThreadPanel(custom, alternate: true, isMac: true));
    }
}
