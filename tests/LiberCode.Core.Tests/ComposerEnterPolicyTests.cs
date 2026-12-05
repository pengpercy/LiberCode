using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerEnterPolicyTests
{
    [Theory]
    [InlineData(true, true, true, true, true, true, ComposerEnterAction.NativeEditor)]
    [InlineData(true, false, true, false, false, true, ComposerEnterAction.NativeEditor)]
    [InlineData(true, true, true, false, false, true, ComposerEnterAction.NativeEditor)]
    [InlineData(false, true, true, true, true, true, ComposerEnterAction.AcceptSuggestion)]
    [InlineData(false, true, false, true, true, true, ComposerEnterAction.AcceptSuggestion)]
    [InlineData(false, true, true, true, false, true, ComposerEnterAction.Suppress)]
    [InlineData(false, true, false, true, false, true, ComposerEnterAction.NativeEditor)]
    [InlineData(false, true, true, false, false, true, ComposerEnterAction.Send)]
    [InlineData(false, false, true, true, true, true, ComposerEnterAction.Send)]
    [InlineData(false, false, false, false, false, true, ComposerEnterAction.NativeEditor)]
    [InlineData(false, true, true, false, false, false, ComposerEnterAction.NativeEditor)]
    public void ResolvesImeThenCompletionThenConfiguredSend(bool imeOwnsKey, bool plainEnter, bool matchesSendShortcut,
        bool completionOpen, bool hasSuggestion, bool hasContent, ComposerEnterAction expected)
    {
        Assert.Equal(expected, ComposerEnterPolicy.Decide(imeOwnsKey, plainEnter, matchesSendShortcut, completionOpen, hasSuggestion, hasContent));
    }
}
