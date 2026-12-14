using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerPngAnnotationTests
{
    [Fact]
    public async Task ExactPngSlotReplacementPreservesOtherFieldsAndRejectsPeerAndArchivedThread()
    {
        var scratch = Directory.CreateTempSubdirectory("libercode-ink-storage-");
        try
        {
            var path = Path.Combine(scratch.FullName, "draft.db");
            using var store = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var thread = store.CreateThread("fixture", "Fixture", "Draft", selection);
            var replyKey = store.AppendTurn(thread.ThreadId, "earlier", "response", selection).TurnId;
            var original = await Save("shot.png", [1, 2, 3]);
            var annotated = await Save("shot.png", [3, 2, 1]);
            var unrelated = await Save("other.png", [4, 5, 6]);
            store.WriteComposerDraft(thread.ThreadId, "my body", replyKey, [unrelated, original]);
            var exact = store.ReadComposerDraftWriteGuard(thread.ThreadId);
            Assert.False(store.TryReplaceComposerPngAttachment(thread.ThreadId, exact, 0, original, annotated));
            Assert.True(store.TryReplaceComposerPngAttachment(thread.ThreadId, exact, 1, original, annotated));
            var current = peer.ReadFullComposerDraftState(thread.ThreadId)!.Value;
            Assert.Equal("my body", current.Body);
            Assert.Equal(replyKey, current.ReplyTurnId);
            Assert.Equal([unrelated, annotated], current.Attachments);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(store.QueuedFiles.PathFor(original)));
            Assert.False(store.TryReplaceComposerPngAttachment(thread.ThreadId, exact, 1, original, annotated));

            var newer = store.ReadComposerDraftWriteGuard(thread.ThreadId);
            peer.WriteComposerDraft(thread.ThreadId, "peer", replyKey, current.Attachments);
            Assert.False(store.TryReplaceComposerPngAttachment(thread.ThreadId, newer, 1, annotated, original));
            Assert.Equal("peer", peer.ReadComposerDraft(thread.ThreadId));

            peer.WriteThreadUiStates([new(thread.ThreadId, new(false, false, true, null, false, null, null, null))]);
            Assert.False(store.TryReplaceComposerPngAttachment(thread.ThreadId,
                store.ReadComposerDraftWriteGuard(thread.ThreadId), 1, annotated, original));

            async Task<ComposerQueueAttachment> Save(string name, byte[] bytes)
            {
                var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), name, "image/png", bytes.Length);
                using var payload = new MemoryStream(bytes, writable: false);
                await store.QueuedFiles.SaveAsync(descriptor, payload, default);
                return descriptor;
            }
        }
        finally { scratch.Delete(recursive: true); }
    }
}
