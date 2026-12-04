using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerQueueRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-queue-");
    private static readonly ModelSelection Model = new("codex", ProviderDriverKind.Codex, "test-model", "");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_folder.FullName, "queue.db"));

    [Fact]
    public void QueuingMovesDraftAtomicallyAndSurvivesRestartWithOriginalCeilings()
    {
        StoredComposerPrompt row;
        using (var engine = Open())
        {
            var thread = engine.CreateThread("sample", "Sample", "Test", Model);
            engine.WriteComposerDraft(thread.ThreadId, "exact saved draft");
            row = Prompt(thread, "submitted text", 1);
            Assert.True(engine.TryQueueComposerPrompt(row, promote: false));
            Assert.Null(engine.ReadComposerDraft(thread.ThreadId));
            engine.WriteComposerDraft(thread.ThreadId, "subsequent draft");
            Assert.False(engine.TryQueueComposerPrompt(row, promote: false));
            Assert.Equal("subsequent draft", engine.ReadComposerDraft(thread.ThreadId));
        }
        using var reopened = Open();
        Assert.Equal(row, Assert.Single(reopened.ReadComposerQueue()));
    }

    [Fact]
    public void ClaimedPromptSurvivesCrashForReviewAndSavedTurnClearsIt()
    {
        StoredComposerPrompt row;
        using (var engine = Open())
        {
            var thread = engine.CreateThread("sample", "Sample", "Test", Model);
            row = Prompt(thread, "review me", 1);
            Assert.True(engine.TryQueueComposerPrompt(row, promote: false));
            Assert.True(engine.TryClaimComposerPrompt(row.ThreadId, row.Id));
            Assert.False(engine.TryClaimComposerPrompt(row.ThreadId, row.Id));
        }
        using var reopened = Open();
        var recovered = Assert.Single(reopened.ReadComposerQueue());
        Assert.True(recovered.Claimed);
        Assert.False(reopened.TryClaimComposerPrompt(row.ThreadId, row.Id));
        reopened.AppendTurn(row.ThreadId, row.Text, "response", Model,
            execution: new(Model, null, null, ComposerQueueId: row.Id));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Equal("response", reopened.GetThread(row.ThreadId)!.Turns.Single().AssistantMarkdown);
    }

    [Fact]
    public void PromotionEditingAndCancellationPersistWithoutSwallowingTheDraft()
    {
        using var engine = Open();
        var thread = engine.CreateThread("sample", "Sample", "Test", Model);
        var first = Prompt(thread, "first", 1);
        var second = Prompt(thread, "second", 2);
        Assert.True(engine.TryQueueComposerPrompt(first, promote: false));
        Assert.True(engine.TryQueueComposerPrompt(second, promote: false));
        Assert.True(engine.SwapComposerPromptOrder(thread.ThreadId, second.Id, first.Id));
        var replacement = Prompt(thread, "park existing draft", 9);
        Assert.True(engine.MoveComposerPromptToDraft(second, replacement));
        using var reopened = Open();
        Assert.Equal(new[] { replacement.Text, first.Text }, reopened.ReadComposerQueue().Select(row => row.Text));
        Assert.Equal("second", reopened.ReadComposerDraft(thread.ThreadId));
        Assert.True(reopened.RemoveComposerPrompt(thread.ThreadId, first.Id));
        reopened.DeleteProject(thread.ProjectId);
        Assert.Empty(engine.ReadComposerQueue());
        Assert.False(engine.TryQueueComposerPrompt(first, promote: false));
    }

    [Theory]
    [InlineData("hello there", false)]
    [InlineData("/plan", true)]
    [InlineData("use $skill", true)]
    public void CommandsRequireReviewAfterRestart(string text, bool requiresReview) =>
        Assert.Equal(requiresReview, StoredComposerPrompt.RequiresCommandReview(text));

    [Fact]
    public async Task QueuedFileAndReplySurviveRestartAndMoveTogetherToTheDraft()
    {
        var bytes = Encoding.UTF8.GetBytes("original local file bytes");
        var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "../file.txt",
            "application/octet-stream", bytes.Length);
        StoredComposerPrompt row;
        using (var engine = Open())
        {
            var thread = engine.CreateThread("sample", "Sample", "Test", Model);
            var turn = engine.AppendTurn(thread.ThreadId, "question", "original response", Model);
            row = Prompt(thread, "with attachment", 1) with { ReplyTurnId = turn.TurnId, Attachments = [file] };
            using var source = new MemoryStream(bytes);
            await engine.QueuedFiles.SaveAsync(file, source, CancellationToken.None);
            Assert.True(engine.TryQueueComposerPrompt(row, promote: false));
        }

        using var reopened = Open();
        var recovered = Assert.Single(reopened.ReadComposerQueue());
        Assert.Equal(row.ReplyTurnId, recovered.ReplyTurnId);
        Assert.Equal(file, Assert.Single(recovered.Attachments!));
        Assert.EndsWith(file.Hash, reopened.QueuedFiles.PathFor(file), StringComparison.Ordinal);
        Assert.True(await reopened.QueuedFiles.VerifyAsync(file, CancellationToken.None));
        Assert.True(reopened.MoveComposerPromptToDraft(recovered, null));
        var draft = reopened.ReadFullComposerDraftState(row.ThreadId)!.Value;
        Assert.Equal(row.ReplyTurnId, draft.ReplyTurnId);
        Assert.Equal(file, Assert.Single(draft.Attachments));
        Assert.Contains(file.Hash, reopened.ReadReferencedComposerFiles());
        reopened.WriteComposerDraft(row.ThreadId, "");
        Assert.DoesNotContain(file.Hash, reopened.ReadReferencedComposerFiles());
        reopened.QueuedFiles.Sweep(reopened.ReadReferencedComposerFiles(), DateTimeOffset.UtcNow.AddSeconds(2));
        Assert.False(reopened.QueuedFiles.Exists(file));
    }

    [Fact]
    public async Task SameLengthCorruptionIsDetectedAndPathEscapeIsRejected()
    {
        var bytes = new byte[] { 2, 4, 6 };
        var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "test.bin",
            "application/octet-stream", bytes.Length);
        using var engine = Open();
        Assert.Throws<InvalidDataException>(() => engine.QueuedFiles.PathFor(file with { Hash = "../outside" }));
        using var source = new MemoryStream(bytes);
        await engine.QueuedFiles.SaveAsync(file, source, CancellationToken.None);
        await File.WriteAllBytesAsync(engine.QueuedFiles.PathFor(file), [5, 6, 7]);
        Assert.True(engine.QueuedFiles.Exists(file));
        Assert.False(await engine.QueuedFiles.VerifyAsync(file, CancellationToken.None));
    }

    [Fact]
    public void MixedReorderIsAtomicAndVerifiableAfterRestart()
    {
        using var engine = Open();
        var source = engine.CreateThread("other", "Other", "Sender", Model);
        var target = engine.CreateThread("sample", "Sample", "Target", Model);
        var mailbox = new ThreadMailbox(engine);
        var first = Prompt(target, "ordinary", 3);
        const string id = "delivery:item";
        mailbox.Accept(new(id, "message:item", source.ThreadId, source.Title, target.ThreadId, "inbound", Model,
            target.RuntimeMode, target.InteractionMode, false, "queued", ThreadStatus.Queued, 2));
        Assert.True(engine.TryQueueComposerPrompt(first, promote: false));
        Assert.True(engine.ReorderComposerQueue(target.ThreadId, [new(first.Id, null), new(null, id)]));
        Assert.False(engine.ReorderComposerQueue(target.ThreadId, [new(null, id), new(Guid.NewGuid(), null)]));

        using var reopened = Open();
        Assert.Equal(0, Assert.Single(reopened.ReadComposerQueue()).QueueOrder);
        Assert.Equal(1, Assert.Single(new ThreadMailbox(reopened).Queued()).QueueOrder);
    }

    private static StoredComposerPrompt Prompt(ThreadRecord thread, string text, long order) =>
        new(Guid.NewGuid(), thread.ThreadId, text, Model, RuntimeMode.ApprovalRequired, InteractionMode.Plan, order);

    public void Dispose() => _folder.Delete(recursive: true);
}
