using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarActiveSettledDropTests
{
    [Fact]
    public void SettlesBetweenExactPeersOnlyAfterWholeShelfAndOrderCas()
    {
        const string project = "local", orderKey = "sidebar.manualSettledOrder:local";
        var fixture = Directory.CreateTempSubdirectory("sidebar-active-settled-drop-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "drop.db"));
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
            var model = new ModelSelection("inert", ProviderDriverKind.Codex, "fixture", "");
            var active = store.CreateThread(project, "Local", "Active source", model);
            var s1 = store.CreateThread(project, "Local", "Settled one", model) with { IsSettled = true };
            var s2 = store.CreateThread(project, "Local", "Settled two", model) with { IsSettled = true };
            var outsider = store.CreateThread(project, "Local", "Unrelated active", model);
            var time = new DateTimeOffset(2026, 1, 3, 12, 0, 0, TimeSpan.Zero);
            var activeState = new ThreadUiState(false, false, false, null, false, 10, "kept", null);
            var s1State = activeState with { IsSettled = true, SortIndex = 20, SettledAt = time.AddDays(-2) };
            var s2State = s1State with { SortIndex = 30, SettledAt = time.AddDays(-1) };
            var outsideState = activeState with { SortIndex = 40 };
            store.WriteThreadUiStates([new(active.ThreadId, activeState), new(s1.ThreadId, s1State),
                new(s2.ThreadId, s2State), new(outsider.ThreadId, outsideState)]);
            const string body = "Retain the source draft";
            store.WriteComposerDraft(active.ThreadId, body);
            var expected = string.Join('\n', s1.ThreadId, s2.ThreadId);
            string[] order = [s1.ThreadId, active.ThreadId, s2.ThreadId];
            store.WriteSetting(orderKey, expected);
            SidebarPinDropState[] plan = [new(s1, s1State, 20), new(active, activeState, 10), new(s2, s2State, 30)];

            // Independent peer changes the persisted order, even though the
            // projected thread states themselves still compare equal.
            var staleOrder = string.Join('\n', s2.ThreadId, s1.ThreadId);
            peer.WriteSetting(orderKey, staleOrder);
            Reject(staleOrder, activeState);
            peer.WriteSetting(orderKey, expected);

            // Whole shelf membership, not just submitted rows, owns a drop.
            var joined = outsideState with { IsSettled = true, SettledAt = time };
            peer.WriteThreadUiStates([new(outsider.ThreadId, joined)]);
            Reject(expected, activeState);
            Assert.Equal(joined, peer.ReadThreadUiStates()[outsider.ThreadId]);
            peer.WriteThreadUiStates([new(outsider.ThreadId, outsideState)]);

            var redated = s2State with { SettledAt = time.AddMinutes(-5) };
            peer.WriteThreadUiStates([new(s2.ThreadId, redated)]);
            Reject(expected, activeState);
            Assert.Equal(redated, peer.ReadThreadUiStates()[s2.ThreadId]);
            peer.WriteThreadUiStates([new(s2.ThreadId, s2State)]);

            var pinnedSource = activeState with { IsPinned = true };
            peer.WriteThreadUiStates([new(active.ThreadId, pinnedSource)]);
            Reject(expected, pinnedSource);
            peer.WriteThreadUiStates([new(active.ThreadId, activeState)]);

            Assert.True(Drop());
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
            var applied = reopened.ReadThreadUiStates();
            Assert.Equal(activeState with { IsSettled = true, SettledAt = time }, applied[active.ThreadId]);
            Assert.Equal(s1State, applied[s1.ThreadId]);
            Assert.Equal(s2State, applied[s2.ThreadId]);
            Assert.Equal(outsideState, applied[outsider.ThreadId]);
            Assert.Equal(order, reopened.ReadSetting(orderKey)!.Split('\n'));
            Assert.Equal(body, reopened.ReadComposerDraft(active.ThreadId));
            Assert.False(Drop());
            Assert.Equal(order, reopened.ReadSetting(orderKey)!.Split('\n'));

            bool Drop() => store.TryDropActiveIntoSettled(plan, active.ThreadId, expected, order, time);
            void Reject(string retainedOrder, ThreadUiState retainedSource)
            {
                Assert.False(Drop());
                Assert.Equal(retainedOrder, peer.ReadSetting(orderKey));
                Assert.Equal(retainedSource, peer.ReadThreadUiStates()[active.ThreadId]);
                Assert.Equal(body, peer.ReadComposerDraft(active.ThreadId));
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
