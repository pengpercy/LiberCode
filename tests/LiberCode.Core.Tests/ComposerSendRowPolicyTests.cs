using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerSendRowPolicyTests
{
    [Theory]
    [InlineData("", 0, false)]
    [InlineData(" \r\n\t", 0, false)]
    [InlineData(null, 0, false)]
    [InlineData(" \r\n\t", 1, true)]
    [InlineData("ready", 0, true)]
    [InlineData("/command", 0, true)]
    public void SendabilityUsesDraftTextOrAttachmentRatherThanReplyMetadata(string? text, int attachments, bool expected)
    {
        Assert.Equal(expected, ComposerSendRowPolicy.HasContent(text, attachments));
        Assert.Equal(expected, ComposerSendRowPolicy.CanSubmit(text, attachments, true, false, false, true));
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, false)]
    public void OwnedNonSendRoutesCannotBeEnabledByContent(bool writable, bool question, bool stopping, bool routeEnabled) =>
        Assert.False(ComposerSendRowPolicy.CanSubmit("preserve draft", 1, writable, question, stopping, routeEnabled));
}
