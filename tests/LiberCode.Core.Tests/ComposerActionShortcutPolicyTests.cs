using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerActionShortcutPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenAlternateAndBackgroundLettersRemainExactAndPlatformIndependent(bool isMac)
    {
        var result = ComposerActionShortcutPolicy.Resolve("alt+q", "alt+b", isMac);
        Assert.Equal(new PickerShortcut("q", PickerShortcutModifiers.Alt), result.Alternate);
        Assert.Equal(new PickerShortcut("b", PickerShortcutModifiers.Alt), result.Background);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedOrNonScopedGesturesDoNotAcquireAnActionSlot(bool isMac)
    {
        foreach (var text in new string?[]
                 {
                     null, "", "off", "q", "shift+q", "ctrl+alt+q", "mod+alt+q", "alt+shift+q",
                     "alt+alt+q", "alt+enter", "alt+1", "alt+?", "alt+é", "alt+imeprocessed", "alt++q"
                 })
            Assert.Null(ComposerActionShortcutPolicy.Parse(text, isMac));

        var result = ComposerActionShortcutPolicy.Resolve("ctrl+alt+q", "alt+b", isMac);
        Assert.Null(result.Alternate);
        Assert.Equal(new PickerShortcut("b", PickerShortcutModifiers.Alt), result.Background);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EquivalentNormalizedDuplicateDisablesBothWithoutChoosingAPrecedence(bool isMac)
    {
        Assert.Equal(new PickerShortcut("q", PickerShortcutModifiers.Alt),
            ComposerActionShortcutPolicy.Parse(" AlT + Q ", isMac));
        var result = ComposerActionShortcutPolicy.Resolve(" Alt + Q ", "alt+q", isMac);
        Assert.Null(result.Alternate);
        Assert.Null(result.Background);
    }
}
