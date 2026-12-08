using System.Text;
using System.Text.Json;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;
using Mods = LiberCode.Core.Orchestration.PickerShortcutModifiers;

namespace LiberCode.Core.Tests;

public sealed class T3KeybindingProfilesTests
{
    [Fact] // T3 keybindings.test.ts:21–31; native defaults and hash, not a wire digest.
    public void DefaultSignatureIsStableBoundedAndChangesWithRulesOrderOrLimit()
    {
        var defaults = ModelPickerShortcuts.Defaults.Select(row => new ShortcutProfileRule(row.Command, row.Default)).ToArray();
        var signature = ModelPickerShortcuts.DefaultsSignature;
        Assert.Matches("^[a-f0-9]{16}$", signature);
        Assert.Equal(signature, OrderedShortcutProfile.Signature(defaults.ToArray(), defaults.Length));
        Assert.NotEqual(signature, OrderedShortcutProfile.Signature(defaults.Reverse().ToArray(), defaults.Length));
        Assert.NotEqual(signature, OrderedShortcutProfile.Signature(defaults, defaults.Length + 1));
        defaults[0] = defaults[0] with { Key = "mod+shift+b" };
        Assert.NotEqual(signature, OrderedShortcutProfile.Signature(defaults, defaults.Length));
    }

    [Fact] // T3 keybindings.test.ts:35–45; exact empty compact profile, different defaults/catalog size.
    public void DefaultProfileNeedsNoOverridesAndRoundTrips()
    {
        var defaults = ModelPickerShortcuts.Defaults.Select(row => new ShortcutProfileRule(row.Command, row.Default)).ToArray();
        var overrides = OrderedShortcutProfile.Extract(defaults, defaults, defaults.Length);
        Assert.Empty(overrides);
        Assert.Equal(2, JsonSerializer.SerializeToUtf8Bytes(overrides).Length);
        Assert.Equal(defaults, OrderedShortcutProfile.Merge(defaults, overrides, defaults.Length));
    }

    [Fact] // T3 keybindings.test.ts:47–116; pure fixture rules, not a settings/action allowlist expansion.
    public void CompactProfileKeepsOverridesUnbindsSiblingRulesAndOpaqueScriptInOrder()
    {
        ShortcutProfileRule[] defaults = [new("chat.new", "mod+shift+o", "!terminalFocus"),
            new("terminal.toggle", "mod+j"), new("diff.toggle", "mod+d"), new("native.other", "mod+w")];
        ShortcutProfileRule[] custom = [defaults[0], new("terminal.toggle", "mod+alt+y"),
            new("diff.toggle", "mod+d", "false"), new("chat.new", "mod+alt+n"), new("script.build.run", "mod+shift+b")];
        var resolved = OrderedShortcutProfile.Merge(defaults, custom, 32);
        var extracted = OrderedShortcutProfile.Extract(defaults, resolved, 32);
        Assert.Equal(custom, extracted);
        Assert.Equal(resolved, OrderedShortcutProfile.Merge(defaults, extracted, 32));
    }

    [Fact] // T3 keybindings.test.ts:118–142.
    public void FullProfileIsRetainedWhenCompactFormWouldFlipPrecedenceOrExceedLimit()
    {
        ShortcutProfileRule[] defaults = [new("terminal.toggle", "mod+j"), new("native.other", "mod+w")];
        ShortcutProfileRule[] resolved = [new("script.before-default.run", "mod+j"), .. defaults];
        Assert.Same(resolved, OrderedShortcutProfile.Extract(defaults, resolved, 32));
        Assert.Equal(resolved, OrderedShortcutProfile.Merge(defaults, resolved, 32));

        var overflow = Enumerable.Range(0, 8).Select(i => new ShortcutProfileRule($"script.test-{i}.run", "mod+alt+f1")).ToArray();
        Assert.Same(overflow, OrderedShortcutProfile.Extract(defaults, overflow, 8));
        Assert.Equal(overflow, OrderedShortcutProfile.Merge(defaults, overflow, 8));
    }

