using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerSearchRankingTests
{
    [Fact]
    public void BoundaryMatchOutranksGenericContains()
    {
        // T3 packages/shared/src/searchRanking.test.ts:10: exact values and score options.
        var boundary = ComposerSlashCommands.ScoreText("gh-fix-ci", "fix", 0, 10, 20, 30, null, "-");
        var contains = ComposerSlashCommands.ScoreText("highfixci", "fix", 0, 10, 20, 30, null, "-");
        Assert.NotNull(boundary);
        Assert.NotNull(contains);
        Assert.True(boundary < contains);
    }

    [Fact]
    public void TightSubsequenceOutranksLooseSubsequenceAndHandlesSupplementaryScalars()
    {
        // T3 packages/shared/src/searchRanking.test.ts:37.
        var compact = ComposerSlashCommands.ScoreSubsequence("ghfixci", "gfc");
        var spread = ComposerSlashCommands.ScoreSubsequence("github-fix-ci", "gfc");
        Assert.Equal(16, compact);
        Assert.Equal(46, spread);
        Assert.True(compact < spread);
        Assert.Equal(5, ComposerSlashCommands.ScoreSubsequence("a😀bc", "a😀c"));
        Assert.Null(ComposerSlashCommands.ScoreSubsequence("a😀bc", "a🧪c"));
        Assert.Equal(0, ComposerSlashCommands.ScoreSubsequence("anything", ""));
    }

    [Fact]
    public void BoundedInsertionKeepsOnlyBestCandidatesAndStableIdenticalTies()
    {
        // T3 packages/shared/src/searchRanking.test.ts:48. Additional duplicate stability check for the native comparer.
        const ComposerSlashCandidateKind kind = ComposerSlashCandidateKind.Provider;
        var ranked = new List<ComposerSlashCommands.RankedCandidate<string>> { new("b", 20, kind, "b"), new("d", 40, kind, "d") };
        ComposerSlashCommands.InsertRankedCandidate(ranked, new("a", 10, kind, "a"), 2);
        ComposerSlashCommands.InsertRankedCandidate(ranked, new("c", 30, kind, "c"), 2);
        Assert.Equal(["a", "b"], ranked.Select(entry => entry.Item));
        ComposerSlashCommands.InsertRankedCandidate(ranked, new("a-extra", 10, kind, "a"), 2);
        ComposerSlashCommands.InsertRankedCandidate(ranked, new("a-later", 10, kind, "a"), 2);
        Assert.Equal(["a", "a-extra"], ranked.Select(entry => entry.Item));
    }

    [Fact]
    public void BoundedNativeRankingKeepsKindPriorityAndDoesNotBroadenMidPromptScope()
    {
        ComposerSlashCandidate[] candidates =
        [
            new("find", "first", ComposerSlashCandidateKind.Provider),
            new("find", "second", ComposerSlashCandidateKind.Local),
            new("find", "third", ComposerSlashCandidateKind.Skill),
            new("find", "hidden", ComposerSlashCandidateKind.Local, LeadingOnly: true)
        ];
        Assert.Equal(["second", "third"], ComposerSlashCommands.Rank(candidates, row => row,
            "find", atPromptStart: false, limit: 2).Select(row => row.Description));
        Assert.Equal(["second", "hidden", "first"], ComposerSlashCommands.Rank(candidates, row => row,
            "find", atPromptStart: true, limit: 3).Select(row => row.Description));
    }
}
