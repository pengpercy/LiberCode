using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PreviewAddressSessionTests
{
    [Fact]
    public void RejectedInputStaysEditableUntilExplicitlyRestored()
    {
        var state = new PreviewAddressSession();
        state.BeginScope("", allowRestore: true);
        state.Edit("localhost:5173/path");
        state.Validate();
        const string displayed = "http://localhost:5173/path";
        Assert.Equal(displayed, state.DisplayedAddress);
        Assert.Null(state.Recovery);

        state.Edit("https://username:secret@example.invalid");
        Assert.True(state.IsDirty);
        state.Validate();
        Assert.Equal(PreviewAddressError.Credentials, state.Error);
        Assert.Equal(displayed, state.DisplayedAddress);
        Assert.StartsWith("https://username:", state.Input);
        var restore = Assert.IsType<PreviewAddressSession.RestoreRequest>(state.Recovery);

        Assert.True(state.TryRestore(restore));
        Assert.Equal(displayed, state.Input);
        Assert.Equal(displayed, state.DisplayedAddress);
        Assert.Equal(PreviewAddressError.None, state.Error);
        Assert.False(state.IsDirty);
        Assert.Null(state.Recovery);
        Assert.False(state.TryRestore(restore));
    }

    [Fact]
    public void NewEditAndReturningToSameCheckoutCannotReuseOldRecovery()
    {
        var state = new PreviewAddressSession();
        state.BeginScope("http://localhost:5173/previous", allowRestore: true);
        state.Edit("http://");
        state.Validate();
        var old = state.Recovery;
        Assert.NotNull(old);
        state.Edit("");
        Assert.False(state.TryRestore(old));
        Assert.Equal(PreviewAddressError.Empty, state.Error);
        var fromOriginalAttempt = state.Recovery;
        Assert.NotNull(fromOriginalAttempt);
        Assert.NotSame(old, fromOriginalAttempt);

        state.BeginScope("", allowRestore: true);
        Assert.Null(state.Recovery);
        Assert.Empty(state.DisplayedAddress);
        Assert.False(state.TryRestore(fromOriginalAttempt));

        state.BeginScope("http://localhost:5173/previous", allowRestore: true);
        state.Edit("");
        Assert.False(state.TryRestore(fromOriginalAttempt));
        Assert.True(state.TryRestore(state.Recovery));
        Assert.Equal("http://localhost:5173/previous", state.Input);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstFailureOrDisabledScopeNeverCreatesAnOffer(bool allowRestore)
    {
        var state = new PreviewAddressSession();
        state.BeginScope("", allowRestore);
        state.Edit("//ambiguous");
        state.Validate();
        Assert.Null(state.Recovery);
        Assert.False(state.TryRestore(null));

        state.Edit("https://example.invalid/work");
        state.Validate();
        state.Edit("");
        Assert.Equal(allowRestore, state.Recovery is not null);
    }
}
