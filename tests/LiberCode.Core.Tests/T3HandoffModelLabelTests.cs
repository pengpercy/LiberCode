using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3HandoffModelLabelTests
{
    // Frozen packages/provider-core/src/modelShortName.test.ts:6–13.
    [Theory]
    [InlineData("Claude Opus 5.5", ProviderDriverKind.Claude, "Opus 5.5")]
    [InlineData("GPT-6.1-Sol", ProviderDriverKind.Codex, "6.1 Sol")]
    [InlineData("Grok 4 Pro", ProviderDriverKind.OpenCode, null)]
    [InlineData("GPT-5.5", ProviderDriverKind.Codex, null)]
    public void DerivesAnAliasOnlyWhenItStillNamesTheModel(string label, ProviderDriverKind driver, string? expected) =>
        Assert.Equal(expected, HandoffModelLabel.ShortName(label, driver));

    [Fact]
    public void ProvidedAliasWinsAndDecorativeVendorAndParentheticalNeedRealWords()
    {
        Assert.Equal("Exact catalog alias", HandoffModelLabel.ShortName("GPT-6.1-Sol", ProviderDriverKind.Codex, "Exact catalog alias"));
        Assert.Equal("Opus 5.5", HandoffModelLabel.ShortName("Anthropic: Claude Opus 5.5", ProviderDriverKind.OpenCode));
        Assert.Null(HandoffModelLabel.ShortName("GPT-5.5 (experimental)", ProviderDriverKind.Codex));
        Assert.Null(HandoffModelLabel.ShortName("Claude " + new string('(', 600), ProviderDriverKind.Claude));
    }
}
