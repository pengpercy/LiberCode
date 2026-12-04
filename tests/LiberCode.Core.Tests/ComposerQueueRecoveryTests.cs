using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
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

    [Theory]
    [InlineData("recover-first")]
    [InlineData("cancel-first")]
    [InlineData("contend")]
    public async Task ReopenedRecoveryAndCancellationDoNotSplitAttachmentOwnership(string order)
    {
        StoredComposerPrompt uncertain;
        StoredComposerPrompt independent;
        ComposerQueueAttachment shared;
        ComposerQueueAttachment unique;
        using (var writer = Open())
        {
            var first = writer.CreateThread("sample", "Sample", "Uncertain", Model);
            var second = writer.CreateThread("sample", "Sample", "Independent", Model);
            var reply = writer.AppendTurn(first.ThreadId, "original question", "original response", Model);
            shared = await SaveFixtureFile(writer, "shared", "owned by two prompts"u8.ToArray());
            unique = await SaveFixtureFile(writer, "unique", "only on the uncertain prompt"u8.ToArray());
            uncertain = Prompt(first, "awaiting manual review", 1) with
            {
                ReplyTurnId = reply.TurnId, Attachments = [shared, unique]
            };
            independent = Prompt(second, "not being changed", 2) with { Attachments = [shared] };
            Assert.True(writer.TryQueueComposerPrompt(uncertain, promote: false));
            Assert.True(writer.TryQueueComposerPrompt(independent, promote: false));
            Assert.True(writer.TryClaimComposerPrompt(uncertain.ThreadId, uncertain.Id));
        }

        using var recovery = Open();
        using var cancellation = Open();
        var focused = Assert.Single(recovery.ReadComposerQueue(), row => row.Id == uncertain.Id);
        var cancelSnapshot = Assert.Single(cancellation.ReadComposerQueue(), row => row.Id == uncertain.Id);
        Assert.True(focused.Claimed);
        Assert.True(cancelSnapshot.Claimed);
        Assert.False(recovery.TryClaimComposerPrompt(focused.ThreadId, focused.Id));
        bool Recover() => recovery.MoveComposerPromptToDraft(focused, replacement: null);
        bool Cancel() => cancellation.RemoveComposerPrompt(cancelSnapshot.ThreadId, cancelSnapshot.Id);
        bool recovered;
        bool cancelled;
        if (order == "recover-first")
        {
            recovered = Recover();
            cancelled = Cancel();
            Assert.True(recovered);
        }
        else if (order == "cancel-first")
        {
            cancelled = Cancel();
            recovered = Recover();
            Assert.True(cancelled);
        }
        else
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recoverTask = Task.Run(async () => { await start.Task; return Recover(); });
            var cancelTask = Task.Run(async () => { await start.Task; return Cancel(); });
            start.SetResult();
            await Task.WhenAll(recoverTask, cancelTask);
            recovered = await recoverTask;
            cancelled = await cancelTask;
        }
        Assert.NotEqual(recovered, cancelled);

        using var observer = Open();
        var remaining = Assert.Single(observer.ReadComposerQueue());
        Assert.Equal(independent.Id, remaining.Id);
        Assert.Equal(shared, Assert.Single(remaining.Attachments!));
        var draft = observer.ReadFullComposerDraftState(uncertain.ThreadId);
        if (recovered)
        {
            Assert.NotNull(draft);
            Assert.Equal(uncertain.Text, draft.Value.Body);
            Assert.Equal(uncertain.ReplyTurnId, draft.Value.ReplyTurnId);
            Assert.Equal(new[] { shared, unique }, draft.Value.Attachments.ToArray());
        }
        else Assert.Null(draft);
        Assert.Single(observer.GetThread(uncertain.ThreadId)!.Turns); // only the original reply, nothing dispatched
        Assert.Empty(observer.GetThread(independent.ThreadId)!.Turns);
        Assert.False(Recover());
        Assert.False(Cancel());

        var references = observer.ReadReferencedComposerFiles();
        Assert.True(references.SetEquals(recovered ? [shared.Hash, unique.Hash] : [shared.Hash]));
        observer.QueuedFiles.Sweep(references, DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.True(await observer.QueuedFiles.VerifyAsync(shared, CancellationToken.None));
        Assert.Equal(recovered, observer.QueuedFiles.Exists(unique));
        if (recovered)
            Assert.True(await observer.QueuedFiles.VerifyAsync(unique, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoReopenedCancellersDeleteOneQueueRowAndPreserveEveryOtherAttachmentOwner(bool claimed)
    {
        var databasePath = Path.Combine(_folder.FullName, "queue.db");
        const string projectId = "fixture";
        StoredComposerPrompt target, sibling;
        ComposerQueueAttachment queueOwned, conversationOwned, projectOwned, soleOwned;
        string projectDraftRevision;
        using (var store = Open())
        {
            var first = store.CreateThread(projectId, "Fixture", "Cancel this queue row", Model);
            var second = store.CreateThread(projectId, "Fixture", "Independent queue", Model);
            queueOwned = await SaveFixtureFile(store, "queue", "also owned by another queue"u8.ToArray());
            conversationOwned = await SaveFixtureFile(store, "conversation", "also owned by conversation draft"u8.ToArray());
            projectOwned = await SaveFixtureFile(store, "project", "also owned by project draft"u8.ToArray());
            soleOwned = await SaveFixtureFile(store, "sole", "no other owner"u8.ToArray());
            target = Prompt(first, "cancel requested", 1) with { Attachments = [queueOwned, conversationOwned, projectOwned, soleOwned] };
            sibling = Prompt(second, "do not cancel", 2) with { Attachments = [queueOwned] };
            Assert.True(store.TryQueueComposerPrompt(target, promote: false));
            Assert.True(store.TryQueueComposerPrompt(sibling, promote: false));
            if (claimed) Assert.True(store.TryClaimComposerPrompt(target.ThreadId, target.Id));
            store.WriteComposerDraft(first.ThreadId, "newer same-thread draft", attachments: [conversationOwned]);
            projectDraftRevision = Assert.IsType<string>(store.WriteProjectComposerDraft(projectId, "independent project draft",
                previousRevision: null, attachments: [projectOwned]));
        }

        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        audit.Open();
        using var command = audit.CreateCommand();
        command.CommandText = """
            CREATE TABLE fixture_cancel_deletes (prompt_id TEXT NOT NULL);
            CREATE TRIGGER audit_queue_delete AFTER DELETE ON composer_queue BEGIN
                INSERT INTO fixture_cancel_deletes (prompt_id) VALUES (OLD.prompt_id);
            END;
            """;
        command.ExecuteNonQuery();

        using var firstCanceller = Open();
        using var secondCanceller = Open();
        var firstView = Assert.Single(firstCanceller.ReadComposerQueue(), row => row.Id == target.Id);
        var secondView = Assert.Single(secondCanceller.ReadComposerQueue(), row => row.Id == target.Id);
        Assert.Equal(claimed, firstView.Claimed);
        Assert.Equal(claimed, secondView.Claimed);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelA = Task.Run(async () => { await start.Task; return firstCanceller.RemoveComposerPrompt(firstView.ThreadId, firstView.Id); });
        var cancelB = Task.Run(async () => { await start.Task; return secondCanceller.RemoveComposerPrompt(secondView.ThreadId, secondView.Id); });
        start.SetResult();
        var outcomes = await Task.WhenAll(cancelA, cancelB);
        Assert.Single(outcomes, removed => removed);

        using var reopened = Open();
        Assert.False(reopened.RemoveComposerPrompt(target.ThreadId, target.Id));
        command.CommandText = "SELECT prompt_id FROM fixture_cancel_deletes;";
        using (var rows = command.ExecuteReader())
        {
            Assert.True(rows.Read());
            Assert.Equal(target.Id.ToString("N"), rows.GetString(0));
            Assert.False(rows.Read());
        }
        Assert.Equal(sibling.Id, Assert.Single(reopened.ReadComposerQueue()).Id);
        var conversationDraft = reopened.ReadFullComposerDraftState(target.ThreadId)!.Value;
        Assert.Equal("newer same-thread draft", conversationDraft.Body);
        Assert.Equal(conversationOwned, Assert.Single(conversationDraft.Attachments));
        var projectDraft = reopened.ReadProjectComposerDraft(projectId)!.Value;
        Assert.Equal("independent project draft", projectDraft.Body);
        Assert.Equal(projectDraftRevision, projectDraft.Revision);
        Assert.Equal(projectOwned, Assert.Single(projectDraft.Attachments));
        Assert.Empty(reopened.GetThread(target.ThreadId)!.Turns);
        Assert.Empty(reopened.GetThread(sibling.ThreadId)!.Turns);

        var remaining = reopened.ReadReferencedComposerFiles();
        Assert.True(remaining.SetEquals([queueOwned.Hash, conversationOwned.Hash, projectOwned.Hash]));
        reopened.QueuedFiles.Sweep(remaining, DateTimeOffset.UtcNow.AddMinutes(1));
        foreach (var preserved in new[] { queueOwned, conversationOwned, projectOwned })
            Assert.True(await reopened.QueuedFiles.VerifyAsync(preserved, CancellationToken.None));
        Assert.False(reopened.QueuedFiles.Exists(soleOwned));
    }

    [Fact]
    public async Task IndependentQueuesKeepFifoAndCapturedMetadataAcrossClaimSettlementAndRecovery()
    {
        StoredComposerPrompt a1, a2, b1, b2;
        ComposerQueueAttachment firstAFile, firstBFile;
        TurnReplyReference firstAReply;
        using (var writer = Open())
        {
            var first = writer.CreateThread("project", "Fixture", "A", Model);
            var second = writer.CreateThread("project", "Fixture", "B", Model);
            var turnA = writer.AppendTurn(first.ThreadId, "Earlier A question", "Earlier A answer", Model);
            var turnB = writer.AppendTurn(second.ThreadId, "Earlier B question", "Earlier B answer", Model);
            firstAReply = new(first.ThreadId, turnA.TurnId, "Earlier A answer");
            firstAFile = await SaveFixtureFile(writer, "A.txt", "captured bytes A"u8.ToArray());
            firstBFile = await SaveFixtureFile(writer, "B.txt", "captured bytes B"u8.ToArray());
            a1 = Prompt(first, "Captured A1", 10) with { ReplyTurnId = turnA.TurnId, Attachments = [firstAFile] };
            a2 = Prompt(first, "Captured A2", 30);
            b1 = Prompt(second, "Captured B1", 20) with { ReplyTurnId = turnB.TurnId, Attachments = [firstBFile] };
            b2 = Prompt(second, "Captured B2", 40);
            foreach (var prompt in new[] { b2, a2, b1, a1 })
                Assert.True(writer.TryQueueComposerPrompt(prompt, promote: false));
        }

        using (var claims = Open())
        {
            var reopenedQueue = claims.ReadComposerQueue();
            Assert.Equal(new[] { a1.Id, b1.Id, a2.Id, b2.Id }, reopenedQueue.Select(row => row.Id).ToArray());
            var nextA = reopenedQueue.First(row => row.ThreadId == a1.ThreadId);
            var nextB = reopenedQueue.First(row => row.ThreadId == b1.ThreadId);
            Assert.Equal(a1.ReplyTurnId, nextA.ReplyTurnId);
            Assert.Equal(b1.ReplyTurnId, nextB.ReplyTurnId);
            Assert.Equal(firstAFile, Assert.Single(nextA.Attachments!));
            Assert.Equal(firstBFile, Assert.Single(nextB.Attachments!));
            Assert.Equal(a1.RuntimeCeiling, nextA.RuntimeCeiling);
            Assert.Equal(b1.InteractionCeiling, nextB.InteractionCeiling);
            Assert.False(claims.TryClaimComposerPrompt(nextA.ThreadId, nextB.Id));
            Assert.False(claims.MoveComposerPromptToDraft(nextB with { ThreadId = nextA.ThreadId }, null));
            Assert.True(claims.TryClaimComposerPrompt(nextA.ThreadId, nextA.Id));
            Assert.True(claims.TryClaimComposerPrompt(nextB.ThreadId, nextB.Id));
            Assert.False(claims.TryClaimComposerPrompt(nextA.ThreadId, nextA.Id));

            var deliveredFile = new MessageAttachment(firstAFile.Name, firstAFile.MimeType,
                Path.Combine(_folder.FullName, "separate-persisted-transcript-copy"));
            var saved = claims.AppendTurn(nextA.ThreadId, nextA.Text, "Offline settled response A1", nextA.Selection,
                attachments: [deliveredFile], execution: new(nextA.Selection, null, null, ComposerQueueId: nextA.Id),
                replyTo: firstAReply);
            Assert.Equal(firstAReply, saved.ReplyTo);
            Assert.Equal(deliveredFile, Assert.Single(saved.Attachments!));
            Assert.Equal(new[] { b1.Id, a2.Id, b2.Id }, claims.ReadComposerQueue().Select(row => row.Id).ToArray());
        }

        using var reopened = Open();
        var uncertainB = Assert.Single(reopened.ReadComposerQueue(), row => row.Id == b1.Id);
        Assert.Equal(b1.Text, uncertainB.Text);
        Assert.True(uncertainB.Claimed);
        Assert.False(reopened.TryClaimComposerPrompt(uncertainB.ThreadId, uncertainB.Id));
        Assert.True(reopened.MoveComposerPromptToDraft(uncertainB with
        {
            Text = "obsolete display text", ReplyTurnId = null, Attachments = []
        }, null, out var restored));
        Assert.NotNull(restored);
        Assert.Equal(b1.Text, restored.Text);
        Assert.Equal(b1.ReplyTurnId, restored.ReplyTurnId);
        Assert.Equal(firstBFile, Assert.Single(restored.Attachments!));
        Assert.True(restored.Claimed);

        var draftB = reopened.ReadFullComposerDraftState(b1.ThreadId)!.Value;
        Assert.Equal(b1.Text, draftB.Body);
        Assert.Equal(b1.ReplyTurnId, draftB.ReplyTurnId);
        Assert.Equal(firstBFile, Assert.Single(draftB.Attachments));
        Assert.Null(reopened.ReadFullComposerDraftState(a1.ThreadId));
        Assert.Equal(new[] { a2.Id, b2.Id }, reopened.ReadComposerQueue().Select(row => row.Id).ToArray());
        Assert.Equal("Captured A1", reopened.GetThread(a1.ThreadId)!.Turns[^1].UserMessage);
        Assert.Single(reopened.GetThread(b1.ThreadId)!.Turns);
        Assert.True(reopened.ReadReferencedComposerFiles().SetEquals([firstBFile.Hash]));
        Assert.True(await reopened.QueuedFiles.VerifyAsync(firstBFile, CancellationToken.None));
    }

    private static async Task<ComposerQueueAttachment> SaveFixtureFile(
        SqliteOrchestrationEngine store, string name, byte[] bytes)
    {
        var attachment = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
            name, "application/octet-stream", bytes.Length);
        using var source = new MemoryStream(bytes);
        await store.QueuedFiles.SaveAsync(attachment, source, CancellationToken.None);
        return attachment;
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
