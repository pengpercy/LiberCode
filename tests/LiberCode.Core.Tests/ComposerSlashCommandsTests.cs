using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerSlashCommandsTests
{
    [Fact]
    public void RankingPrefersAnExactCommandThenPrefixThenBoundaryThenDescription()
    {
        ComposerSlashCandidate[] rows =
        [
            new("help", "model", ComposerSlashCandidateKind.Local),
            new("x-model", "", ComposerSlashCandidateKind.Provider),
            new("model-list", "", ComposerSlashCandidateKind.Provider),
            new("model", "", ComposerSlashCandidateKind.Local)
        ];
        Assert.Equal(["model", "model-list", "x-model", "help"],
            ComposerSlashCommands.Rank(rows, row => row, "/MODEL", atPromptStart: true).Select(row => row.Name));
    }

    [Fact]
    public void MidPromptFiltersLeadingOnlyOperationsButKeepsSkillsAndLocalControls()
    {
        ComposerSlashCandidate[] rows =
        [
            new("model", "", ComposerSlashCandidateKind.Local),
            new("clear", "", ComposerSlashCandidateKind.Local, LeadingOnly: true),
            new("review", "", ComposerSlashCandidateKind.Provider),
            new("review-pr", "", ComposerSlashCandidateKind.Skill)
        ];
        Assert.Equal(["model", "review-pr"], ComposerSlashCommands.Rank(rows, row => row, "", false).Select(row => row.Name));
        Assert.Equal(rows, ComposerSlashCommands.Rank(rows, row => row, "", true));
        Assert.Equal("review-pr", Assert.Single(ComposerSlashCommands.Rank(rows, row => row, "/skill:rvw", false)).Name);
    }

    [Fact]
    public void UnicodeNormalizationAndFuzzyMatchingDoNotChangeTheInsertionName()
    {
        ComposerSlashCandidate[] rows = [new("cafe\u0301-🧪", "", ComposerSlashCandidateKind.Provider)];
        Assert.Equal(rows[0], Assert.Single(ComposerSlashCommands.Rank(rows, row => row, "CAFÉ", true)));
        Assert.Equal(rows[0], Assert.Single(ComposerSlashCommands.Rank(rows, row => row, "cf🧪", true)));
    }

    [Fact]
    public void ALeadingCommandAndItsArgumentSuffixAreParsedWithoutRewritingUserText()
    {
        const string source = "/review\r\n  src/A.cs\r\nnext\t ";
        Assert.Same(source, ComposerSlashCommands.TextForSubmission(source));
        Assert.True(ComposerSlashCommands.TryParseLeading(source, out var command));
        Assert.Equal("review", command.Name);
        Assert.Equal("\r\n  src/A.cs\r\nnext\t ", command.RawSuffix);
        Assert.Equal("  src/A.cs\r\nnext\t ", command.Arguments);
        Assert.Equal("ordinary text", ComposerSlashCommands.TextForSubmission(" ordinary text  "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData(" /review extra")]
    [InlineData("text /review")]
    [InlineData("//example")]
    [InlineData("/tmp/file.txt")]
    [InlineData("/foo\\bar")]
    public void PathsAndNonLeadingTokensAreNotProviderCommands(string text) =>
        Assert.False(ComposerSlashCommands.TryParseLeading(ComposerSlashCommands.TextForSubmission(text), out _));

    [Theory]
    [InlineData("/Users/percy", 3)]
    [InlineData("/src\\file.txt", 3)]
    public void APathDoesNotOpenSuggestionsEvenWhenTheCaretPrecedesTheSeparator(string text, int caret) =>
        Assert.True(ComposerSlashCommands.IsPathWord(text, 0, caret));

    [Fact]
    public void LocalCommandNamesDoNotBecomeProviderAliases()
    {
        Assert.All(new[] { "model", "feedback", "usage-limits", "CLEAR", "compact", "side", "btw", "skill:test" },
            name => Assert.True(ComposerSlashCommands.IsReservedProviderCommand(name)));
        Assert.False(ComposerSlashCommands.IsReservedProviderCommand("plan"));
        Assert.False(ComposerSlashCommands.IsReservedProviderCommand("check"));
    }
}
