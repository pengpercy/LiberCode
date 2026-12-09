using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderModelAliasLookupTests
{
    [Fact]
    public void CaseVariedDeclaredAliasResolvesTheExactCatalogDescriptorAndCapabilities()
    {
        var model = Model("synthetic-model", "Legacy-Synthetic-Model") with { SupportsThinkingToggle = true };
        var provider = Catalog("owner", model);
        Assert.Same(model, ProviderModelAliasLookup.Resolve(provider, "legacy-synthetic-model"));
        Assert.True(ProviderModelAliasLookup.Resolve(provider, "legacy-synthetic-model")!.SupportsThinkingToggle);
        Assert.Null(ProviderModelAliasLookup.Resolve(provider, "synthetic"));
        Assert.Null(ProviderModelAliasLookup.Resolve(provider, model.Label));
        Assert.Null(ProviderModelAliasLookup.Resolve(provider, " Legacy-Synthetic-Model "));
        Assert.Null(ProviderModelAliasLookup.Resolve(provider, "SYNTHETIC-MODEL"));
    }

    [Fact]
    public void ExactIdAndExactAliasTakePrecedenceButDuplicateOwnersAreRejected()
    {
        var canonical = Model("legacy");
        var lower = Model("one", "legacy", "legacy");
        var upper = Model("two", "LEGACY");
        Assert.Same(canonical, ProviderModelAliasLookup.Resolve(Catalog("owner", lower, upper, canonical), "legacy"));
        Assert.Same(lower, ProviderModelAliasLookup.Resolve(Catalog("owner", lower, upper), "legacy"));
        Assert.Same(upper, ProviderModelAliasLookup.Resolve(Catalog("owner", lower, upper), "LEGACY"));
        Assert.Null(ProviderModelAliasLookup.Resolve(Catalog("owner", lower, upper), "Legacy"));
        Assert.Null(ProviderModelAliasLookup.Resolve(Catalog("owner", lower, Model("three", "legacy")), "legacy"));
        Assert.Null(ProviderModelAliasLookup.Resolve(Catalog("owner", lower, Model("LEGACY")), "Legacy"));
    }

    [Fact]
    public void ADeclaredAliasCannotBeBorrowedFromAnotherInstanceOrDriver()
    {
        var declaring = Catalog("declaring", Model("one", "Shared-Name"));
        var other = Catalog("other", Model("one"),
            Model("foreign", "Shared-Name") with { Driver = ProviderDriverKind.Codex });
        Assert.Equal("one", ProviderModelAliasLookup.Resolve(declaring, "shared-name")?.Id);
        Assert.Null(ProviderModelAliasLookup.Resolve(other, "shared-name"));
        Assert.Null(ProviderModelAliasLookup.Resolve(null, "shared-name"));
    }

    private static ModelDescriptor Model(string id, params string[] aliases) =>
        new(id, $"Label for {id}", ProviderDriverKind.Claude, [], "", Aliases: aliases);
    private static ProviderInstanceInfo Catalog(string id, params ModelDescriptor[] models) =>
        new(id, ProviderDriverKind.Claude, "Fixture", "", true, true, models);
}
