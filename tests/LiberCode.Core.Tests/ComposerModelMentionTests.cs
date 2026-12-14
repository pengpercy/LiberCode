using LiberCode.Core.Orchestration;
using Xunit;
using Fields = LiberCode.Core.Orchestration.ModelPickerSearch.Fields;

namespace LiberCode.Core.Tests;

public sealed class ComposerModelMentionTests
{
    // Frozen packages/client-runtime/src/composerModelMentions.test.ts:38–64.
    private static readonly (string Id, Fields Fields)[] Models =
    [
        ("traex:gpt", new("GPT-6.1", "codex", "Traex")),
        ("opencode:traex-gpt", new("GPT-6.1", "opencode", "OpenCode", SubProvider: "Traex")),
        ("opencode:opus", new("Claude Opus 5.5", "opencode", "OpenCode", SubProvider: "Anthropic")),
        ("claude:opus", new("Claude Opus 5.5", "claudeAgent", "Claude"))
    ];

    private static string[] Rank(string query) =>
        ModelPickerSearch.RankMentions(Models, query, row => row.Fields).Select(row => row.Id).ToArray();

    [Theory]
    [InlineData("")]
    [InlineData(":/---")]
    [InlineData("g")]
    [InlineData("pus")]
    public void BareShortAndInfixQueriesLeaveTheMenuForFiles(string query) => Assert.Empty(Rank(query));

    [Fact]
    public void IncludesEveryProviderServingTheSameName() =>
        Assert.Equal(["opencode:traex-gpt", "traex:gpt"], Rank("gpt").Order(StringComparer.Ordinal).ToArray());

    [Fact]
    public void NormalizesAccentsWithoutSplittingWordsAtCombiningMarks()
    {
        Fields[] accented = [new("Café Pro", "pi", "Pi"), new("X\u0308yz", "pi", "Pi")];
        Assert.Same(accented[0], Assert.Single(ModelPickerSearch.RankMentions(accented, "cafe\u0301", row => row)));
        Assert.Empty(ModelPickerSearch.RankMentions(accented, "yz", row => row));
    }

    [Theory]
    [InlineData("opencode:traex")]
    [InlineData("opencode/gpt")]
    [InlineData("opencode-gpt")]
    public void NarrowsAcrossProviderAndModelFields(string query) =>
        Assert.Equal("opencode:traex-gpt", Assert.Single(Rank(query)));

    [Fact]
    public void PreservesAHyphenatedMatchBeforeTryingSeparateWordsAndCapsAfterRanking()
    {
        Fields[] variants = [new("Pro-X", "pi", "Pi"), new("Pro X", "pi", "Pi")];
        Assert.Same(variants[0], Assert.Single(ModelPickerSearch.RankMentions(variants, "pro-x", row => row)));
        var many = Enumerable.Range(0, 9).Select(n => new Fields($"Pro {n}", "pi", "Pi"))
            .Append(new("Pro", "pi", "Pi"));
        var matches = ModelPickerSearch.RankMentions(many, "pro", row => row);
        Assert.Equal(8, matches.Count);
        Assert.Equal("Pro", matches[0].Name);
    }
}
