using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerSelectionIsolationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-selection-isolation-");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_root.FullName, "composer.db"));

    [Theory]
    [InlineData(ThreadStatus.Completed)]
    [InlineData(ThreadStatus.Interrupted)]
    public void ActiveTurnQueuedSelectionAndNewerDraftRemainIndependentAcrossSettlement(ThreadStatus outcome)
    {
        ModelSelection a = new("a", ProviderDriverKind.Claude, "sonnet", "high");
        ModelSelection b = new("b", ProviderDriverKind.Codex, "gpt-5.5", "medium");
        ModelSelection c = new("c", ProviderDriverKind.Cursor, "composer", "");
        string ownerId;
        string otherId;
        StoredComposerPrompt queued;

        using (var sender = Open())
        {
            ownerId = sender.CreateThread("first", "First checkout", "Owner", a, RuntimeMode.ApprovalRequired).ThreadId;
            otherId = sender.CreateThread("second", "Other checkout", "Other", a).ThreadId;
            var inFlight = new TurnExecutionInfo(a, null, null, SessionScope: "a-local-checkout",
                SessionId: "a-native", ProviderCompletedAt: DateTimeOffset.UtcNow);

            Assert.True(sender.TryWritePendingComposerModel(ownerId, a, b));
            queued = new(Guid.NewGuid(), ownerId, "queued on B", b, RuntimeMode.ApprovalRequired,
                InteractionMode.Plan, 7);
            Assert.True(sender.TryQueueComposerPrompt(queued, promote: false));
            Assert.True(sender.TryWritePendingComposerModel(ownerId, a, c));
            sender.WriteComposerDraft(ownerId, "unsent for C");

            // Complete A after enqueuing B and selecting C. Settlement must use
            // the in-flight execution identity, not the picker or queue head.
            sender.AppendTurn(ownerId, "sent to A", "reply from A", a, execution: inFlight);
        }

        using (var claimant = Open())
        using (var competingWindow = Open())
        {
            Assert.False(claimant.TryClaimComposerPromptAndApplyStagedModel(otherId, queued.Id, out _));
            Assert.True(claimant.TryClaimComposerPromptAndApplyStagedModel(ownerId, queued.Id, out var changed));
            Assert.Null(changed);
            Assert.False(competingWindow.TryClaimComposerPromptAndApplyStagedModel(ownerId, queued.Id, out _));

            var claimed = Assert.Single(claimant.ReadComposerQueue());
            Assert.True(claimed.Claimed);
            Assert.Equal(b, claimed.Selection);
            Assert.Equal(RuntimeMode.ApprovalRequired, claimed.RuntimeCeiling);
            Assert.Equal(InteractionMode.Plan, claimed.InteractionCeiling);
            // Later privilege changes in the thread cannot rewrite the saved
            // submission ceilings. The run-admission caller must apply them.
            competingWindow.SetRuntimeMode(ownerId, RuntimeMode.FullAccess);
            Assert.Equal(RuntimeMode.ApprovalRequired, Assert.Single(claimant.ReadComposerQueue()).RuntimeCeiling);

            var bExecution = new TurnExecutionInfo(claimed.Selection, a, null,
                Status: outcome, ComposerQueueId: claimed.Id);
            claimant.AppendTurn(ownerId, claimed.Text, "work from B", claimed.Selection, execution: bExecution);
        }

        using var reopened = Open();
        Assert.False(reopened.TryClaimComposerPromptAndApplyStagedModel(ownerId, queued.Id, out _));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Empty(reopened.GetThread(otherId)!.Turns);
        var owner = reopened.GetThread(ownerId)!;
        Assert.Equal(a, owner.Selection);
        Assert.Equal(c, reopened.ReadPendingComposerModel(ownerId, a));
        Assert.Equal("unsent for C", reopened.ReadComposerDraft(ownerId));
        Assert.Collection(owner.Turns,
            turn => Assert.Equal(a, turn.Execution!.Selection),
            turn =>
            {
                Assert.Equal(b, turn.Execution!.Selection);
                Assert.Equal(queued.Id, turn.Execution.ComposerQueueId);
                Assert.Equal(outcome, turn.Execution.Status);
            });
    }

    [Fact]
    public void QueuedModelDoesNotCarryNativeCheckpointToADifferentCheckout()
    {
        var home = _root.CreateSubdirectory("home").FullName;
        var originalCheckout = _root.CreateSubdirectory("original").FullName;
        var otherCheckout = _root.CreateSubdirectory("other").FullName;
        var model = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-5.5", "");
        string Group(string checkout) => Assert.IsType<string>(ProviderContinuationScope.LocalHome(
            model.Driver, remote: false, home, "fixture-device", checkout, ["launch"]));
        var originalGroup = Group(originalCheckout);
        var currentGroup = Group(otherCheckout);
        Assert.NotEqual(originalGroup, currentGroup);
        const string oldScope = "codex-original-checkout";
        const string currentScope = "codex-other-checkout";

        using var engine = Open();
        var thread = engine.CreateThread("project", "Project", "Thread", model);
        engine.AppendTurn(thread.ThreadId, "previous prompt", "visible reply", model,
            execution: new(model, null, null, SessionScope: oldScope, SessionId: "original-native",
                ContinuationScope: originalGroup));
        var queued = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, "queued prompt", model,
            RuntimeMode.ApprovalRequired, InteractionMode.Plan, 1);
        Assert.True(engine.TryQueueComposerPrompt(queued, promote: false));
        using var reopened = Open();
        Assert.True(reopened.TryClaimComposerPromptAndApplyStagedModel(thread.ThreadId, queued.Id, out _));
        var history = reopened.GetThread(thread.ThreadId)!.Turns;
        Assert.Equal("original-native", ProviderHandoffPlanner.FindCheckpoint(history, oldScope, originalGroup)?.SessionId);

        var currentAnchor = ProviderHandoffPlanner.FindCheckpoint(history, currentScope, currentGroup);
        var plan = ProviderHandoffPlanner.Plan(history, currentScope, currentAnchor);
        Assert.Null(currentAnchor);
        Assert.Null(plan.NativeSessionId);
        Assert.Equal("full_thread_summary", plan.Strategy);
        Assert.Contains("visible reply", plan.Context!);
        Assert.DoesNotContain("original-native", plan.Context!);
        Assert.DoesNotContain(queued.Text, plan.Context!);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
