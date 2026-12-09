using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WebModelChoiceTests
{
    private const string Instance = "claude_work";
    private const string Model = "claude-opus-5-5";
    private static readonly ModelDescriptor Descriptor = new(Model, "Opus", ProviderDriverKind.Claude,
        ["medium", "high"], "medium", ServiceTiers: [new("priority", "Priority")],
        SupportsThinkingToggle: true, SupportsUltracode: true, ContextWindows: ["1m"]);

    [Theory] // T3 apps/web/src/modelSelection.test.ts:108, :186, :408, :683.
    [InlineData("claude", Model, ProviderDriverKind.Claude)]
    [InlineData(Instance, "claude-sonnet-4-6", ProviderDriverKind.Claude)]
    [InlineData(Instance, Model, ProviderDriverKind.Codex)]
    public void CatalogFallbackNeverBorrowsOptionsFromWrongInstanceModelOrDriver(
        string instance, string model, ProviderDriverKind driver)
    {
        var stale = new ModelSelection(instance, driver, model, "high",
            "priority", Thinking: true, Ultracode: true, ContextWindow: "1m");
        var fallback = new ModelSelection(Instance, ProviderDriverKind.Claude, Model, "medium");
        Assert.Equal(fallback, NewThreadDraftPreferences.ChooseCatalogSelection(Instance, Descriptor, stale, stale));
    }

    [Fact] // T3 :353, :358, :365: native new-thread preset chosen as a whole.
    public void ExactProjectPresetNeverInheritsOtherChoiceOptionsEvenIfOptionless()
    {
        var optionless = new ModelSelection(Instance, ProviderDriverKind.Claude, Model, "high");
        var other = optionless with { ServiceTier = "priority", Thinking = true, Ultracode = true, ContextWindow = "1m" };
        Assert.Equal(optionless, NewThreadDraftPreferences.ChooseCatalogSelection(Instance, Descriptor, optionless, other));
        Assert.Equal(other, NewThreadDraftPreferences.ChooseCatalogSelection(Instance, Descriptor, null, other));
        Assert.Equal(other, NewThreadDraftPreferences.ChooseCatalogSelection(Instance, Descriptor, other, optionless));
    }

    [Fact] // T3 :370 / :510: only choices supported by the exact current descriptor persist.
    public void SavedExactChoiceDropsOnlyUnsupportedFieldsAndRetainsExplicitFalse()
    {
        var saved = new ModelSelection(Instance, ProviderDriverKind.Claude, Model, "HIGH",
            "old-tier", Thinking: false, Ultracode: false, ContextWindow: "200k");
        var expected = saved with { Effort = "high", ServiceTier = null, ContextWindow = null };
        Assert.Equal(expected, NewThreadDraftPreferences.ChooseCatalogSelection(Instance, Descriptor, saved, null));
    }
}
