using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalSideChatModelTests
{
    [Fact]
    public void PersistsOnlyTheExactSideOwnerAndRejectsAStaleExpectedSelection()
    {
        var root = Directory.CreateTempSubdirectory("lc-side-model-core-");
        try
        {
            var db = Path.Combine(root.FullName, "settings.db");
            using var first = new SqliteOrchestrationEngine(db);
            var a = new ModelSelection("local", ProviderDriverKind.Codex, "a", "low");
            var b = a with { ModelId = "b", Effort = "high" };
            var parent = first.CreateThread("p", "Local", "Owner", a, RuntimeMode.ApprovalRequired);
            var other = first.CreateThread("p", "Local", "Other", a);
            var child = first.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Child", a,
                parent.RuntimeMode, parent.InteractionMode)!;
            first.WriteComposerDraft(parent.ThreadId, "parent");
            first.WriteComposerDraft(child.ThreadId, "side");
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Assert.Null(first.TryCommitLocalSideChatModel(other.ThreadId, "p", child.ThreadId, a, b));
            Assert.Null(first.TryCommitLocalSideChatModel(parent.ThreadId, "p", child.ThreadId, a, b with { InstanceId = "elsewhere" }));
            Assert.Equal(b, first.TryCommitLocalSideChatModel(parent.ThreadId, "p", child.ThreadId, a, b)?.Selection);
            Assert.Null(peer.TryCommitLocalSideChatModel(parent.ThreadId, "p", child.ThreadId, a, a with { Effort = "high" }));
            Assert.Equal(b, peer.GetThread(child.ThreadId)!.Selection);
            Assert.Equal(a, peer.GetThread(parent.ThreadId)!.Selection);
            Assert.Equal(a, peer.GetThread(other.ThreadId)!.Selection);
            Assert.Equal(parent.RuntimeMode, peer.GetThread(child.ThreadId)!.RuntimeMode);
            Assert.Equal("parent", peer.ReadComposerDraft(parent.ThreadId));
            Assert.Equal("side", peer.ReadComposerDraft(child.ThreadId));

            Assert.True(peer.TryWritePendingComposerModel(child.ThreadId, b, b with { InstanceId = "pending" }));
            Assert.Null(first.TryCommitLocalSideChatModel(parent.ThreadId, "p", child.ThreadId, b, a));
            Assert.Equal("pending", peer.ReadPendingComposerModel(child.ThreadId, b)?.InstanceId);
            peer.ClearPendingComposerModel(child.ThreadId, b);
            var ui = peer.ReadThreadUiStates().GetValueOrDefault(child.ThreadId) ?? new(false, false, false, null, true, null, null, null);
            peer.WriteThreadUiStates([KeyValuePair.Create(child.ThreadId, ui with { IsArchived = true })]);
            Assert.Null(first.TryCommitLocalSideChatModel(parent.ThreadId, "p", child.ThreadId, b, a));
            Assert.Equal(b, peer.GetThread(child.ThreadId)!.Selection);
        }
        finally { root.Delete(recursive: true); }
    }
}
