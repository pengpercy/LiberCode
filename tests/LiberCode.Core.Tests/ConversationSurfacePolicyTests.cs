using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ConversationSurfacePolicyTests
{
    [Fact]
    public void ImportedSnapshotDoesNotHaveTheSameRightsAsMainConversation()
    {
        Assert.False(ConversationSurfacePolicy.CanWriteMain(importedPreview: true));
        Assert.True(ConversationSurfacePolicy.CanWriteMain(importedPreview: false));
    }

    [Theory]
    [InlineData(true, false, "main", "side", true, true, false)]
    [InlineData(false, true, "main", "side", true, true, false)]
    [InlineData(false, false, "main", "main", true, true, false)]
    [InlineData(false, false, "main", "side", true, false, false)]
    [InlineData(false, false, "main", "side", false, true, false)]
    [InlineData(false, false, "main", null, true, true, false)]
    [InlineData(false, false, "main", "side", true, true, true)]
    public void SideReplyRequiresDistinctResolvableLocalConversations(bool preview, bool nativeChild,
        string? active, string? side, bool activeAvailable, bool sideAvailable, bool expected)
    {
        Assert.Equal(expected, ConversationSurfacePolicy.CanReplyInSidePane(preview, nativeChild, active, side,
            activeAvailable, sideAvailable));
    }

    [Theory]
    [InlineData(true, false, true, "latest", "latest", false)]
    [InlineData(false, true, true, "latest", "latest", false)]
    [InlineData(false, false, false, "latest", "latest", false)]
    [InlineData(false, false, true, "latest", "older", false)]
    [InlineData(false, false, true, null, null, false)]
    [InlineData(false, false, true, "latest", "latest", true)]
    public void LiveSideStateComesOnlyFromThatConversationsLatestOwnedTurn(bool preview, bool nativeChild,
        bool hasRun, string? latest, string? live, bool expected)
    {
        Assert.Equal(expected, ConversationSurfacePolicy.CanUseLiveSideTurn(preview, nativeChild, hasRun, latest, live));
    }
}
