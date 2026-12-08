using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ModelSelectionOptionTests
{
    [Fact]
    public void TypedSelectionsCompareAllFieldsRegardlessOfJsonPropertyOrder()
    {
        var left = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-5.4", "high", "fast");
        var right = JsonSerializer.Deserialize("""
            {"serviceTier":"fast","effort":"high","modelId":"gpt-5.4","driver":0,"instanceId":"codex"}
            """, LiberCodeJsonContext.Default.ModelSelection)!;
        Assert.Equal(left, right);
        Assert.NotEqual(left, right with { Effort = "medium" });
        Assert.NotEqual(left, right with { ModelId = "gpt-5.5" });
        Assert.NotEqual(left, right with { InstanceId = "codex_work" });
        Assert.NotEqual(left, right with { ServiceTier = "default" });
        Assert.NotEqual(left, right with { Thinking = false });
        Assert.NotEqual(left, right with { Ultracode = false });
        Assert.NotEqual(left, right with { ContextWindow = "1m" });
    }

    [Fact]
    public void LegacyUltracodeRequiresBothVerifiedCapabilitiesAndNeverOverridesExplicitOff()
    {
        var model = new ModelDescriptor("fixture-claude", "Fixture", ProviderDriverKind.Claude, ["high", "xhigh"], "high")
            with { SupportsUltracode = true };
        var old = new ModelSelection("fixture", ProviderDriverKind.Claude, model.Id, "ultracode");
        Assert.Equal(old with { Effort = "xhigh", Ultracode = true }, NewThreadDraftPreferences.ValidateSelectionOptions(old, model));
        Assert.Equal(old with { Effort = "high" }, NewThreadDraftPreferences.ValidateSelectionOptions(old, model with { SupportsUltracode = false }));
        Assert.Equal(old with { Effort = "high" }, NewThreadDraftPreferences.ValidateSelectionOptions(old, model with { EffortLevels = ["high"] }));
        Assert.Equal(old with { Effort = "xhigh", Ultracode = false }, NewThreadDraftPreferences.ValidateSelectionOptions(old with { Ultracode = false }, model));
        Assert.Equal(old with { Effort = "" }, ComposerModelOptionPolicy.ValidateCatalogSelection(old, model, restore: false));
    }

    [Fact]
    public void DispatchRejectsForgedOrUnadvertisedOptionsAndLeavesExplicitFastChoice()
    {
        var model = new ModelDescriptor("fixture", "Fixture", ProviderDriverKind.Claude, ["high"], "high");
        var forged = new ModelSelection("fixture", ProviderDriverKind.Claude, model.Id, "typo", "fast", Thinking: true,
            Ultracode: true, ContextWindow: "1m");
        var cleared = forged with { Effort = "", ServiceTier = null, Thinking = null, Ultracode = null, ContextWindow = null };
        Assert.Equal(cleared, ComposerModelOptionPolicy.ValidateCatalogSelection(forged, model, restore: false));
        var supported = model with { SupportsFastMode = true, ServiceTiers = [new("standard", "Standard"), new("fast", "Fast")] };
        Assert.Equal(cleared with { ServiceTier = "fast" }, ComposerModelOptionPolicy.ValidateCatalogSelection(forged, supported, restore: false));
        Assert.Null(ComposerModelOptionPolicy.ValidateCatalogSelection(forged, supported with { Id = "other" }));
    }

    [Fact]
    public void ExistingCustomModelSettingDeduplicatesTrimmedSlugsWithoutFabricatingCapabilities()
    {
        var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Fixture", "", true, true, [],
            Configuration: new ProviderConfiguration(CustomModels: " bare , named\nbare\n named ,"));
        Assert.Collection(ProviderSetup.ConfiguredModels(provider),
            model => { Assert.Equal("bare", model.Id); Assert.Equal("bare", model.Label); Assert.Empty(model.EffortLevels); },
            model => { Assert.Equal("named", model.Id); Assert.Equal("named", model.Label); Assert.Empty(model.EffortLevels); });
    }

    [Fact]
    public void NativeComposerPreservesMultilineCodeAndItsIntentionalRawCommand()
    {
        Assert.Equal("    if ready:\n        print(\"go\")",
            ComposerSlashCommands.TextForSubmission("\n  \n    if ready:\n        print(\"go\")\n\n"));
        Assert.Equal("one line", ComposerSlashCommands.TextForSubmission("  one line  "));
        const string raw = " /compact  keep recent errors ";
        Assert.Same(raw, ComposerSlashCommands.TextForSubmission(raw));
    }
}
