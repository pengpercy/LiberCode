using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ToolStepCitationTests
{
    private const string Secret = "secret-fixture-marker-should-not-be-quoted";
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "synthetic", "medium");

    [Fact]
    public void UsesExactToolIdentityAndFixedExcerptNotProviderContent()
    {
        var first = Activity("nested:activity-one", ActivityKind.Command);
        var second = Activity("nested:activity-two", ActivityKind.Command);
        var turn = Turn([Activity("reasoning", ActivityKind.Reasoning), first, second, Activity("plan", ActivityKind.Plan)]);
        var reply = Assert.IsType<TurnReplyReference>(ToolStepCitation.Create("thread:first", turn, second.Id));
        Assert.Equal(new("thread:first", turn.TurnId, "Tool step 2: command", second.Id), reply);
        var prompt = ComposerSubmissionValidator.AppendReplyReference("Continue the investigation.", reply);
        Assert.Contains("earlier tool step:", prompt);
        Assert.EndsWith("> Tool step 2: command", prompt);
        Assert.DoesNotContain(Secret, prompt);
        Assert.DoesNotContain(second.Id, prompt);
        Assert.Equal(prompt.Length, ComposerSubmissionValidator.ValidateProviderTurn("Continue the investigation.", reply).InputLength);

        Assert.Null(ToolStepCitation.Create("thread:first", turn, "missing"));
        Assert.Null(ToolStepCitation.Create("thread:first", turn, "Nested:activity-two"));
        Assert.Null(ToolStepCitation.Create("thread:first", turn, "reasoning"));
        Assert.Null(ToolStepCitation.Create("thread:first", turn, "plan"));
        Assert.Null(ToolStepCitation.Create("thread:first", Turn([second, second with { Kind = ActivityKind.Reasoning }]), second.Id));
    }

    [Theory]
    [InlineData("@libercode:tool-step:v2:4:turnstep")]
    [InlineData("@libercode:tool-step:v1:04:turnstep")]
    [InlineData("@libercode:tool-step:v1:-1:turnstep")]
    [InlineData("@libercode:tool-step:v1:4:turn")]
    [InlineData("@libercode:tool-step:v1:4:turn\u0000step")]
    [InlineData("@libercode:tool-step:v1:4097:turnstep")]
    [InlineData("@libercode:tool-step:")]
    public void ReservedMalformedKeysNeverBecomeAssistantReferences(string value)
    {
        Assert.False(ToolStepCitation.TryGetStorageSource(value, out _, out _));
    }

    [Fact]
    public void LegacyAndDelimitersRoundTripWithoutStoringExcerpt()
    {
        var legacy = new TurnReplyReference("thread:first", "turn:legacy:43", "A real reply");
        Assert.Equal(legacy.TurnId, ToolStepCitation.StorageKey(legacy));
        Assert.True(ToolStepCitation.TryGetStorageSource(legacy.TurnId, out var legacyTurn, out var legacyActivity));
        Assert.Equal(legacy.TurnId, legacyTurn);
        Assert.Null(legacyActivity);

        var activity = new TurnReplyReference("thread:first", "turn:tool:87", Secret, "tool:child:31");
        var encoded = Assert.IsType<string>(ToolStepCitation.StorageKey(activity));
        Assert.DoesNotContain(Secret, encoded);
        Assert.True(ToolStepCitation.TryGetStorageSource(encoded, out var turnId, out var activityId));
        Assert.Equal(activity.TurnId, turnId);
        Assert.Equal(activity.ActivityId, activityId);
    }

    [Fact]
    public void DraftQueueAndStashKeepExactToolIdentityAcrossSqliteReopen()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-citation-fixture-");
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            string threadId;
            string citationKey;
            const string step = "provider:41:tool";
            using (var store = new SqliteOrchestrationEngine(path))
            {
                var thread = store.CreateThread("fixture", "Fixture", "Tool citation", Selection);
                threadId = thread.ThreadId;
                var turn = store.AppendTurn(threadId, "Inspect", "", Selection,
                    [Activity("other", ActivityKind.Command), Activity(step, ActivityKind.Command)]);
                var observed = Assert.IsType<TurnReplyReference>(ToolStepCitation.Create(threadId, turn, step));
                citationKey = Assert.IsType<string>(ToolStepCitation.StorageKey(observed));
                store.WriteComposerDraft(threadId, "Saved draft", citationKey);
                Assert.True(store.TryStashComposerDraft(threadId, "Saved draft", citationKey, []));
                Assert.True(store.TryQueueComposerPrompt(
                    new(Guid.NewGuid(), threadId, "Saved queue item", Selection, null, null, 1, ReplyTurnId: citationKey), promote: false));
            }

            using (var reopened = new SqliteOrchestrationEngine(path))
            {
                var queued = Assert.Single(reopened.ReadComposerQueue());
                Assert.Equal(citationKey, queued.ReplyTurnId);
                var stash = Assert.IsType<StashedComposerDraft>(reopened.TryRestoreFullStashedComposerDraft(threadId));
                Assert.Equal(citationKey, stash.ReplyTurnId);
                Assert.Equal(citationKey, reopened.ReadComposerDraftState(threadId)?.ReplyTurnId);
                Assert.True(ToolStepCitation.TryGetStorageSource(stash.ReplyTurnId, out var turnId, out var activityId));
                Assert.Equal(step, activityId);
                var source = Assert.Single(reopened.GetThread(threadId)!.Turns, turn => turn.TurnId == turnId);
                Assert.Equal(step, ToolStepCitation.Create(threadId, source, activityId!)?.ActivityId);
                Assert.Null(ToolStepCitation.Create(threadId, source with { Activities = [Activity("other", ActivityKind.Command)] }, step));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private static TurnActivityItem Activity(string id, ActivityKind kind) =>
        new(id, kind, Secret, Secret, "time", CommandOutput: Secret, ChangedFiles: [Secret]);

    private static ChatTurnRecord Turn(IReadOnlyList<TurnActivityItem> activities) =>
        new("turn:tool:fixture", "", "", "Fixture Provider", "Fixture", "", "", activities, []);
}
