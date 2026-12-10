using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerPreparedDraftOwnershipTests
{
    // Mirrors native immutable attachment object identity without a file, upload or provider.
    private sealed class AttachmentFixture(string name)
    {
        public string Name { get; } = name;
    }

    private sealed record DraftFixture(AttachmentFixture[] Attachments, string? PreparedCopy = null);

    [Fact]
    public void PreparationMetadataDoesNotCountAsAnEditButDraftContentDoes()
    {
        var image = new AttachmentFixture("a.png");
        var document = new AttachmentFixture("a.pdf");
        var original = new DraftFixture([image, document]);
        var snapshot = original.Attachments;
        var prepared = original with { Attachments = snapshot.ToArray(), PreparedCopy = "prepared-copy-id" };
        Assert.True(Unchanged(prepared.Attachments));
        Assert.False(Unchanged(snapshot, text: "after"));
        Assert.False(Unchanged([image]));
        Assert.False(Unchanged([new AttachmentFixture(image.Name), document]));
        Assert.False(Unchanged([document, image]));
        Assert.False(Unchanged(snapshot, reply: new("chat", "previous-turn", "Visible reply")));
        Assert.False(Unchanged(snapshot, context: "different-chat"));
        Assert.False(Unchanged(snapshot, visit: 2));

        bool Unchanged(AttachmentFixture[] current, string text = "before",
            TurnReplyReference? reply = null, string context = "chat", long visit = 1) =>
            ComposerDraftOwnership.IsUnchanged("chat", context, 1, visit, "before", text, null, reply, snapshot, current);
    }
}
