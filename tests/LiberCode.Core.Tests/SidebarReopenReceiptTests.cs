using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarReopenReceiptTests
{
    private const string EventType = "thread.reopened_locally";
    private static readonly DateTimeOffset PriorSettlement = new(2026, 12, 21, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReopenedAt = PriorSettlement.AddMinutes(30).AddTicks(1234);
    private static readonly ModelSelection Selection = new("inert", ProviderDriverKind.Codex, "fixture", "");
    private static readonly ThreadUiState Settled = new(false, true, false, null, false, 17, "main", null)
    {
        SettledAt = PriorSettlement
    };
    private static readonly ThreadUiState Active = Settled with { IsSettled = false, SettledAt = null };

    [Fact]
    public void ExplicitReopenPreservesPeerEditsAndSurvivesFreshOpen()
    {
        var directory = Directory.CreateTempSubdirectory("sidebar-reopen-receipt-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            string id, neighborId;
            var peerEdit = Settled with { SortIndex = 19, Branch = "feature" };
            var neighborState = Active with { IsPinned = true, SortIndex = 30 };
            using (var owner = new SqliteOrchestrationEngine(path))
            {
                var source = CreateSettled(owner);
                id = source.ThreadId;
                neighborId = owner.CreateThread("local", "Local project", "Neighbor", Selection).ThreadId;
                owner.WriteThreadUiStates([new(neighborId, neighborState)]);
                owner.WriteComposerDraft(id, "keep my draft");
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                Assert.Null(peer.ReadSidebarReopenedAt(id));
                peer.WriteThreadUiStates([new(id, peerEdit)]);

                Assert.True(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
                Assert.Equal(peerEdit with { IsSettled = false, SettledAt = null }, peer.ReadThreadUiStates()[id]);
                Assert.False(peer.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt.AddSeconds(1)));
                Assert.Equal(ReopenedAt, peer.ReadSidebarReopenedAt(id));
                Assert.Single(peer.GetEvents(id), row => row.EventType == EventType);
            }

            using var freshlyOpened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Equal(ReopenedAt, freshlyOpened.ReadSidebarReopenedAt(id));
            Assert.Null(freshlyOpened.ReadSidebarReopenedAt(neighborId));
            Assert.Equal(neighborState, freshlyOpened.ReadThreadUiStates()[neighborId]);
            Assert.Equal("keep my draft", freshlyOpened.ReadComposerDraft(id));

            freshlyOpened.WriteThreadUiStates([new(id, Active with { SortIndex = 41 })]);
            Assert.Equal(ReopenedAt, freshlyOpened.ReadSidebarReopenedAt(id));
            freshlyOpened.DeleteThread(id);
            Assert.Null(freshlyOpened.ReadSidebarReopenedAt(id));
            Assert.DoesNotContain(freshlyOpened.GetEvents(id), row => row.EventType == EventType);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ReopenRefusesStaleSettlementAndDoesNotRecordLegacyTransitions()
    {
        var directory = Directory.CreateTempSubdirectory("sidebar-reopen-stale-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var source = CreateSettled(owner);
            var id = source.ThreadId;
            var resettled = Settled with { SettledAt = PriorSettlement.AddMinutes(10) };

            peer.WriteThreadUiStates([new(id, resettled)]);
            Assert.False(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Equal(resettled, peer.ReadThreadUiStates()[id]);
            Assert.Null(peer.ReadSidebarReopenedAt(id));

            peer.WriteThreadUiStates([new(id, Settled with { SettledAt = null })]);
            Assert.False(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.True(peer.ReadThreadUiStates()[id].IsSettled);
            peer.WriteThreadUiStates([new(id, Active)]);
            Assert.False(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Null(peer.ReadSidebarReopenedAt(id));
            Assert.DoesNotContain(peer.GetEvents(id), row => row.EventType == EventType);

            peer.DeleteThread(id);
            Assert.False(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Null(peer.ReadSidebarReopenedAt(id));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("snoozed")]
    [InlineData("pinned")]
    public void IneligiblePeerStateCannotBeReopenedFromStaleSidebarRow(string change)
    {
        var directory = Directory.CreateTempSubdirectory("sidebar-reopen-ineligible-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var source = CreateSettled(owner);
            var id = source.ThreadId;
            var ineligible = change switch
            {
                "archived" => Settled with { IsArchived = true },
                "snoozed" => Settled with { SnoozedUntil = ReopenedAt.AddDays(1) },
                "pinned" => Settled with { IsPinned = true },
                _ => throw new ArgumentOutOfRangeException(nameof(change))
            };
            peer.WriteThreadUiStates([new(id, ineligible)]);

            Assert.False(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Equal(ineligible, owner.ReadThreadUiStates()[id]);
            Assert.Null(owner.ReadSidebarReopenedAt(id));
            Assert.DoesNotContain(owner.GetEvents(id), row => row.EventType == EventType);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void FailedReceiptInsertRollsBackSidebarReopen()
    {
        var directory = Directory.CreateTempSubdirectory("sidebar-reopen-rollback-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var source = CreateSettled(owner);
            var id = source.ThreadId;
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_sidebar_reopen_receipt BEFORE INSERT ON events
                WHEN NEW.event_type = 'thread.reopened_locally'
                BEGIN SELECT RAISE(FAIL, 'fixture rejects sidebar reopen receipt'); END;
                """;
            command.ExecuteNonQuery();

            var failure = Assert.Throws<SqliteException>(() =>
                owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Contains("fixture rejects sidebar reopen receipt", failure.Message);
            Assert.Equal(Settled, peer.ReadThreadUiStates()[id]);
            Assert.Null(peer.ReadSidebarReopenedAt(id));
            Assert.DoesNotContain(peer.GetEvents(id), row => row.EventType == EventType);

            command.CommandText = "DROP TRIGGER fail_sidebar_reopen_receipt;";
            command.ExecuteNonQuery();
            Assert.True(owner.TryReopenSidebarThread(source, PriorSettlement, ReopenedAt));
            Assert.Equal(Active, peer.ReadThreadUiStates()[id]);
            Assert.Equal(ReopenedAt, peer.ReadSidebarReopenedAt(id));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ReopenUsesLatestTurnIdentityRatherThanTheWarmViewCompletionClock()
    {
        var directory = Directory.CreateTempSubdirectory("sidebar-reopen-turn-identity-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var id = CreateSettled(owner).ThreadId;
            owner.AppendTurn(id, "Initial prompt", "Initial reply", Selection);
            var stale = owner.GetThread(id)! with { IsSettled = true };
            peer.AppendTurn(id, "Another prompt", "Another reply", Selection);
            var persisted = peer.GetThread(id)!;
            var warm = persisted with { IsSettled = true, LastActivityAt = persisted.LastActivityAt!.Value.AddTicks(-1) };

            Assert.False(owner.TryReopenSidebarThread(stale, PriorSettlement, ReopenedAt));
            Assert.Null(peer.ReadSidebarReopenedAt(id));
            Assert.True(owner.TryReopenSidebarThread(warm, PriorSettlement, ReopenedAt));
            Assert.Equal(ReopenedAt, peer.ReadSidebarReopenedAt(id));
            Assert.Equal(persisted.Turns.Select(t => t.TurnId), peer.GetThread(id)!.Turns.Select(t => t.TurnId));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static ThreadRecord CreateSettled(SqliteOrchestrationEngine store)
    {
        var source = store.CreateThread("local", "Local project", "Settled conversation", Selection)
            with { IsSettled = true };
        store.WriteThreadUiStates([new(source.ThreadId, Settled)]);
        return source;
    }
}
