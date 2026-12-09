using LiberCode.Core.Orchestration;
using Xunit;
using Model = LiberCode.Core.Orchestration.ModelPickerSearch.Fields;

namespace LiberCode.Core.Tests;

public sealed class T3ModelSearchNormalizationTests
{
    [Theory]
    [InlineData("Caf\u00e9 Pro", "Cafe\u0301 Pro")]
    [InlineData("Cafe\u0301 Pro", "Caf\u00e9 Pro")]
    public void CanonicallyEquivalentAccentsMatchWithoutRewritingVisibleModelLabels(string label, string query)
    {
        var model = new Model(label, "pi", "Pi");
        var result = Assert.Single(Search([model], query));
        Assert.Same(model, result);
        Assert.Equal(label, result.Name);
        Assert.Empty(Search([model], "Cafe Pro"));
    }

    [Fact]
    public void InvalidUtf16InAnUnrelatedLabelCannotAbortSearch()
    {
        // Build the incomplete UTF-16 code unit at runtime rather than passing it through xUnit metadata.
        var incomplete = new Model("label " + (char)0xD800, "pi", "Pi");
        var valid = new Model("Caf\u00e9 Pro", "pi", "Pi");
        Assert.Same(valid, Assert.Single(Search([incomplete, valid], "Cafe\u0301 Pro")));
        Assert.Same(incomplete, Assert.Single(Search([incomplete], incomplete.Name)));
    }

    [Fact]
    public void ExactTokenFieldsRankAheadOfAWorkingFuzzyMatch()
    {
        var exact = new Model("Claude Opus 4.7", "opencode", "opencode", SubProvider: "GitHub Copilot");
        var fuzzy = exact with { SubProvider = "GitHub Cxoxpxixlxoxt" };
        Assert.Same(exact, Assert.Single(Search([exact], "coplt op")));
        var ranked = Search([fuzzy, exact], "copilot opus");
        Assert.Collection(ranked, model => Assert.Same(exact, model), model => Assert.Same(fuzzy, model));
    }

    [Fact]
    public void OrderedUnstarredVersionsAndExactNamesMatchFrozenCatalog()
    {
        Model[] catalog =
        [
            new("Claude Opus 5.5", "claudeAgent", "Claude"),
            new("Claude Sonnet 5.5", "claudeAgent", "Claude"),
            new("Claude Opus 5", "claudeAgent", "Claude"),
            new("Claude Opus 4.8", "claudeAgent", "Claude"),
            new("Claude Opus 4.7", "claudeAgent", "Claude"),
            new("Claude Opus 4.6", "claudeAgent", "Claude"),
            new("Claude Opus 4.5", "claudeAgent", "Claude"),
            new("GPT-6.1 Sol", "codex", "Codex"),
            new("GPT-6 Sol", "codex", "Codex"),
            new("Grok 4.7", "grok", "Grok"),
            new("Grok 4.6", "grok", "Grok"),
            new("Grok 4.5", "grok", "Grok"),
        ];
        string[] Names(string query) => Search(catalog, query).Select(row => row.Name).ToArray();
        Assert.Equal(["Claude Opus 4.8", "Claude Opus 4.7", "Claude Opus 4.6", "Claude Opus 4.5"],
            Names("opus 4"));
        Assert.Equal(["Claude Opus 5.5", "Claude Opus 5", "Claude Opus 4.5"], Names("opus 5"));
        Assert.Equal(["Claude Opus 5.5"], Names("opus 5."));
        Assert.Equal(["GPT-6 Sol", "GPT-6.1 Sol"], Names("gpt-6 sol").Take(2));
        Assert.Equal(["Claude Opus 5", "Claude Opus 5.5"], Names("claude opus 5").Take(2));
        Assert.Equal("Grok 4.6", Names("Grok 4.6")[0]);
    }

    private static Model[] Search(Model[] models, string query) =>
        ModelPickerSearch.Rank(models, query, item => item).ToArray();
}
