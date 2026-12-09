using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AgentResultGraphemeTests
{
    [Fact]
    public void ShortEmojiStayWholeAndExactlyThreeFitBeforeTheNativeEllipsis()
    {
        // packages/shared/src/String.test.ts:6, translated to the actual hover's UTF-16 cap and native marker.
        const string thumbs = "👍👍👍";
        Assert.Equal(new NativeAgentResultPreview(thumbs, false), NativeAgentResultPreview.FromSummary(thumbs));
        var prefix = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - thumbs.Length - 1);
        var full = NativeAgentResultPreview.FromSummary(prefix + thumbs + "👍");
        Assert.Equal(prefix + thumbs + "…", full.DisplayText);
        Assert.True(full.IsOmitted);
    }

    [Fact]
    public void WhitespaceNextToTheOmissionMarkerIsNotDisplayed()
    {
        // packages/shared/src/String.test.ts:11: keep "hello", not "hello ", before the marker.
        var prefix = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - "hello ".Length);
        Assert.Equal(prefix + "hello…", NativeAgentResultPreview.FromSummary(prefix + "hello world").DisplayText);
        Assert.Equal("hello world", NativeAgentResultPreview.FromSummary("  hello\r\n   world   ").DisplayText);
    }

    [Fact]
    public void TrimmingCompoundWhitespaceDoesNotLeaveAPrependScalarBeforeTheMarker()
    {
        var prefix = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - 3);
        Assert.Equal(prefix + "…", NativeAgentResultPreview.FromSummary(prefix + "\u0600 " + "👍").DisplayText);
    }

    [Theory]
    [InlineData("e\u0301")]
    [InlineData("👍🏽")]
    [InlineData("👩🏽‍💻")]
    [InlineData("🇨🇳")]
    [InlineData("\u1100\u1161\u11A8")]
    [InlineData("1️⃣")]
    public void ReservingTheEllipsisOrClippingAtCapCannotSplitAVisibleGrapheme(string grapheme)
    {
        var exactlyFits = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - grapheme.Length);
        Assert.Equal(exactlyFits + grapheme, NativeAgentResultPreview.FromSummary(exactlyFits + grapheme).DisplayText);
        Assert.Equal(exactlyFits + "…", NativeAgentResultPreview.FromSummary(exactlyFits + grapheme + "tail").DisplayText);
        var tooLong = exactlyFits + "b";
        Assert.Equal(tooLong + "…", NativeAgentResultPreview.FromSummary(tooLong + grapheme + "tail").DisplayText);
    }
}