    [Fact] // T3 keybindings.test.ts:144–295: ordering invariant only; no Composer mode transformation or dispatch.
    public void ReorderedIdenticalRulesStayExplicitEvenWhenOtherCommandsAreOverridden()
    {
        ShortcutProfileRule[] defaults = [new("fixture.steer", "mod+shift+enter"), new("fixture.steer", "ctrl+enter"),
            new("fixture.send", "mod+enter"), new("fixture.other", "mod+j")];
        ShortcutProfileRule[] custom = [new("fixture.other", "mod+alt+y"), defaults[0], defaults[1]];
        var reordered = OrderedShortcutProfile.Merge(defaults, custom, 32);
        Assert.Same(reordered, OrderedShortcutProfile.Extract(defaults, reordered, 32));
        Assert.Equal(reordered, OrderedShortcutProfile.Merge(defaults, reordered, 32));
        Assert.Equal(["fixture.send", "fixture.other", "fixture.steer", "fixture.steer"], reordered.Select(rule => rule.Command));
    }

    [Fact] // T3 keybindings.test.ts:297–364; exact lexical alias/order behavior, not navigation or usage command dispatch.
    public void DistinctKeysMatchedByTheSamePhysicalEventKeepTheirOrder()
    {
        Verify("ü", "[", "BracketLeft", Mods.Meta);
        Verify("!", "1", "Digit1", Mods.Meta | Mods.Shift);

        static void Verify(string typed, string fallback, string code, Mods mods)
        {
            ShortcutProfileRule[] defaults = [new("fixture.default", fallback)];
            ShortcutProfileRule[] custom = [new("fixture.custom", typed), defaults[0]];
            var resolved = OrderedShortcutProfile.Merge(defaults, custom, 32);
            Assert.Same(resolved, OrderedShortcutProfile.Extract(defaults, resolved, 32));
            var input = new ShortcutKeyboardEvent(typed, code, mods);
            Assert.Equal(["fixture.custom", "fixture.default"],
                OrderedShortcutProfile.Merge(defaults, resolved, 32)
                    .Where(rule => KeybindingMatching.Matches(input, rule.Key, mods, usePrimary: false, isMac: true))
                    .Select(rule => rule.Command));
            Assert.Equal([custom[0]], OrderedShortcutProfile.Extract(defaults,
                OrderedShortcutProfile.Merge(defaults, [custom[0]], 32), 32));
        }
    }

    [Fact]
    public void ExistingSettingsImportDoesNotPersistEquivalentDefaultAndCanResetARealOverride()
    {
        var root = Directory.CreateTempSubdirectory("libercode-shortcut-profile-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            const string key = "keybindings:modelPicker.jump.1";
            var file = Encoding.UTF8.GetBytes("""[{"command":"modelPicker.jump.1","key":"control+1"}]""");
            Assert.Equal(PickerShortcutImportStatus.NoChanges, store.PreviewPickerShortcutImport(file, isMac: false).Status);
            Assert.Null(store.ReadSetting(key));

            store.WriteSetting(key, "off");
            var plan = Assert.IsType<PickerShortcutImportPlan>(store.PreviewPickerShortcutImport(file, isMac: false).Plan);
            Assert.Equal("mod+1", Assert.Single(plan.Changes).After);
            Assert.Equal("off", store.ReadSetting(key));
            Assert.Equal(PickerShortcutImportStatus.Applied, store.ApplyPickerShortcutImport(plan));
            Assert.Null(store.ReadSetting(key));
            Assert.Equal(PickerShortcutImportStatus.Undone, store.UndoPickerShortcutImport(plan));
            Assert.Equal("off", store.ReadSetting(key));
        }
        finally { root.Delete(recursive: true); }
    }
}
