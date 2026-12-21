using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class ModelPickerShortcutTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DefaultsUsePlatformModAndOnlyJumpOrCycleInThePicker(bool isMac)
    {
        var shortcuts = new ModelPickerShortcuts(isMac);
        var mod = isMac ? Meta : Control;
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "M", mod | Shift));
        Assert.Equal(ModelPickerShortcuts.Effort, Resolve(shortcuts, "E", mod | Shift));
        Assert.Null(Resolve(shortcuts, "M", (isMac ? Control : Meta) | Shift));
        Assert.Null(Resolve(shortcuts, "Up", mod | Shift));
        Assert.Null(Resolve(shortcuts, "D1", mod));
        Assert.Equal(ModelPickerShortcuts.PreviousProvider, Resolve(shortcuts, "Up", mod | Shift, open: true));
        Assert.Equal(ModelPickerShortcuts.NextProvider, Resolve(shortcuts, "Down", mod | Shift, open: true));
        for (var i = 0; i < 9; i++)
        {
            var action = Resolve(shortcuts, $"D{i + 1}", mod, open: true);
            Assert.Equal(ModelPickerShortcuts.Jump(i), action);
            Assert.Equal(i, ModelPickerShortcuts.JumpIndex(action!));
        }
    }

    [Theory]
    [InlineData("None", "M", "ь", Control | Shift, false, ModelPickerShortcuts.Toggle)]
    [InlineData("None", "M", null, Meta | Shift, false, ModelPickerShortcuts.Toggle)]
    [InlineData("X", "M", "x", Control | Shift, false, null)]
    [InlineData("X", "M", null, Control | Shift, false, null)]
    [InlineData("M", "X", "m", Meta | Shift, false, ModelPickerShortcuts.Toggle)]
    [InlineData("OemOpenBrackets", "Digit2", "é", Control, true, "modelPicker.jump.2")]
    [InlineData("OemOpenBrackets", "Digit2", "é", Control, false, null)]
    [InlineData("OemOpenBrackets", "Digit2", "é", None, true, null)]
    [InlineData("F8", "F8", null, Control | Shift, false, null)]
    public void MatchingUsesPhysicalFallbackWithoutOverridingRecognizedLayoutLetters(string virtualKey,
        string physicalKey, string? layoutSymbol, PickerShortcutModifiers modifiers, bool pickerOpen, string? expected)
    {
        var shortcuts = new ModelPickerShortcuts((modifiers & Meta) == Meta);
        var chord = PickerShortcut.FromKeyboardEvent(virtualKey, physicalKey, layoutSymbol, modifiers);
        Assert.Equal(expected, shortcuts.Resolve(chord, pickerOpen, terminalFocus: false, composing: false));
        Assert.Null(shortcuts.Resolve(chord, pickerOpen, terminalFocus: false, composing: true));
        Assert.Null(shortcuts.Resolve(chord, pickerOpen, terminalFocus: true, composing: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModifiedSpaceRestoresInTheModelPickerWithoutClaimingTextInput(bool isMac)
    {
        var shortcuts = new ModelPickerShortcuts(isMac);
        var localMod = isMac ? Meta : Control;
        const string value = "mod+alt+space";
        var binding = PickerShortcut.FromKeyboardEvent("Space", "Space", " ", localMod | Alt);

        Assert.True(PickerShortcut.TryParse(value, isMac, out var parsed));
        Assert.Equal(binding, parsed);
        Assert.Empty(shortcuts.Restore(new Dictionary<string, string> { [ModelPickerShortcuts.Toggle] = value }));
        Assert.Equal(ModelPickerShortcuts.Toggle, shortcuts.Resolve(binding, false, false, false));
        Assert.Null(shortcuts.Resolve(binding, false, terminalFocus: true, composing: false));
        Assert.Null(shortcuts.Resolve(binding, false, terminalFocus: false, composing: true));
        Assert.Null(Resolve(shortcuts, "Space", None, open: true));

        Assert.False(shortcuts.TrySet(ModelPickerShortcuts.Effort, value, out var error, out var owner));
        Assert.Equal("conflict", error);
        Assert.Equal(ModelPickerShortcuts.Toggle, owner);
        Assert.False(PickerShortcut.TryParse("space", isMac, out _));
        Assert.False(PickerShortcut.TryParse("alt+space", isMac, out _));
        Assert.False(PickerShortcut.TryParse("mod+space", isMac, out _));
    }

    [Fact]
    public void RestoredOverridesAreIndependentOfRowOrderAndHonorTerminalAndIme()
    {
        var shortcuts = new ModelPickerShortcuts(isMac: false);
        shortcuts.Restore(new Dictionary<string, string>
        {
            [ModelPickerShortcuts.Toggle] = "mod+shift+e",
            [ModelPickerShortcuts.Effort] = " F7 ",
            [ModelPickerShortcuts.NextProvider] = "ctrl+alt+j",
            [ModelPickerShortcuts.Jump(0)] = "off",
            [ModelPickerShortcuts.Jump(1)] = "ctrl+alt+2",
        });
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "E", Control | Shift));
        Assert.Null(Resolve(shortcuts, "M", Control | Shift));
        Assert.Equal(ModelPickerShortcuts.Effort, Resolve(shortcuts, "F7", None));
        Assert.Null(Resolve(shortcuts, "J", Control | Alt));
        Assert.Equal(ModelPickerShortcuts.NextProvider, Resolve(shortcuts, "J", Control | Alt, open: true));
        Assert.Null(Resolve(shortcuts, "D1", Control, open: true));
        Assert.Equal(ModelPickerShortcuts.Jump(1), Resolve(shortcuts, "D2", Control | Alt, open: true));
        Assert.Equal("Ctrl+Alt+2", shortcuts.Display(ModelPickerShortcuts.Jump(1)));
        Assert.Empty(shortcuts.Display(ModelPickerShortcuts.Jump(0)));
        var chord = PickerShortcut.FromKey("E", Control | Shift);
        Assert.Null(shortcuts.Resolve(chord, pickerOpen: false, terminalFocus: true, composing: false));
        Assert.Null(shortcuts.Resolve(chord, pickerOpen: true, terminalFocus: false, composing: true));
    }

    [Theory]
    [InlineData("cmd+shift+e", "conflict")]
    [InlineData("cmd+f", "reserved")]
    [InlineData("cmd+enter", "reserved")]
    [InlineData("cmd+shift+a", "reserved")]
    [InlineData("mod+shift+mod+m", "invalid")]
    [InlineData("left", "invalid")]
    [InlineData("option+c", "invalid")]
    [InlineData("invalid+shift+m", "invalid")]
    [InlineData("cmd+escape", "unsupported")]
    [InlineData("cmd+", "invalid")]
    public void RejectsConflictsAndInvalidKeysWithoutReplacingActiveShortcut(string chord, string reason)
    {
        var shortcuts = new ModelPickerShortcuts(isMac: true);
        Assert.False(shortcuts.TrySet(ModelPickerShortcuts.Toggle, chord, out var error));
        Assert.Equal(reason, error);
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "M", Meta | Shift));
    }

    [Theory]
    [InlineData(true, "cmd+shift+e", "⇧⌘E")]
    [InlineData(false, "ctrl+shift+e", "Ctrl+Shift+E")]
    public void ShowsTheExactOwnerOfAnAliasedConflictWithoutChangingEitherBinding(bool isMac, string chord, string display)
    {
        var shortcuts = new ModelPickerShortcuts(isMac);
        var platformMod = isMac ? Meta : Control;
        Assert.False(shortcuts.TrySet(ModelPickerShortcuts.Toggle, chord, out var error, out var conflictingCommand));
        Assert.Equal("conflict", error);
        Assert.Equal(ModelPickerShortcuts.Effort, conflictingCommand);
        Assert.Equal(display, shortcuts.Display(conflictingCommand!));
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "M", platformMod | Shift));
        Assert.Equal(ModelPickerShortcuts.Effort, Resolve(shortcuts, "E", platformMod | Shift));

        Assert.True(shortcuts.TrySet(ModelPickerShortcuts.Effort, "off", out error, out conflictingCommand));
        Assert.Null(conflictingCommand);
        Assert.True(shortcuts.TrySet(ModelPickerShortcuts.Toggle, chord, out error, out conflictingCommand));
        Assert.Null(conflictingCommand);
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "E", platformMod | Shift));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreExplainsRejectedChordsAndPreservesTheirDefaults(bool isMac)
    {
        var shortcuts = new ModelPickerShortcuts(isMac);
        var platformMod = isMac ? Meta : Control;
        var issues = shortcuts.Restore(new Dictionary<string, string>
        {
            [ModelPickerShortcuts.Toggle] = "mod+shift+e",
            [ModelPickerShortcuts.Effort] = "mod+escape",
            [ModelPickerShortcuts.PreviousProvider] = "f9",
            [ModelPickerShortcuts.NextProvider] = "f9",
        });

        Assert.Equal(new PickerShortcutIssue("unsupported"), issues[ModelPickerShortcuts.Effort]);
        Assert.Equal(new PickerShortcutIssue("conflict", ModelPickerShortcuts.Effort), issues[ModelPickerShortcuts.Toggle]);
        Assert.Equal(new PickerShortcutIssue("conflict", ModelPickerShortcuts.PreviousProvider), issues[ModelPickerShortcuts.NextProvider]);
        Assert.Equal(ModelPickerShortcuts.Toggle, Resolve(shortcuts, "M", platformMod | Shift));
        Assert.Equal(ModelPickerShortcuts.Effort, Resolve(shortcuts, "E", platformMod | Shift));
        Assert.Equal(ModelPickerShortcuts.PreviousProvider, Resolve(shortcuts, "F9", None, open: true));
        Assert.Equal(ModelPickerShortcuts.NextProvider, Resolve(shortcuts, "Down", platformMod | Shift, open: true));
    }

    private static string? Resolve(ModelPickerShortcuts bindings, string key, PickerShortcutModifiers modifiers, bool open = false)
        => bindings.Resolve(PickerShortcut.FromKey(key, modifiers), open, terminalFocus: false, composing: false);
}
