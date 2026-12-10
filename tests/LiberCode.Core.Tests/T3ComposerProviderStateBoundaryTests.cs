using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerProviderStateBoundaryTests
{
    private static readonly ModelDescriptor ThinkingOnly = new("fixture", "Fixture", ProviderDriverKind.Codex, [], "",
        SupportsThinkingToggle: true);

    [Fact]
    public void NativeCatalogStripsUndeclaredEffortWithoutLosingExplicitThinkingOff()
    {
        var selected = new ModelSelection("fixture", ThinkingOnly.Driver, ThinkingOnly.Id, "max", Thinking: false);
        Assert.Equal(selected with { Effort = "" },
            ComposerModelOptionPolicy.ValidateCatalogSelection(selected, ThinkingOnly, restore: false));

        var unsupported = ThinkingOnly with { SupportsThinkingToggle = false };
        Assert.Equal(selected with { Effort = "", Thinking = null },
            ComposerModelOptionPolicy.ValidateCatalogSelection(selected, unsupported, restore: false));
    }

    [Fact]
    public void NativeCatalogSeparatesUnsetEffortFromAnExplicitSelectionOfItsDefault()
    {
        var descriptor = ThinkingOnly with { EffortLevels = ["low", "high"], DefaultEffort = "high" };
        var unset = new ModelSelection("fixture", descriptor.Driver, descriptor.Id, "");
        var explicitDefault = unset with { Effort = "high", Thinking = false };
        Assert.Equal(unset with { Effort = "high" },
            ComposerModelOptionPolicy.ValidateCatalogSelection(unset, descriptor, restore: true));
        Assert.Equal(unset, ComposerModelOptionPolicy.ValidateCatalogSelection(unset, descriptor, restore: false));
        Assert.Equal(explicitDefault,
            ComposerModelOptionPolicy.ValidateCatalogSelection(explicitDefault, descriptor, restore: false));
    }
}
