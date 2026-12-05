using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerSubmissionValidatorTests
{
    [Fact]
    public void ProviderLengthMatchesJavaScriptTrimAndUtf16AtTheBoundary()
    {
        var content = string.Concat(Enumerable.Repeat("🧪", 60_000));
        var atLimit = ComposerSubmissionValidator.ValidateProviderTurn("\ufeff\t" + content + "\u3000\r\n");
        Assert.Equal(120_000, atLimit.InputLength);
        Assert.True(atLimit.CanDispatch);
        Assert.True(atLimit.StartsProviderTurn);

        var over = ComposerSubmissionValidator.ValidateProviderTurn(content + "\u0085");
        Assert.Equal(120_001, over.InputLength);
        Assert.Equal(1, over.ExcessCharacters);
        Assert.Equal(ComposerSubmissionFailure.TextTooLong, over.Failure);
        Assert.False(over.StartsProviderTurn);
    }

    [Theory]
    [InlineData(" prompt  ", "line one\nline two  ")]
    [InlineData("  ", "")]
    [InlineData(" line\r\nline ", " a\r\n \n")]
    [InlineData("", " \n\n\t")]
    public void ReferenceLengthMatchesTheRenderedWireText(string prompt, string excerpt)
    {
        var reply = new TurnReplyReference("thread", "response", excerpt);
        var result = ComposerSubmissionValidator.ValidateProviderTurn("discarded source", reply, prompt);
        Assert.Equal(ComposerSubmissionValidator.AppendReplyReference(prompt, reply).Trim().Length, result.InputLength);
        Assert.True(result.StartsProviderTurn);
    }

    [Fact]
    public void ReferenceExpansionCanPushAnOtherwiseValidProviderTurnOverTheLimit()
    {
        var prompt = new string('x', ComposerSubmissionValidator.ProviderTurnLimit - 5);
        var reply = new TurnReplyReference("thread", "response", "context");
        var validation = ComposerSubmissionValidator.ValidateProviderTurn(prompt, reply);
        Assert.False(validation.CanDispatch);
        Assert.True(validation.ExcessCharacters > 0);
        Assert.Equal(ComposerSubmissionFailure.TextTooLong, validation.Failure);
        Assert.True(ComposerSubmissionValidator.ValidateProviderTurn(prompt).CanDispatch);
    }

    [Fact]
    public void QuestionRequiresCurrentOwnershipButDoesNotUseProviderTurnLengthLimit()
    {
        var text = new string('x', ComposerSubmissionValidator.ProviderTurnLimit + 1);
        var decision = ComposerSubmissionValidator.ValidateQuestion(ownsOpenRequest: true, answer: text);
        Assert.True(decision.CanDispatch);
        Assert.False(decision.StartsProviderTurn);
        Assert.Equal(0, decision.ExcessCharacters);
        Assert.Equal(ComposerSubmissionTarget.PendingQuestion, decision.Target);

        Assert.Equal(ComposerSubmissionFailure.StaleQuestion,
            ComposerSubmissionValidator.ValidateQuestion(ownsOpenRequest: false, answer: text).Failure);
        Assert.Equal(ComposerSubmissionFailure.EmptyAnswer,
            ComposerSubmissionValidator.ValidateQuestion(ownsOpenRequest: true, answer: " \t").Failure);
    }
}
