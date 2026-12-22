using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class QueuedAttachmentRemovalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-queue-attachment-removal-");
    private string Database => Path.Combine(_root.FullName, "queue.db");
    private static readonly ModelSelection Model = new("codex", ProviderDriverKind.Codex, "test-model", "");

    [Fact]
    public async Task ExactRemovalRetainsSnapshotOrderAndRefusesAnEditorWithAnOlderAttachmentSet()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var original = await Queue(store, "queued", 3);
        using var peer = new SqliteOrchestrationEngine(Database);
        var snapshot = original.Attachments!;
        Assert.True(store.TryEditComposerPrompt(original, original.Text, null, [1]));
        Assert.False(peer.TryEditComposerPrompt(original, "stale", null, [0]));
        using var reopened = new SqliteOrchestrationEngine(Database);
        var updated = Assert.Single(reopened.ReadComposerQueue());
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(original.Text, updated.Text);
        Assert.Equal(new[] { snapshot[0], snapshot[2] }, updated.Attachments);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(reopened.QueuedFiles.PathFor(snapshot[0])));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(reopened.QueuedFiles.PathFor(snapshot[1])));
        Assert.DoesNotContain(snapshot[1].Hash, reopened.ReadReferencedComposerFiles());
    }

    [Fact]
    public async Task InvalidSlotsEmptyContentAndClaimedRowsCannotRewriteTheQueue()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var original = await Queue(store, "", 2);
        Assert.False(store.TryEditComposerPrompt(original, "", null, [0, 1]));
        Assert.False(store.TryEditComposerPrompt(original, "edit", null, [0, 0]));
        Assert.False(store.TryEditComposerPrompt(original, "edit", null, [1, 0]));
        Assert.False(store.TryEditComposerPrompt(original, "edit", null, [-1]));
        Assert.False(store.TryEditComposerPrompt(original, "edit", null, [2]));
        Assert.Equal(ComposerQueueClaim.Claimed, store.ClaimComposerPromptAndApplyStagedModel(original, out _));
        Assert.False(store.TryEditComposerPrompt(original, "edit", null, [1]));
        Assert.Equal(original.Attachments, Assert.Single(store.ReadComposerQueue()).Attachments);
    }

    [Fact]
    public async Task MoveToStashKeepsOnlyRetainedSlotsAndDoesNotWriteTheDraft()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var original = await Queue(store, "queued", 3);
        var files = original.Attachments!;
        store.WriteComposerDraft(original.ThreadId, "main draft");
        Assert.True(store.TryMoveEditedComposerPromptToStash(original, "edited", [1]));
        using var fresh = new SqliteOrchestrationEngine(Database);
        Assert.Empty(fresh.ReadComposerQueue());
        Assert.Equal("edited", Assert.Single(fresh.ListThreadComposerStash(original.ThreadId)).Preview);
        Assert.Equal("main draft", fresh.ReadComposerDraft(original.ThreadId));
        Assert.Null(fresh.TryRestoreFullStashedComposerDraft(original.ThreadId));
        Assert.DoesNotContain(files[1].Hash, fresh.ReadReferencedComposerFiles());
        Assert.Contains(files[0].Hash, fresh.ReadReferencedComposerFiles());
        Assert.Contains(files[2].Hash, fresh.ReadReferencedComposerFiles());
        fresh.WriteComposerDraft(original.ThreadId, "");
        var restored = Assert.IsType<StashedComposerDraft>(fresh.TryRestoreFullStashedComposerDraft(original.ThreadId));
        Assert.Equal("edited", restored.Body);
        Assert.Equal(new[] { files[0], files[2] }, restored.Attachments);
    }

    [Fact]
    public async Task StashRefusesInvalidSlotsOrAnEditorWithAnOldExactQueueRow()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var original = await Queue(store, "queued", 2);
        store.WriteComposerDraft(original.ThreadId, "keep draft");
        Assert.False(store.TryMoveEditedComposerPromptToStash(original, "", [0, 1]));
        Assert.False(store.TryMoveEditedComposerPromptToStash(original, "edit", [1, 1]));
        Assert.False(store.TryMoveEditedComposerPromptToStash(original, "edit", [2]));
        using var peer = new SqliteOrchestrationEngine(Database);
        Assert.True(peer.TryEditComposerPrompt(original, "new peer text", null));
        Assert.False(store.TryMoveEditedComposerPromptToStash(original, "old editor text", [1]));
        var current = Assert.Single(store.ReadComposerQueue());
        Assert.Equal("new peer text", current.Text);
        Assert.Equal(original.Attachments, current.Attachments);
        Assert.Empty(store.ListThreadComposerStash(original.ThreadId));
        Assert.Equal("keep draft", store.ReadComposerDraft(original.ThreadId));
    }

    private static async Task<StoredComposerPrompt> Queue(SqliteOrchestrationEngine store, string text, int fileCount)
    {
        var thread = store.CreateThread("fixture-project", "Fixture", "Queue attachment", Model);
        var descriptors = new List<ComposerQueueAttachment>();
        for (var i = 1; i <= fileCount; i++)
        {
            byte[] bytes = [(byte)i];
            var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
                "file-" + i + ".txt", "text/plain", bytes.Length);
            using var source = new MemoryStream(bytes);
            await store.QueuedFiles.SaveAsync(descriptor, source, CancellationToken.None);
            descriptors.Add(descriptor);
        }
        var row = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, text, Model,
            null, null, 1, Attachments: descriptors.ToArray());
        Assert.True(store.TryQueueComposerPrompt(row, promote: false));
        return row;
    }

    public void Dispose() => _root.Delete(recursive: true);
}
