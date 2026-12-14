using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerQueueSelectedGuideTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-selected-guide-");
    private string Database => Path.Combine(_folder.FullName, "queue.db");
    private static readonly ModelSelection Model = new("codex", ProviderDriverKind.Codex, "test-model", "");
    private SqliteOrchestrationEngine Open() => new(Database);

    [Fact]
    public void OnlySelectedRowIsClaimedAndRetiredWithTheAcknowledgedTurn()
    {
        using var owner = Open();
        using var peer = Open();
        var thread = CreateThread(owner);
        var staged = Model with { InstanceId = "staged" };
        var first = Queue(owner, Prompt(thread, 1));
        var target = Queue(owner, Prompt(thread, 2) with { Selection = staged });
        var last = Queue(owner, Prompt(thread, 3));
        owner.WriteComposerDraft(thread, "unrelated draft");
        Assert.True(owner.TryWritePendingComposerModel(thread, Model, staged));
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt, owner.ClaimComposerPromptForGuide(target));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt, owner.ClaimComposerPromptAndApplyStagedModel(target, out _));
        Assert.Equal(ComposerQueueClaim.Claimed, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(ComposerQueueClaim.StartedElsewhere, peer.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, peer.ClaimComposerPromptForGuide(first));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            peer.ClaimSelectedComposerPromptForGuide(last, [first.Id, target.Id]));
        Assert.False(peer.FinishComposerPromptGuide(target with { Text = "not selected" }, "wrong-turn"));
        Assert.Equal(new[] { before[0], before[1] with { Claimed = true }, before[2] }, Snapshot());

        Assert.True(owner.FinishComposerPromptGuide(target, "acknowledged-turn"));
        using var reopened = Open();
        Assert.False(reopened.FinishComposerPromptGuide(target, "late-turn"));
        Assert.Equal(ComposerQueueClaim.Unavailable, reopened.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.False(reopened.TryQueueComposerPrompt(target, promote: true));
        Assert.Equal(new[] { first, last }, reopened.ReadComposerQueue());
        var receipt = new Row(target.Id.ToString("N"), thread, null, null, "acknowledged-turn");
        Assert.Equal(new[] { receipt, before[0], before[2] }, Snapshot());
        Assert.Equal("unrelated draft", reopened.ReadComposerDraft(thread));
        Assert.Equal(staged, reopened.ReadPendingComposerModel(thread, Model));
        Assert.Equal(Model, reopened.GetThread(thread)!.Selection);
        Assert.Empty(reopened.GetThread(thread)!.Turns);
    }

    [Fact]
    public void KnownUnsentReleaseRestoresExactQueueWithoutRetiringTheSelection()
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var target = Queue(owner, Prompt(thread, 2));
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.Claimed, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.True(owner.FinishComposerPromptGuide(target, null));
        Assert.Equal(before, Snapshot());
        using var reopened = Open();
        Assert.Equal(ComposerQueueClaim.Claimed, reopened.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
    }

    [Fact]
    public void PrefixMustMatchEveryEarlierIdInDurableOrderEvenIfTheTargetDidNotMove()
    {
        using var owner = Open();
        using var peer = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var second = Queue(owner, Prompt(thread, 2));
        var target = Queue(owner, Prompt(thread, 3));
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt,
            owner.ClaimSelectedComposerPromptForGuide(target, [first.Id, first.Id]));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt,
            owner.ClaimSelectedComposerPromptForGuide(target, [first.Id, second.Id, Guid.NewGuid()]));
        Assert.Equal(before, Snapshot());

        Assert.True(peer.SwapComposerPromptOrder(thread, first.Id, second.Id));
        var reordered = Snapshot();
        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt,
            owner.ClaimSelectedComposerPromptForGuide(target, [first.Id, second.Id]));
        Assert.Equal(reordered, Snapshot());
        Assert.Equal(ComposerQueueClaim.Claimed,
            owner.ClaimSelectedComposerPromptForGuide(target, [second.Id, first.Id]));
    }

    [Fact]
    public void AnotherOwnerOrAConcurrentEditCannotClaimTheDisplayedRow()
    {
        using var owner = Open();
        using var peer = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var target = Queue(owner, Prompt(thread, 2));
        var other = Queue(peer, Prompt(CreateThread(peer), 1));
        Assert.True(peer.TryEditComposerPromptText(target, "changed in another window"));
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.Unavailable,
            owner.ClaimSelectedComposerPromptForGuide(target with { ThreadId = other.ThreadId }, [other.Id]));
        Assert.Equal(ComposerQueueClaim.ChangedSinceSnapshot, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EarlierOrTiedMailboxDeliveryCannotBeBypassed(int rank)
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var target = Queue(owner, Prompt(thread, 2));
        var delivery = new ThreadDelivery("delivery:test", "message:test", CreateThread(owner), "Sender", thread,
            "inbound", Model, RuntimeMode.ApprovalRequired, InteractionMode.Plan, false, "queued", ThreadStatus.Queued, rank);
        new ThreadMailbox(owner).Accept(delivery);
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(before, Snapshot());
        using var reopened = Open();
        Assert.Equal(delivery, Assert.Single(new ThreadMailbox(reopened).Queued()));
    }

    [Fact]
    public void PriorCommandReviewCannotBeBypassedEvenWithTheCorrectPrefix()
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1) with { ReviewCommandOnRestart = true });
        var target = Queue(owner, Prompt(thread, 2));
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.BlockedByPriorPrompt, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("fresh")]
    [InlineData("reply")]
    [InlineData("attachment")]
    [InlineData("review")]
    [InlineData("slash")]
    [InlineData("blank")]
    [InlineData("oversize")]
    public void UnsafeSelectionIsNeverReducedToAPlainTextGuide(string kind)
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var plain = Prompt(thread, 2);
        var target = Queue(owner, kind switch
        {
            "fresh" => plain with { FreshContext = true },
            "reply" => plain with { ReplyTurnId = "previous-turn" },
            "attachment" => plain with { Attachments = [new(new string('A', 64), "note.txt", "text/plain", 4)] },
            "review" => plain with { ReviewCommandOnRestart = true },
            "slash" => plain with { Text = "   /plan" },
            "blank" => plain with { Text = "  " },
            "oversize" => plain with { Text = new string('a', 32_001) },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        var before = Snapshot();

        Assert.Equal(ComposerQueueClaim.Unavailable, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void OnlyAcceptedStartupAllowsExplicitGuideAndOnlyRunSettlementRetiresItsFence()
    {
        using var owner = Open();
        using var peer = Open();
        var thread = CreateThread(owner);
        var first = Queue(owner, Prompt(thread, 1));
        var target = Queue(owner, Prompt(thread, 2));
        var before = Snapshot();
        var starting = Reserve(owner, thread);
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            owner.ClaimSelectedComposerPromptForGuide(target, [first.Id], starting));
        var writing = Assert.IsType<ProviderStartupReceipt>(owner.TryMarkProviderStartupWrite(starting));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            owner.ClaimSelectedComposerPromptForGuide(target, [first.Id], writing));
        Assert.Equal(writing, peer.ReadProviderStartup(thread));
        Assert.Equal(before, Snapshot());

        var accepted = Assert.IsType<ProviderStartupReceipt>(owner.TryAcknowledgeProviderStartup(writing));
        Assert.Equal(Environment.ProcessId, accepted.ProcessId);
        Assert.False(peer.TryClaimComposerPrompt(thread, first.Id));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, peer.ClaimComposerPromptAndApplyStagedModel(first, out _));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, peer.ClaimComposerPromptForGuide(first));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            peer.ClaimSelectedComposerPromptForGuide(target, [first.Id]));
        Assert.Equal(before, Snapshot());
        Assert.Equal(ComposerQueueClaim.Claimed, owner.ClaimSelectedComposerPromptForGuide(target, [first.Id], accepted));
        Assert.Equal(accepted, peer.ReadProviderStartup(thread));
        Assert.True(owner.FinishComposerPromptGuide(target, accepted.RunId));
        Assert.Equal(accepted, peer.ReadProviderStartup(thread));
        Assert.Equal(first, Assert.Single(peer.ReadComposerQueue()));
        Assert.False(peer.TryClaimComposerPrompt(thread, first.Id));

        var execution = new TurnExecutionInfo(Model, null, null, Status: ThreadStatus.Completed, ApplicationRunId: accepted.RunId);
        var work = new TurnWorkLog(DateTimeOffset.UtcNow.ToString("O"), 0, [], "");
        owner.AppendProviderStartupTurn(accepted, "original", "done", Model, [], [], execution, work, null);
        Assert.Null(peer.ReadProviderStartup(thread));
        var settled = Snapshot();
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, owner.ClaimSelectedComposerPromptForGuide(first, [], accepted));
        Assert.Equal(settled, Snapshot());
        Assert.True(peer.TryClaimComposerPrompt(thread, first.Id));
    }

    [Fact]
    public void MismatchedAcceptedStartupOrDifferentDriverCannotGuide()
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var target = Queue(owner, Prompt(thread, 1));
        var other = Queue(owner, Prompt(thread, 2) with { Selection = Model with { Driver = ProviderDriverKind.Claude } });
        var accepted = Accept(owner, thread);
        var before = Snapshot();

        foreach (var mismatch in new[]
        {
            accepted with { ThreadId = "another-thread" },
            accepted with { RunId = Guid.NewGuid().ToString("N") },
            accepted with { Owner = Guid.NewGuid().ToString("N") },
            accepted with { Route = new string('B', 64) },
            accepted with { Attempt = 2 },
            accepted with { Phase = ProviderStartupPhase.WriteMayHaveStarted },
            accepted with { ProcessStart = accepted.ProcessStart + 1 },
            accepted with { OwnerMachine = new string('0', 64) }
        })
            Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
                owner.ClaimSelectedComposerPromptForGuide(target, [], mismatch));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            owner.ClaimSelectedComposerPromptForGuide(other, [target.Id], accepted));
        Assert.Equal(accepted, owner.ReadProviderStartup(thread));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void ExactDurableAcceptedReceiptFromAnotherProcessCannotGuide()
    {
        using var owner = Open();
        var thread = CreateThread(owner);
        var target = Queue(owner, Prompt(thread, 1));
        var accepted = Accept(owner, thread);
        var before = Snapshot();
        // Simulate a foreign owner in this isolated database; no process is launched or inspected.
        var foreign = accepted with { ProcessId = Environment.ProcessId == 1 ? 2 : 1 };
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE provider_start_receipts SET process_id = $pid WHERE thread_id = $thread;";
            cmd.Parameters.AddWithValue("$pid", foreign.ProcessId);
            cmd.Parameters.AddWithValue("$thread", thread);
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        Assert.Equal(foreign, owner.ReadProviderStartup(thread));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, owner.ClaimSelectedComposerPromptForGuide(target, [], foreign));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim, owner.ClaimSelectedComposerPromptForGuide(target, [], accepted));
        Assert.Equal(foreign, owner.ReadProviderStartup(thread));
        Assert.Equal(before, Snapshot());
    }

    private static ProviderStartupReceipt Reserve(SqliteOrchestrationEngine owner, string thread) =>
        Assert.IsType<ProviderStartupReceipt>(owner.TryReserveProviderStartup(thread, Guid.NewGuid().ToString("N"), new string('A', 64)));

    private static ProviderStartupReceipt Accept(SqliteOrchestrationEngine owner, string thread)
    {
        var writing = Assert.IsType<ProviderStartupReceipt>(owner.TryMarkProviderStartupWrite(Reserve(owner, thread)));
        return Assert.IsType<ProviderStartupReceipt>(owner.TryAcknowledgeProviderStartup(writing));
    }

    private static string CreateThread(SqliteOrchestrationEngine engine) =>
        engine.CreateThread("fixture", "Fixture", "Thread", Model).ThreadId;

    private static StoredComposerPrompt Prompt(string thread, int rank) =>
        new(Guid.NewGuid(), thread, $"message {rank}", Model, null, null, rank);

    private static StoredComposerPrompt Queue(SqliteOrchestrationEngine engine, StoredComposerPrompt prompt)
    {
        Assert.True(engine.TryQueueComposerPrompt(prompt, promote: false));
        return prompt;
    }

    private sealed record Row(string Id, string Owner, long? Rank, bool? Claimed, string? PayloadOrTurn);

    // Read both tables in one SQLite snapshot. ReadComposerQueue alone hides retired or unreadable rows.
    private Row[] Snapshot()
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            SELECT prompt_id, thread_id, queue_order, claimed, payload_json FROM composer_queue
            UNION ALL
            SELECT prompt_id, thread_id, NULL, NULL, turn_id FROM composer_queue_receipts
            ORDER BY queue_order, prompt_id;
            """;
        using var reader = cmd.ExecuteReader();
        var rows = new List<Row>();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        return rows.ToArray();
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
