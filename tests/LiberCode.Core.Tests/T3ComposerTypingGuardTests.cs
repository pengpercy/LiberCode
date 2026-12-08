using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerTypingGuardTests
{
    // T3 15a3ce8 apps/web/src/components/chat/composerTypingGuard.test.ts:12–31
    // "releases on %s and never re-holds the request", parameter: idle.
    [Fact]
    public void T3ReleasesOnIdlePreservesEmptyIdentityAndNeverHoldsTheOldRequestAgain()
    {
        var state = new ComposerTypingGuard();
        state.Focus();
        state.Type(1000);
        state.TrackRequests(["question"], 1200);
        Assert.Equal(["question"], state.Held);
        state.Idle();
        Assert.Empty(state.Held);
        var released = state.Held;
        state.Idle();
        Assert.Same(released, state.Held);
        state.Focus();
        state.Type(2000);
        state.TrackRequests([], 2100);
        state.TrackRequests(["question", "new-question"], 2200);
        Assert.Equal(["new-question"], state.Held);
    }

    [Theory]
    [InlineData(1499, true)]
    [InlineData(1500, false)]
    public void OnlyNewlySeenRequestsInsideTheStrictTypingWindowAreHeld(int elapsed, bool held)
    {
        var state = new ComposerTypingGuard();
        state.Focus();
        state.TrackRequests(["already-visible"], 900);
        state.Type(1000);
        state.TrackRequests(["already-visible", "new"], 1000 + elapsed);
        Assert.False(state.Held.Contains("already-visible"));
        Assert.Equal(held, state.Held.Contains("new"));
    }

    [Theory]
    [InlineData("blur", false)]
    [InlineData("send", true)]
    public void BlurOrSendReleasesWithoutReholdingAndOnlyBlurUnfocuses(string release, bool remainsFocused)
    {
        var state = new ComposerTypingGuard();
        state.Focus();
        state.Type(1000);
        state.TrackRequests(["seen"], 1100);
        Assert.Equal(["seen"], state.Held);
        if (release == "blur") state.Blur();
        else state.Send();
        state.Type(2000);
        state.TrackRequests(["seen", "new"], 2100);
        Assert.False(state.Held.Contains("seen"));
        Assert.Equal(remainsFocused, state.Held.Contains("new"));
    }

    [Fact]
    public void ChangingTheDraftScopeClearsTheOldClockAndRequestIdentity()
    {
        var state = new ComposerTypingGuard();
        state.Focus();
        state.Type(1000);
        state.TrackRequests(["scope-one"], 1100);
        state.ResetScope();
        state.TrackRequests(["other-scope-visible"], 1110);
        Assert.Empty(state.Held);
        state.Type(1200);
        state.TrackRequests(["scope-one", "other-scope-visible"], 1300);
        Assert.Equal(["scope-one"], state.Held);
    }
}
