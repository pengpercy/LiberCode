using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerEditForkTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-composer-edit-fork-");

    [Fact]
    public void EditForkCopiesOnlyPriorVisibleConversationAndAtomicallySavesUnsentPrompt()
    {
        var database = Path.Combine(_fixture.FullName, "threads.db");
        var first = new ModelSelection("codex", ProviderDriverKind.Codex, "first", "");
        var edited = new ModelSelection("claude", ProviderDriverKind.Claude, "edit", "high");
        var later = edited with { ModelId = "later" };
        string sourceId, selectedTurnId, forkId;

        using (var writer = new SqliteOrchestrationEngine(database))
        {
            var source = writer.CreateThread("project", "Project", "Original", first, RuntimeMode.FullAccess);
            sourceId = source.ThreadId;
            var earlierPrompt = new StoredComposerPrompt(Guid.NewGuid(), sourceId, "earlier user request", first,
                RuntimeMode.ApprovalRequired, InteractionMode.Default, 0);
            Assert.True(writer.TryQueueComposerPrompt(earlierPrompt, promote: false));
            Assert.True(writer.TryClaimComposerPrompt(sourceId, earlierPrompt.Id));
            var old = writer.AppendTurn(sourceId, earlierPrompt.Text, "raw data that was not the visible reply", first,
                activities: [new("secret-tool", ActivityKind.Command, "command", "hidden output", "00:00",
                    CommandOutput: "private output")],
                files: [new("secret", "/untrusted/private-file", null, "", "")],
                attachments: [new("private", "image/png", "/untrusted/private-image")],
                execution: new(first, null, null, SessionScope: "private-scope", SessionId: "private-native",
                    DeliveredTaskIds: ["old-delivery"], ComposerQueueId: earlierPrompt.Id, ContinuationScope: "private-group",
                    NativeFollowUps: ["earlier acknowledged guidance"]),
                workLog: new("00:00", 1000,
                    [new(1, "visible narration", "00:00")], "visible final"));
            writer.AppendTurn(sourceId, "internal hidden wake", "visible wake answer", first,
                execution: new(first, null, null, IsAgentWake: true));
            selectedTurnId = writer.AppendTurn(sourceId, "selected prompt", "selected response", edited,
                execution: new(edited, first, null), replyTo: new(sourceId, old.TurnId, "old reply")).TurnId;
            writer.AppendTurn(sourceId, "future prompt", "future reply", later,
                execution: new(later, edited, null));
            writer.SwitchModel(sourceId, later);
            var queued = new StoredComposerPrompt(Guid.NewGuid(), sourceId, "source-only queue", later,
                RuntimeMode.ApprovalRequired, InteractionMode.Plan, 1);
            Assert.True(writer.TryQueueComposerPrompt(queued, promote: false));
            writer.WriteComposerDraft(sourceId, "original unsent draft");

            var fork = Assert.IsType<ThreadRecord>(writer.TryCreateComposerEditFork(
                sourceId, selectedTurnId, "selected prompt", "Edit fork"));
            forkId = fork.ThreadId;
            Assert.NotEqual(sourceId, forkId);
            Assert.Equal(new ThreadForkOrigin(sourceId, selectedTurnId), fork.ForkedFrom);
            Assert.Equal(edited, fork.Selection);
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        var original = reopened.GetThread(sourceId)!;
        var savedFork = reopened.GetThread(forkId)!;
        Assert.Equal(4, original.Turns.Count);
        Assert.Equal(RuntimeMode.FullAccess, original.RuntimeMode);
        Assert.Equal(later, original.Selection);
        Assert.Equal("original unsent draft", reopened.ReadComposerDraft(sourceId));
        Assert.Equal(sourceId, Assert.Single(reopened.ReadComposerQueue()).ThreadId);
        Assert.Equal(ThreadStatus.Idle, savedFork.Status);
        Assert.Equal(RuntimeMode.ApprovalRequired, savedFork.RuntimeMode);
        Assert.Null(savedFork.ImportedConversation);
        Assert.Equal("selected prompt", reopened.ReadComposerDraft(forkId));
        var draft = reopened.ReadFullComposerDraftState(forkId)!.Value;
        Assert.Null(draft.ReplyTurnId);
        Assert.Empty(draft.Attachments);
        Assert.Collection(savedFork.Turns,
            turn =>
            {
                Assert.NotEqual(original.Turns[0].TurnId, turn.TurnId);
                Assert.Equal("earlier user request\n\nearlier acknowledged guidance", turn.UserMessage);
                Assert.Equal("visible narration\n\nvisible final", turn.AssistantMarkdown);
                Assert.Empty(turn.Activities);
                Assert.Empty(turn.ReferencedFiles);
                Assert.Null(turn.Attachments);
                Assert.Null(turn.Execution);
                Assert.Null(turn.ReplyTo);
            },
            turn =>
            {
                Assert.Equal("", turn.UserMessage);
                Assert.Equal("visible wake answer", turn.AssistantMarkdown);
            });
        Assert.Single(reopened.GetEvents(forkId), item => item.EventType == "thread.forked");
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(savedFork.Turns, "private-scope", "private-group"));
    }

    [Fact]
    public void FirstPromptCanForkWithoutHistoryButStaleOrInboundTargetsCannotFork()
    {
        using var writer = new SqliteOrchestrationEngine(Path.Combine(_fixture.FullName, "threads.db"));
        var model = new ModelSelection("codex", ProviderDriverKind.Codex, "model", "");
        var source = writer.CreateThread("project", "Project", "Original", model);
        var first = writer.AppendTurn(source.ThreadId, "first prompt", "first answer", model);
        var inbound = writer.AppendTurn(source.ThreadId, "from another thread", "answer", model,
            execution: new(model, null, null, SenderThreadId: "other"));
        Assert.Null(writer.TryCreateComposerEditFork(source.ThreadId, inbound.TurnId, inbound.UserMessage, "Rejected"));
        Assert.Null(writer.TryCreateComposerEditFork(source.ThreadId, first.TurnId, "stale text", "Rejected"));
        Assert.Null(writer.TryCreateComposerEditFork("missing-thread", first.TurnId, first.UserMessage, "Rejected"));
        var fork = Assert.IsType<ThreadRecord>(writer.TryCreateComposerEditFork(
            source.ThreadId, first.TurnId, first.UserMessage, "First fork"));
        Assert.Empty(fork.Turns);
        Assert.Equal(first.UserMessage, writer.ReadComposerDraft(fork.ThreadId));
        writer.DeleteThread(source.ThreadId);
        Assert.Null(writer.TryCreateComposerEditFork(source.ThreadId, first.TurnId, first.UserMessage, "Rejected"));
        Assert.Equal(first.UserMessage, writer.ReadComposerDraft(fork.ThreadId));
    }

    [Fact]
    public void InheritedPromptsCannotForkAgainButFirstNewPromptIsEditableAfterReopening()
    {
        var database = Path.Combine(_fixture.FullName, "threads.db");
        var model = new ModelSelection("codex", ProviderDriverKind.Codex, "model", "");
        string responseForkId, editForkId, localId;
        using (var writer = new SqliteOrchestrationEngine(database))
        {
            var source = writer.CreateThread("project", "Project", "Source", model);
            var prior = writer.AppendTurn(source.ThreadId, "copied question", "earlier reply", model);
            var selected = writer.AppendTurn(source.ThreadId, "selected question", "later reply", model);
            responseForkId = writer.ForkThread(source.ThreadId, "Response fork", prior.TurnId).ThreadId;
            editForkId = Assert.IsType<ThreadRecord>(writer.TryCreateComposerEditFork(
                source.ThreadId, selected.TurnId, selected.UserMessage, "Prompt fork")).ThreadId;
            localId = writer.AppendTurn(responseForkId, "first local question", "new reply", model).TurnId;
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        foreach (var forkId in new[] { responseForkId, editForkId })
        {
            var inherited = reopened.GetThread(forkId)!.Turns[0];
            Assert.Equal("copied question", inherited.UserMessage);
            Assert.Null(reopened.TryCreateComposerEditFork(forkId, inherited.TurnId, inherited.UserMessage,
                "Inherited prompt must remain read only"));
        }
        var firstLocal = Assert.IsType<ThreadRecord>(reopened.TryCreateComposerEditFork(
            responseForkId, localId, "first local question", "Editable local prompt"));
        Assert.Equal("first local question", reopened.ReadComposerDraft(firstLocal.ThreadId));
        Assert.Equal("copied question", Assert.Single(firstLocal.Turns).UserMessage);
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
