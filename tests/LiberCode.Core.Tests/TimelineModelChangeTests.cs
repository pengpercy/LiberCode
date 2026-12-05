using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TimelineModelChangeTests
{
    private static readonly ProviderInstanceInfo Provider = new(
        "provider-a", ProviderDriverKind.Codex, "Provider", "", true, true,
        [
            new("model-a", "First Model", ProviderDriverKind.Codex, ["low", "high"], "low",
                EffortOptions: [new("low", "Low"), new("high", "High")]),
            new("model-b", "Second Model", ProviderDriverKind.Codex, ["low", "high"], "low",
                EffortOptions: [new("low", "Low"), new("high", "High")]),
            new("no-effort", "No Reasoning", ProviderDriverKind.Codex, [], "")
        ]);

    private static ModelSelection Pick(string model, string effort = "") =>
        new(Provider.InstanceId, Provider.Driver, model, effort);

    [Fact]
    public void UntouchedEffortMatchesTheExplicitDefaultAndUnrelatedOptionsDoNotCreateADivider()
    {
        var before = Pick("model-a");
        var after = Pick("model-a", "low") with { ServiceTier = "fast", Thinking = true, Ultracode = true };
        Assert.Null(TimelineModelChange.Resolve(before, after, [Provider]));
    }

    [Fact]
    public void EffortAloneUsesOnlyCatalogLabelsAndNotModelNames()
    {
        Assert.Equal(new TimelineModelChange("Low", "High", false, true),
            TimelineModelChange.Resolve(Pick("model-a"), Pick("model-a", "high"), [Provider]));
    }

    [Fact]
    public void ModelOnlyAndModelPlusEffortDisplayDifferentDetails()
    {
        Assert.Equal(new TimelineModelChange("First Model", "Second Model", true, false),
            TimelineModelChange.Resolve(Pick("model-a"), Pick("model-b", "low"), [Provider]));
        Assert.Equal(new TimelineModelChange("First Model Low", "Second Model High", true, true),
            TimelineModelChange.Resolve(Pick("model-a"), Pick("model-b", "high"), [Provider]));
    }

    [Fact]
    public void CrossInstanceModelSwitchRequiresVerifiedContinuationOnTheSameDriver()
    {
        var from = Pick("model-a");
        var to = Pick("model-b") with { InstanceId = "provider-b" };
        Assert.Null(TimelineModelChange.Resolve(from, to, [Provider]));
        Assert.NotNull(TimelineModelChange.Resolve(from, to, [Provider], shareVerifiedContinuation: true));
        Assert.Null(TimelineModelChange.Resolve(from, to with { Driver = ProviderDriverKind.Claude },
            [Provider], shareVerifiedContinuation: true));
        Assert.Null(TimelineModelChange.Resolve(from, to with { InstanceId = from.InstanceId, Driver = ProviderDriverKind.Claude },
            [Provider]));
    }

    [Fact]
    public void UnknownCatalogUsesRecordedIdsAndUnsupportedReasoningDoesNotCreateADivider()
    {
        Assert.Equal(new TimelineModelChange("raw-one", "raw-two", false, true),
            TimelineModelChange.Resolve(Pick("unknown", "raw-one"), Pick("unknown", "raw-two"), [Provider]));
        Assert.Null(TimelineModelChange.Resolve(Pick("unknown"), Pick("unknown", "raw-two"), [Provider]));
        Assert.Null(TimelineModelChange.Resolve(Pick("no-effort", "stale-low"), Pick("no-effort", "stale-high"), [Provider]));
    }
}
