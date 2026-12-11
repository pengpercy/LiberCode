using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerModelDraftTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-model-draft-");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_folder.FullName, "project.db"));

    [Fact]
    public void CrossInstancePickReopensAsUnsentAndCommitsOnlyWhenApplied()
    {
        ModelSelection stored = new("one", ProviderDriverKind.Claude, "sonnet", "high");
        ModelSelection pick = new("two", ProviderDriverKind.Codex, "gpt-5.5", "xhigh", "priority");
        string id;
        using (var engine = Open())
        {
            var thread = engine.CreateThread("project", "Project", "Thread", stored, RuntimeMode.ApprovalRequired);
            id = thread.ThreadId;
            engine.WriteComposerDraft(id, "draft body");
            Assert.True(engine.TryWritePendingComposerModel(id, stored, pick));
            Assert.Equal(stored, engine.GetThread(id)!.Selection);
        }

        using var reopened = Open();
        Assert.Equal(pick, reopened.ReadPendingComposerModel(id, stored));
        Assert.Equal(stored, reopened.GetThread(id)!.Selection);
        Assert.Equal(RuntimeMode.ApprovalRequired, reopened.GetThread(id)!.RuntimeMode);
        Assert.Equal("draft body", reopened.ReadComposerDraft(id));
        Assert.Empty(reopened.GetThread(id)!.Turns);
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Equal(pick, reopened.TryCommitComposerModel(id, stored, pick)!.Selection);
        Assert.Null(reopened.ReadPendingComposerModel(id, stored));
        // Switching back later must not resurrect a consumed pick.
        reopened.SwitchModel(id, stored);
        Assert.Null(reopened.ReadPendingComposerModel(id, stored));
    }

    [Fact]
    public void LaterChoicesAndDeletedConversationsRejectStaleWrites()
    {
        ModelSelection original = new("one", ProviderDriverKind.Claude, "sonnet", "high");
        ModelSelection newer = original with { Effort = "max" };
        ModelSelection staged = new("another", ProviderDriverKind.Claude, "opus", "max");
        using var first = Open();
        using var second = Open();
        var id = first.CreateThread("p", "P", "T", original).ThreadId;
        var other = first.CreateThread("other", "Other", "T", original).ThreadId;
        Assert.True(first.TryWritePendingComposerModel(id, original, staged));
        Assert.True(first.TryWritePendingComposerModel(other, original, staged));
        Assert.False(first.TryWritePendingComposerModel(id, original, newer));

        first.SwitchModel(id, newer);
        Assert.False(second.TryWritePendingComposerModel(id, original, staged));
        Assert.Null(second.TryCommitComposerModel(id, original, staged));
        Assert.True(second.TryWritePendingComposerModel(id, newer, staged));
        first.ClearPendingComposerModel(id, original);
        Assert.Equal(staged, first.ReadPendingComposerModel(id, newer));
        first.ClearPendingComposerModel(id, newer);
        Assert.Null(first.ReadPendingComposerModel(id, newer));
        Assert.Equal(staged, first.ReadPendingComposerModel(other, original));
        first.DeleteProject("other");
        Assert.False(second.TryWritePendingComposerModel(other, original, staged));
        Assert.Null(first.ReadPendingComposerModel(other, original));

        Assert.True(first.TryWritePendingComposerModel(id, newer, staged));
        first.DeleteThread(id);
        Assert.False(second.TryWritePendingComposerModel(id, newer, staged));
        Assert.Null(first.ReadPendingComposerModel(id, newer));
    }

    [Fact]
    public void EnqueueDoesNotReplaceTheLiveSelectionAndClaimDoesNotConsumeADifferentDraft()
    {
        ModelSelection committed = new("one", ProviderDriverKind.Claude, "sonnet", "high");
        ModelSelection queued = new("two", ProviderDriverKind.Codex, "gpt-5.5", "medium");
        ModelSelection newer = new("three", ProviderDriverKind.Claude, "opus", "max");
        using var engine = Open();
        string id = engine.CreateThread("p", "P", "T", committed).ThreadId;
        StoredComposerPrompt Receipt(ModelSelection selection) => new(Guid.NewGuid(), id, "Prompt",
            selection, null, null, 0, Attachments: []);

        var first = Receipt(queued);
        Assert.True(engine.TryWritePendingComposerModel(id, committed, queued));
        Assert.True(engine.TryQueueComposerPrompt(first, promote: false));
        Assert.False(engine.TryQueueComposerPrompt(first, promote: false));
        Assert.Equal(committed, engine.GetThread(id)!.Selection);
        Assert.True(engine.TryWritePendingComposerModel(id, committed, newer));

        using var reopened = Open();
        Assert.True(reopened.TryClaimComposerPromptAndApplyStagedModel(id, first.Id, out var changed));
        Assert.Null(changed);
        Assert.Equal(committed, reopened.GetThread(id)!.Selection);
        Assert.Equal(newer, reopened.ReadPendingComposerModel(id, committed));
        Assert.False(reopened.TryClaimComposerPromptAndApplyStagedModel(id, first.Id, out _));

        var second = Receipt(newer);
        Assert.True(reopened.TryQueueComposerPrompt(second, promote: false));
        Assert.Equal(ComposerQueueClaim.BlockedByPriorClaim,
            reopened.ClaimComposerPromptAndApplyStagedModel(id, second.Id, out changed));
        Assert.Null(changed);
        Assert.Equal(newer, reopened.ReadPendingComposerModel(id, committed));

        // The first reservation never dispatched in this fixture. Explicitly
        // retire it before allowing the next queued prompt to own the thread.
        Assert.True(reopened.RemoveComposerPrompt(id, first.Id));
        Assert.False(reopened.TryQueueComposerPrompt(first, promote: false));
        Assert.True(reopened.TryClaimComposerPromptAndApplyStagedModel(id, second.Id, out changed));
        Assert.Equal(newer, changed!.Selection);
        Assert.Null(reopened.ReadPendingComposerModel(id, committed));
        Assert.Empty(reopened.GetThread(id)!.Turns);
    }

    [Fact]
    public void EditingOneQueuedRouteCannotApplyACoincidingPendingComposerSelection()
    {
        var committed = new ModelSelection("existing", ProviderDriverKind.Claude, "sonnet", "");
        var original = new ModelSelection("original", ProviderDriverKind.Codex, "original-model", "");
        var edited = new ModelSelection("edited", ProviderDriverKind.Codex, "edited-model", "medium", "fast");
        using var engine = Open();
        var threadId = engine.CreateThread("p", "Fixture", "Queue ownership", committed).ThreadId;
        Assert.True(engine.TryQueueComposerPrompt(new(Guid.NewGuid(), threadId, "Old text", original,
            RuntimeMode.ApprovalRequired, InteractionMode.Default, 0, Attachments: []), promote: false));
        var stale = Assert.Single(engine.ReadComposerQueue());
        Assert.True(engine.TryWritePendingComposerModel(threadId, committed, edited));
        Assert.True(engine.TryEditComposerPrompt(stale, "Edited text", edited));

        using var reopened = Open();
        Assert.Equal(ComposerQueueClaim.ChangedSinceSnapshot,
            reopened.ClaimComposerPromptAndApplyStagedModel(stale, out var changed));
        Assert.Null(changed);
        var current = Assert.Single(reopened.ReadComposerQueue());
        Assert.False(current.Claimed);
        Assert.Equal(edited, current.Selection);
        Assert.Equal(ComposerQueueClaim.Claimed, reopened.ClaimComposerPromptAndApplyStagedModel(current, out changed));
        Assert.Null(changed);
        Assert.Equal(committed, reopened.GetThread(threadId)!.Selection);
        Assert.Equal(edited, reopened.ReadPendingComposerModel(threadId, committed));
        Assert.Empty(reopened.GetThread(threadId)!.Turns);
    }

    [Theory]
    [InlineData(ProviderDriverKind.Codex, true)]
    [InlineData(ProviderDriverKind.Claude, true)]
    [InlineData(ProviderDriverKind.Cursor, true)]
    [InlineData(ProviderDriverKind.Pi, true)]
    [InlineData(ProviderDriverKind.OpenCode, true)]
    [InlineData(ProviderDriverKind.AcpRegistry, true)]
    [InlineData(ProviderDriverKind.Muse, true)]
    [InlineData(ProviderDriverKind.Antigravity, false)]
    [InlineData(ProviderDriverKind.Grok, false)]
    [InlineData(ProviderDriverKind.Kiro, false)]
    [InlineData(ProviderDriverKind.Fx, false)]
    public void OnlyKnownHandoffAdaptersCanCrossAnAttachedRuntime(ProviderDriverKind driver, bool allows)
    {
        var running = new ModelSelection("existing", driver, "model", "");
        Assert.True(ComposerProviderLock.Allows(running, "existing", driver));
        Assert.Equal(allows, ComposerProviderLock.Allows(running, "different-account", driver));
        Assert.Equal(allows, ComposerProviderLock.Allows(running, "next", ProviderDriverKind.Codex));
        Assert.True(ComposerProviderLock.Allows(null, "next", ProviderDriverKind.Codex));
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
