using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerDraftDeferredWriteTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-deferred-drafts-");

    [Fact]
    public void ExactBodyReplacementPreservesReplyAndRawAttachmentAndRejectsPeer()
    {
        using var first = Open();
        using var peer = Open();
        var owner = CreateThread(first);
        var turn = first.AppendTurn(owner, "previous", "answer", first.GetThread(owner)!.Selection);
        var file = new ComposerQueueAttachment(new string('A', 64), "first.txt", "text/plain", 10);
        first.WriteComposerDraft(owner, "original", turn.TurnId, [file]);
        var before = first.ReadComposerDraftWriteGuard(owner);
        Assert.NotNull(before.AttachmentsJson);
        Assert.True(first.TryReplaceComposerDraftBody(owner, before, "replacement"));
        var won = peer.ReadComposerDraftWriteGuard(owner);
        Assert.Equal(before with { Body = "replacement" }, won);
        var state = peer.ReadFullComposerDraftState(owner)!.Value;
        Assert.Equal(turn.TurnId, state.ReplyTurnId);
        Assert.Equal(file, Assert.Single(state.Attachments));

        var late = new ComposerQueueAttachment(new string('B', 64), "peer.txt", "text/plain", 11);
        Assert.True(peer.TryAppendComposerDraftAttachment(owner, late));
        var peerWon = peer.ReadComposerDraftWriteGuard(owner);
        Assert.Equal("replacement", peerWon.Body);
        Assert.NotEqual(won.AttachmentsJson, peerWon.AttachmentsJson);
        Assert.False(first.TryReplaceComposerDraftBody(owner, won, "stale overwrite"));
        Assert.Equal(peerWon, first.ReadComposerDraftWriteGuard(owner));
        Assert.Empty(first.ReadComposerQueue());
    }

    [Fact]
    public void DeferredTextSaveCannotDiscardAnAttachmentAddedAfterEditBegan()
    {
        using var first = Open();
        using var another = Open();
        var owner = CreateThread(first);
        var source = first.AppendTurn(owner, "previous", "answer", first.GetThread(owner)!.Selection);
        first.WriteComposerDraft(owner, "original input", source.TurnId);
        var baseline = first.ReadComposerDraftWriteGuard(owner);

        var file = new ComposerQueueAttachment(new string('A', 64), "late.txt", "text/plain", 10);
        Assert.True(another.TryAppendComposerDraftAttachment(owner, file));
        Assert.False(first.TryRetryComposerDraftWrite(owner, baseline, "buffered local edit", source.TurnId));

        var saved = first.ReadFullComposerDraftState(owner)!.Value;
        Assert.Equal("original input", saved.Body);
        Assert.Equal(source.TurnId, saved.ReplyTurnId);
        Assert.Equal(file, Assert.Single(saved.Attachments));
        Assert.Empty(first.ReadComposerQueue());
    }

    [Fact]
    public void AStaleClearCannotDeleteAnExplicitlyRestoredStash()
    {
        using var first = Open();
        using var another = Open();
        var owner = CreateThread(first);
        first.WriteComposerDraft(owner, "keep this");
        Assert.True(first.TryStashComposerDraft(owner, "keep this"));
        var oldEmptyBaseline = first.ReadComposerDraftWriteGuard(owner);

        Assert.Equal("keep this", another.TryRestoreStashedComposerDraft(owner));
        Assert.False(first.TryRetryComposerDraftWrite(owner, oldEmptyBaseline, ""));
        Assert.Equal("keep this", first.ReadComposerDraft(owner));
        Assert.Empty(first.ListThreadComposerStash(owner));
        Assert.Empty(first.ReadComposerQueue());
    }

    private SqliteOrchestrationEngine Open() => new(Path.Combine(_directory.FullName, "workspace.db"));

    private static string CreateThread(SqliteOrchestrationEngine store) =>
        store.CreateThread("workspace", "Workspace", "Conversation",
            new("test", ProviderDriverKind.Codex, "model", ""), RuntimeMode.ApprovalRequired).ThreadId;

    public void Dispose() => _directory.Delete(recursive: true);
}
