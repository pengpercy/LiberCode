using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerQueueReceiptTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-queue-receipts-");
    private string Database => Path.Combine(_folder.FullName, "queue.db");
    private static readonly ModelSelection Model = new("codex", ProviderDriverKind.Codex, "test-model", "");
    private SqliteOrchestrationEngine Open() => new(Database);

    [Fact]
    public void ExactClaimCanRecoverAnUnsavedEditToOneEmptyDraftWithoutChangingQueuedInput()
    {
        using var owner = Open();
        using var secondWindow = Open();
        var first = Queue(owner, "original queued input");
        var other = Queue(owner, "separate queued input");
        secondWindow.WriteComposerDraft(other.ThreadId, "draft for B");
        const string authored = "  keep my edit verbatim\n";
        Assert.False(owner.TryRecoverStartedQueueEdit(first, authored)); // Presence alone isn't a start.
        Assert.Null(secondWindow.ReadComposerDraft(first.ThreadId));

        Assert.Equal(ComposerQueueClaim.Claimed, owner.ClaimComposerPromptAndApplyStagedModel(first, out _));
        Assert.False(owner.TryRecoverStartedQueueEdit(first with { Text = "wrong immutable payload" }, authored));
        Assert.False(owner.TryRecoverStartedQueueEdit(first with { ThreadId = other.ThreadId }, authored));
        Assert.True(owner.TryRecoverStartedQueueEdit(first, authored));
        Assert.False(owner.TryRecoverStartedQueueEdit(first, "a second call cannot overwrite"));
        using var reopened = Open();
        Assert.Equal(authored, reopened.ReadComposerDraft(first.ThreadId));
        Assert.Equal("draft for B", reopened.ReadComposerDraft(other.ThreadId));
        Assert.Equal(first.Text, reopened.ReadComposerQueue().Single(item => item.Id == first.Id).Text);
        Assert.Empty(reopened.GetThread(first.ThreadId)!.Turns);
    }

    [Fact]
    public void RecoveredEditNeverOverwritesPeerDraftOrReinterpretsRemovalAsAStartedRun()
    {
        using var owner = Open();
        using var peer = Open();
        var first = Queue(owner, "original");
        Assert.Equal(ComposerQueueClaim.Claimed, owner.ClaimComposerPromptAndApplyStagedModel(first, out _));
        peer.WriteComposerDraft(first.ThreadId, "a newer draft in the second window");
        Assert.False(owner.TryRecoverStartedQueueEdit(first, "suspended edit"));
        Assert.Equal("a newer draft in the second window", peer.ReadComposerDraft(first.ThreadId));

        var removed = Queue(owner, "cancel me");
        Assert.True(peer.RemoveComposerPrompt(removed.ThreadId, removed.Id));
        Assert.False(owner.TryRecoverStartedQueueEdit(removed, "must not become a draft"));
        Assert.Null(peer.ReadComposerDraft(removed.ThreadId));
    }

    [Fact]
    public void LosingLocalWindowCannotOvertakeTheClaimedPromptBeforeItsDurableReceipt()
    {
        using var winner = Open();
        using var competing = Open();
        var first = Queue(winner, "first");
        // Seed a durable first and second position, not two equal ranks with random GUIDs.
        var followup = first with { Id = Guid.NewGuid(), Text = "following", QueueOrder = first.QueueOrder + 1 };
        Assert.True(winner.TryQueueComposerPrompt(followup, promote: false));

        Assert.Equal(ComposerQueueClaim.Claimed,
            winner.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, first.Id, out _));
        Assert.Equal(ComposerQueueClaim.StartedElsewhere,
            competing.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, first.Id, out _));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            competing.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, followup.Id, out _));
        using var reopened = Open();
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            reopened.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, followup.Id, out _));

        winner.AppendTurn(first.ThreadId, first.Text, "receipt", Model, execution: Execution(first));
        Assert.Equal(ComposerQueueClaim.Unavailable,
            reopened.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, first.Id, out _));
        Assert.Equal(ComposerQueueClaim.Claimed,
            reopened.ClaimComposerPromptAndApplyStagedModel(first.ThreadId, followup.Id, out _));
    }

    [Fact]
    public void NextLaunchHonorsAnotherWindowsDurableReorderWithoutBlockingAnotherThread()
    {
        using var launcher = Open();
        using var editor = Open();
        var oldHead = Queue(launcher, "old head");
        var promoted = oldHead with { Id = Guid.NewGuid(), Text = "promoted", QueueOrder = oldHead.QueueOrder + 1 };
        Assert.True(launcher.TryQueueComposerPrompt(promoted, promote: false));
        var differentThread = Queue(launcher, "independent");
        Assert.True(editor.ReorderComposerQueue(oldHead.ThreadId, [new(promoted.Id, null), new(oldHead.Id, null)]));

        Assert.NotEqual(ComposerQueueClaim.Claimed,
            launcher.ClaimComposerPromptAndApplyStagedModel(oldHead.ThreadId, oldHead.Id, out _));
        using var reopened = Open();
        Assert.False(reopened.ReadComposerQueue().Single(row => row.Id == oldHead.Id).Claimed);
        Assert.Equal(ComposerQueueClaim.Claimed,
            reopened.ClaimComposerPromptAndApplyStagedModel(differentThread.ThreadId, differentThread.Id, out _));
        Assert.Equal(ComposerQueueClaim.Claimed,
            reopened.ClaimComposerPromptAndApplyStagedModel(promoted.ThreadId, promoted.Id, out _));
        reopened.AppendTurn(promoted.ThreadId, promoted.Text, "receipt", Model, execution: Execution(promoted));
        Assert.Equal(ComposerQueueClaim.Claimed,
            launcher.ClaimComposerPromptAndApplyStagedModel(oldHead.ThreadId, oldHead.Id, out _));
    }

    [Fact]
    public void ClaimedSettlementReturnsTheIdenticalSavedTurnAfterReopen()
    {
        using var first = Open();
        var prompt = Queue(first, "queued input");
        var execution = Execution(prompt);
        Assert.False(first.TryClaimComposerPrompt("wrong owner", prompt.Id));
        Assert.Throws<InvalidOperationException>(() => first.AppendTurn(prompt.ThreadId, prompt.Text, "no claim", Model,
            execution: execution));
        Assert.True(first.TryClaimComposerPrompt(prompt.ThreadId, prompt.Id));
        var settled = first.AppendTurn(prompt.ThreadId, prompt.Text, "authoritative answer", Model, execution: execution);

        using var reopened = Open();
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.False(reopened.TryClaimComposerPrompt(prompt.ThreadId, prompt.Id));
        reopened.WriteComposerDraft(prompt.ThreadId, "new unrelated draft");
        Assert.False(reopened.TryQueueComposerPrompt(prompt, promote: false));
        Assert.Equal("new unrelated draft", reopened.ReadComposerDraft(prompt.ThreadId));
        var retry = reopened.AppendTurn(prompt.ThreadId, "different input", "non-authoritative answer", Model,
            execution: execution with { Status = ThreadStatus.Failed });
        Assert.Equal(settled.TurnId, retry.TurnId);
        Assert.Equal("authoritative answer", retry.AssistantMarkdown);
        Assert.Single(reopened.GetThread(prompt.ThreadId)!.Turns);
    }

    [Fact]
    public void CancelledClaimCannotBeSubmittedOrSettledByReplayFromAnyConversation()
    {
        using var first = Open();
        var prompt = Queue(first, "cancelled");
        var other = CreateThread(first);
        Assert.True(first.TryClaimComposerPrompt(prompt.ThreadId, prompt.Id));
        Assert.True(first.RemoveComposerPrompt(prompt.ThreadId, prompt.Id));
        first.WriteComposerDraft(other, "other editor content");

        using var reopened = Open();
        Assert.False(reopened.TryQueueComposerPrompt(prompt, promote: true));
        Assert.False(reopened.TryQueueComposerPrompt(prompt with { ThreadId = other }, promote: true));
        Assert.Equal("other editor content", reopened.ReadComposerDraft(other));
        Assert.Throws<InvalidOperationException>(() => reopened.AppendTurn(prompt.ThreadId, prompt.Text, "late", Model,
            execution: Execution(prompt)));
        Assert.Throws<InvalidOperationException>(() => reopened.AppendTurn(other, prompt.Text, "foreign", Model,
            execution: Execution(prompt)));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Empty(reopened.GetThread(prompt.ThreadId)!.Turns);
        Assert.Empty(reopened.GetThread(other)!.Turns);
    }

    [Fact]
    public void ExplicitRecoveryRetiresOldIdButCanQueueAnExplicitNewSubmission()
    {
        using var first = Open();
        var prompt = Queue(first, "held");
        Assert.True(first.TryClaimComposerPrompt(prompt.ThreadId, prompt.Id));

        using var reopened = Open();
        var held = Assert.Single(reopened.ReadComposerQueue());
        Assert.True(held.Claimed);
        Assert.False(reopened.TryClaimComposerPrompt(held.ThreadId, held.Id));
        Assert.True(reopened.MoveComposerPromptToDraft(held, replacement: null));
        Assert.False(reopened.TryQueueComposerPrompt(prompt, promote: false));
        Assert.Equal(prompt.Text, reopened.ReadComposerDraft(prompt.ThreadId));
        var next = prompt with { Id = Guid.NewGuid() };
        Assert.True(reopened.TryQueueComposerPrompt(next, promote: false));
        Assert.Equal(next.Id, Assert.Single(reopened.ReadComposerQueue()).Id);
    }

    [Fact]
    public void LegacyTranscriptSeedsRetiredIdsWithoutChangingHeldOrQueuedSnapshots()
    {
        using var first = Open();
        var settled = Queue(first, "legacy settled message");
        var held = Queue(first, "legacy held message");
        Assert.True(first.TryClaimComposerPrompt(settled.ThreadId, settled.Id));
        var turn = first.AppendTurn(settled.ThreadId, settled.Text, "legacy answer", Model, execution: Execution(settled));
        Assert.True(first.TryClaimComposerPrompt(held.ThreadId, held.Id));

        // Simulate the database left by a client before the additive migration.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DROP TRIGGER retire_composer_queue_prompt;
                DROP TRIGGER reject_retired_composer_queue_prompt;
                DROP TABLE composer_queue_receipts;
                DELETE FROM app_settings WHERE key = 'migration:composer-queue-receipts-v1';
                """;
            cmd.ExecuteNonQuery();
        }

        using var reopened = Open();
        Assert.Equal(held with { Claimed = true }, Assert.Single(reopened.ReadComposerQueue()));
        Assert.False(reopened.TryClaimComposerPrompt(held.ThreadId, held.Id));
        Assert.False(reopened.TryQueueComposerPrompt(settled, promote: false));
        Assert.Equal(turn.TurnId, reopened.AppendTurn(settled.ThreadId, settled.Text, "duplicate", Model,
            execution: Execution(settled)).TurnId);
    }

    [Fact]
    public void InPlaceTextEditChecksItsSnapshotAndPreservesConcurrentOrderAndMessageMetadata()
    {
        using var first = Open();
        using var editor = Open();
        var owner = CreateThread(first);
        var reply = first.AppendTurn(owner, "question", "earlier answer", Model);
        var file = new ComposerQueueAttachment(new string('A', 64), "queued.txt", "text/plain", 10);
        var target = new StoredComposerPrompt(Guid.NewGuid(), owner, "old text", Model,
            RuntimeMode.ApprovalRequired, InteractionMode.Plan, 1, ReplyTurnId: reply.TurnId, Attachments: [file]);
        var next = target with { Id = Guid.NewGuid(), Text = "unrelated", QueueOrder = 2 };
        Assert.True(first.TryQueueComposerPrompt(target, promote: false));
        Assert.True(first.TryQueueComposerPrompt(next, promote: false));
        Assert.True(first.ReorderComposerQueue(owner, [new(next.Id, null), new(target.Id, null)]));
        Assert.False(editor.TryEditComposerPromptText(target with { RuntimeCeiling = RuntimeMode.Auto }, "/plan"));
        Assert.True(editor.TryEditComposerPromptText(target with { Attachments = [file] }, "/plan"));
        Assert.False(first.TryEditComposerPromptText(target, "stale editor"));
        var updated = first.ReadComposerQueue()[1];
        Assert.Equal("/plan", updated.Text);
        Assert.Equal(1, updated.QueueOrder);
        Assert.Equal(target.ReplyTurnId, updated.ReplyTurnId);
        Assert.Equal(target.RuntimeCeiling, updated.RuntimeCeiling);
        Assert.Equal(target.InteractionCeiling, updated.InteractionCeiling);
        Assert.Equal(target.Selection, updated.Selection);
        Assert.Equal(file, Assert.Single(updated.Attachments!));
        Assert.True(updated.ReviewCommandOnRestart);
        Assert.True(first.TryClaimComposerPrompt(owner, target.Id));
        Assert.False(editor.TryEditComposerPromptText(updated, "too late"));
        Assert.Equal("/plan", first.ReadComposerQueue()[1].Text);
    }

    private static TurnExecutionInfo Execution(StoredComposerPrompt prompt) =>
        new(Model, null, null, ComposerQueueId: prompt.Id);

    private static string CreateThread(SqliteOrchestrationEngine engine) =>
        engine.CreateThread("fixture", "Fixture", "Thread", Model).ThreadId;

    private static StoredComposerPrompt Queue(SqliteOrchestrationEngine engine, string text)
    {
        var prompt = new StoredComposerPrompt(Guid.NewGuid(), CreateThread(engine), text, Model, null, null, 1);
        Assert.True(engine.TryQueueComposerPrompt(prompt, promote: false));
        return prompt;
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
