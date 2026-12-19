using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerMarkdownListPreferenceTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("invalid", true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void PreferenceDefaultsOnAndPreservesExplicitOff(string? stored, bool expected)
    {
        const string key = "client.composer.continueMarkdownLists";
        var prefs = ComposerPreferences.Read(candidate => candidate == key ? stored : null);
        Assert.Equal(expected, prefs.ContinueMarkdownLists);
        Assert.Equal(expected ? "true" : "false", Assert.Single(prefs.StorageEntries().Where(pair => pair.Key == key)).Value);
    }

    [Fact]
    public void OrderedContinuationCanExcludeTasksWithoutChangingExistingDefaults()
    {
        const string ordered = "1. item";
        const string task = "1. [x] task";
        Assert.NotNull(MarkdownOrderedListIndent.ContinueAtCaret(ordered, ordered.Length, "\n", continueTasks: false));
        Assert.NotNull(MarkdownOrderedListIndent.ContinueAtCaret(task, task.Length, "\n"));
        Assert.Null(MarkdownOrderedListIndent.ContinueAtCaret(task, task.Length, "\n", continueTasks: false));
    }
}
