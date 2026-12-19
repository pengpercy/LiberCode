using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarUnpinUndoPersistenceTests
{
    [Fact]
    public void FirstUnpinCannotRestoreOrRetireASecondExactUnpin()
    {
        var dir = Directory.CreateTempSubdirectory("lc-unpin-receipt-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var model = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
            var thread = owner.CreateThread("fixture", "Fixture", "Primary", model) with { IsPinned = true };
            var other = owner.CreateThread("fixture", "Fixture", "Neighbor", model);
            var pinned = new ThreadUiState(true, false, false, null, false, 17, null, null);
            var neighbor = new ThreadUiState(false, false, false, null, false, 23, null, null);
            owner.WriteThreadUiStates([new(thread.ThreadId, pinned), new(other.ThreadId, neighbor)]);
            owner.WriteComposerDraft(other.ThreadId, "Neighbor draft");
            var first = Assert.IsType<SidebarUnpinUndoReceipt>(owner.TryUnpinSidebarThreadWithUndo(thread, pinned));
            Assert.Equal(pinned with { IsPinned = false }, peer.ReadThreadUiStates()[thread.ThreadId]);
            peer.WriteThreadUiStates([new(thread.ThreadId, pinned)]);
            var second = Assert.IsType<SidebarUnpinUndoReceipt>(peer.TryUnpinSidebarThreadWithUndo(thread, pinned));
            Assert.Equal(first.Unpinned, second.Unpinned);
            Assert.Null(owner.TryUndoSidebarUnpin(first));
            Assert.Equal(second.Unpinned, owner.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Equal(pinned, peer.TryUndoSidebarUnpin(second));
            Assert.Null(owner.TryUndoSidebarUnpin(second));
            Assert.Equal(pinned, peer.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Equal(neighbor, peer.ReadThreadUiStates()[other.ThreadId]);
            Assert.Equal("Neighbor draft", peer.ReadComposerDraft(other.ThreadId));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }
}
