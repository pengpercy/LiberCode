using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarSettledDropTests
{
    [Fact]
    public void RestoresAndReordersTheExactSettledOwnerOnlyAfterWholeLaneCas()
    {
        var fixture = Directory.CreateTempSubdirectory("sidebar-settled-drop-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "drop.db"));
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
            var model = new ModelSelection("inert", ProviderDriverKind.Codex, "fixture", "");
            var first = store.CreateThread("local", "Local", "First", model);
            var next = store.CreateThread("local", "Local", "Second", model);
            var settled = store.CreateThread("local", "Local", "Previously settled", model) with { IsSettled = true };
            var unrelated = store.CreateThread("other", "Other", "Unrelated", model);
            var firstState = new ThreadUiState(false, false, false, null, true, 10, null, null);
            var nextState = firstState with { SortIndex = 20 };
            var settledState = firstState with
            {
                IsSettled = true, SortIndex = 30, AutoSettleEnabled = false, Branch = "main",
                SettledAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
            };
            var unrelatedState = firstState with { SortIndex = 45 };
            store.WriteThreadUiStates([new(first.ThreadId, firstState), new(next.ThreadId, nextState),
                new(settled.ThreadId, settledState), new(unrelated.ThreadId, unrelatedState)]);
            store.WriteComposerDraft(settled.ThreadId, "leave draft untouched");
            SidebarPinDropState[] plan = [new(first, firstState, 20), new(next, nextState, 30), new(settled, settledState, 10)];

            peer.WriteThreadUiStates([new(next.ThreadId, nextState with { SortIndex = 24 })]);
            Assert.False(store.TryDropSettledSidebarThread(plan, settled.ThreadId));
            var afterConflict = peer.ReadThreadUiStates();
            Assert.Equal(settledState, afterConflict[settled.ThreadId]);
            Assert.Equal(firstState, afterConflict[first.ThreadId]);
            Assert.Equal(24, afterConflict[next.ThreadId].SortIndex);

            peer.WriteThreadUiStates([new(next.ThreadId, nextState),
                new(settled.ThreadId, settledState with { SettledAt = settledState.SettledAt?.AddDays(1) })]);
            Assert.False(store.TryDropSettledSidebarThread(plan, settled.ThreadId));
            Assert.Equal(firstState, peer.ReadThreadUiStates()[first.ThreadId]);

            peer.WriteThreadUiStates([new(settled.ThreadId, settledState)]);
            Assert.True(store.TryDropSettledSidebarThread(plan, settled.ThreadId));
            var applied = peer.ReadThreadUiStates();
            Assert.Equal(settledState with { IsSettled = false, SettledAt = null, SortIndex = 10 }, applied[settled.ThreadId]);
            Assert.Equal(firstState with { SortIndex = 20 }, applied[first.ThreadId]);
            Assert.Equal(nextState with { SortIndex = 30 }, applied[next.ThreadId]);
            Assert.Equal(unrelatedState, applied[unrelated.ThreadId]);
            Assert.Equal("leave draft untouched", peer.ReadComposerDraft(settled.ThreadId));
            Assert.False(store.TryDropSettledSidebarThread(plan, settled.ThreadId));
        }
        finally { fixture.Delete(recursive: true); }
    }
}
