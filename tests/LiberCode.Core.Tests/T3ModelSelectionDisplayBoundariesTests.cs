using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ModelSelectionDisplayBoundariesTests
{
    [Fact]
    public void TypedOptionChangesRemainDistinctWithoutInventingAModelOrEffortDivider()
    {
        var original = new ModelSelection("fixture", ProviderDriverKind.Codex, "model-a", "high", "standard");
        var preferenceOnly = original with { ServiceTier = "fast" };

        Assert.NotEqual(original, preferenceOnly);
        Assert.Null(TimelineModelChange.Resolve(original, preferenceOnly));

        var otherModel = preferenceOnly with { ModelId = "model-b" };
        var divider = Assert.IsType<TimelineModelChange>(TimelineModelChange.Resolve(original, otherModel));
        Assert.Equal(new TimelineModelChange("model-a", "model-b", ModelChanged: true, EffortChanged: false), divider);
    }

    [Fact]
    public void ModelAndEffortCaptionsUseTheExistingSelectionInstanceCatalogOnly()
    {
        const ProviderDriverKind driver = ProviderDriverKind.Codex;
        var primary = new ProviderInstanceInfo("primary", driver, "Primary", "", true, true,
            [Catalog("model-a", "Primary A", "Primary High"), Catalog("model-b", "Primary B", "Primary Strong")]);
        var other = new ProviderInstanceInfo("other", driver, "Other", "", true, true,
            [Catalog("model-a", "Other A", "Other High"), Catalog("model-b", "Other B", "Other Strong")]);

        ModelSelection before = new("primary", driver, "model-a", "high");
        ModelSelection after = new("primary", driver, "model-b", "low");
        var divider = Assert.IsType<TimelineModelChange>(TimelineModelChange.Resolve(before, after, [other, primary]));
        Assert.Equal(new TimelineModelChange("Primary A Primary High", "Primary B Primary Strong", true, true), divider);
        Assert.Null(TimelineModelChange.Resolve(before, after with { InstanceId = "other" }, [other, primary]));

        static ModelDescriptor Catalog(string id, string label, string effortLabel) =>
            new(id, label, ProviderDriverKind.Codex, ["high", "low"], "high",
                EffortOptions: [new(id == "model-a" ? "high" : "low", effortLabel)]);
    }
}
