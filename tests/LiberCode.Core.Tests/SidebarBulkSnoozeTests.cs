using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarBulkSnoozeTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("lc-sidebar-snooze-");
    private string Db => Path.Combine(_fixture.FullName, "workspace.sqlite");
    private static readonly DateTimeOffset Prior = new(2099, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Next = new(2099, 1, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly ThreadUiState Awake = new(false, false, false, null, false, 4, "topic", "/local/checkout");
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "fixture", "");

    // Frozen useThreadListActions.test.ts:645, both authored ISO timestamps.
    [Fact]
    public void UndoRestoresThePriorDeadlineAndUnsnoozesOnlyTheFreshRowOnce()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        var resnoozed = Add(store, "already-snoozed", Awake with { SnoozedUntil = Prior });
        var fresh = Add(store, "fresh", Awake);
        var other = Add(store, "untouched", Awake with { IsPinned = true });
        store.WriteComposerDraft(fresh.ThreadId, "unsent");
        Scalar("UPDATE thread_ui_state SET snoozed_until='2099-01-01T08:00:00.000Z' WHERE snoozed_until IS NOT NULL;");
        var claims = store.SnoozeSidebarThreads([resnoozed, fresh, fresh], Next);
        Assert.Equal(2, claims.Count);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Db);
        var applied = peer.ReadThreadUiStates();
        Assert.Equal(Awake with { SnoozedUntil = Next }, applied[resnoozed.ThreadId]);
        Assert.Equal(Awake with { SnoozedUntil = Next }, applied[fresh.ThreadId]);
        Assert.Equal(other.State, applied[other.ThreadId]);
        Assert.Equal(2, store.UndoSidebarSnooze(claims).Restored.Count);
        Assert.Empty(store.UndoSidebarSnooze(claims).Restored);
        using var reopened = new SqliteOrchestrationEngine(Db);
        var after = reopened.ReadThreadUiStates();
        Assert.Equal(resnoozed.State, after[resnoozed.ThreadId]);
        Assert.Equal(fresh.State, after[fresh.ThreadId]);
        Assert.Equal(other.State, after[other.ThreadId]);
        Assert.Equal("unsent", reopened.ReadComposerDraft(fresh.ThreadId));
        Assert.Equal("2099-01-01T08:00:00.000Z", Scalar("SELECT snoozed_until FROM thread_ui_state WHERE snoozed_until IS NOT NULL;"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
    }

    [Fact]
    public void PeerArchiveRescheduleAndABAOnlyRetireTheirOwnClaims()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Db);
        var unchanged = Add(store, "still ours", null);
        var aba = Add(store, "ABA", Awake);
        var other = Add(store, "rescheduled", Awake);
        var archived = Add(store, "archived", Awake);
        var removed = Add(store, "removed", Awake);
        var same = Add(store, "same timestamp", Awake);
        var claims = store.SnoozeSidebarThreads([unchanged, aba, other, archived, removed, same], Next);
        Assert.Equal(6, claims.Count);
        var rescheduled = Awake with { SnoozedUntil = Next.AddDays(1), SortIndex = 10 };
        var scheduled = Awake with { SnoozedUntil = Next };
        peer.WriteThreadUiStates([new(aba.ThreadId, Awake), new(other.ThreadId, rescheduled), new(same.ThreadId, scheduled)]);
        peer.WriteThreadUiStates([new(aba.ThreadId, scheduled)]);
        var hidden = scheduled with { IsArchived = true };
        var token = Assert.IsType<string>(peer.TryArchiveSidebarThreadUiState(archived.ThreadId, "p", hidden));
        peer.DeleteThread(removed.ThreadId);
        var undo = store.UndoSidebarSnooze(claims);
        Assert.Equal(unchanged, Assert.Single(undo.Restored));
        Assert.Equal(new KeyValuePair<string, DateTimeOffset?>(other.ThreadId, rescheduled.SnoozedUntil),
            Assert.Single(undo.PeerDeadlines));
        var after = peer.ReadThreadUiStates();
        Assert.DoesNotContain(unchanged.ThreadId, after.Keys);
        Assert.DoesNotContain(removed.ThreadId, after.Keys);
        Assert.Equal(scheduled, after[aba.ThreadId]);
        Assert.Equal(scheduled, after[same.ThreadId]);
        Assert.Equal(rescheduled, after[other.ThreadId]);
        Assert.Equal(hidden, after[archived.ThreadId]);
        Assert.True(peer.TryUndoSidebarThreadArchive(archived.ThreadId, "p", hidden, token));
        Assert.Empty(store.UndoSidebarSnooze(claims).Restored);
    }

    [Fact]
    public void ReplaceWithoutRecursiveTriggersRetiresOnlyTheReplacedRowsClaim()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        var first = Add(store, "replaced", Awake);
        var last = Add(store, "untouched", Awake with { SortIndex = 7 });
        var claims = store.SnoozeSidebarThreads([first, last], Next);
        Assert.Equal(2, claims.Count);
        Scalar("""
            PRAGMA recursive_triggers = OFF;
            INSERT OR REPLACE INTO thread_ui_state SELECT * FROM thread_ui_state WHERE sort_index = 4;
            """);
        Assert.Equal(1L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
        Assert.Equal(last, Assert.Single(store.UndoSidebarSnooze(claims).Restored));
        Assert.Equal(Awake with { SnoozedUntil = Next }, store.ReadThreadUiStates()[first.ThreadId]);
        Assert.Equal(last.State, store.ReadThreadUiStates()[last.ThreadId]);
    }

    [Fact]
    public void AStaleMenuCannotOverwriteANewerDeadlinePreferenceOrOwner()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Db);
        var first = Add(store, "later deadline", Awake);
        var second = Add(store, "new preference", Awake);
        var third = Add(store, "moved", null);
        var nowAsleep = Awake with { SnoozedUntil = Prior };
        var reordered = Awake with { SortIndex = 37 };
        peer.WriteThreadUiStates([new(first.ThreadId, nowAsleep), new(second.ThreadId, reordered)]);
        Assert.Empty(store.SnoozeSidebarThreads([first, second, third with { ProjectId = "elsewhere" }], Next));
        Assert.Equal(nowAsleep, peer.ReadThreadUiStates()[first.ThreadId]);
        Assert.Equal(reordered, peer.ReadThreadUiStates()[second.ThreadId]);
        Assert.DoesNotContain(third.ThreadId, peer.ReadThreadUiStates().Keys);
        peer.WriteSetting("project.settings:p", """{"remoteHost":"elsewhere"}""");
        Assert.Empty(store.SnoozeSidebarThreads([third], Next));
    }

    [Fact]
    public void ExpiredPriorWakeStaysAwakeAndTimerExpiryCannotBeUndone()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        var a = Add(store, "prior", Awake with { SnoozedUntil = Prior });
        var b = Add(store, "fresh", Awake);
        var claims = store.SnoozeSidebarThreads([a, b], Next);
        Assert.Equal(2, store.UndoSidebarSnooze(claims, new Clock(Prior)).Restored.Count);
        Assert.Equal(Awake, store.ReadThreadUiStates()[a.ThreadId]);
        var again = store.SnoozeSidebarThreads([a with { State = Awake }, b], Next);
        Assert.Equal(2, store.ExpireThreadSnoozes(Next));
        Assert.Empty(store.UndoSidebarSnooze(again).Restored);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
    }

    [Fact]
    public void NoOpCannotAcquireOrTransferAnEarlierClaimAndFailedBatchRollsBack()
    {
        using var store = new SqliteOrchestrationEngine(Db);
        var a = Add(store, "one", Awake);
        var b = Add(store, "two", Awake);
        var original = Assert.Single(store.SnoozeSidebarThreads([a], Next));
        Assert.Empty(store.SnoozeSidebarThreads([original.Applied], Next));
        var newer = store.SnoozeSidebarThreads([original.Applied], Prior);
        Assert.Single(newer);
        Assert.Empty(store.UndoSidebarSnooze([original]).Restored);
        Assert.Single(store.UndoSidebarSnooze(newer).Restored);
        Assert.Empty(store.UndoSidebarSnooze([original]).Restored);
        Assert.Equal(Next, store.ReadThreadUiStates()[a.ThreadId].SnoozedUntil);
        Scalar("""
            CREATE TRIGGER deny_second_claim BEFORE INSERT ON sidebar_snooze_claims
            WHEN (SELECT COUNT(*) FROM sidebar_snooze_claims) = 1
            BEGIN SELECT RAISE(ABORT,'fixture-only denial'); END;
            """);
        Assert.Throws<SqliteException>(() => store.SnoozeSidebarThreads([original.Applied, b], Prior));
        Assert.Equal(Next, store.ReadThreadUiStates()[a.ThreadId].SnoozedUntil);
        Assert.Equal(Awake, store.ReadThreadUiStates()[b.ThreadId]);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
    }

    [Fact]
    public void MatchingOldDesktopReceiptIsRepairedOnlyByTheDesktopAndDoesNotDisturbOtherRows()
    {
        SidebarSnoozeTarget selected;
        SidebarSnoozeTarget archived;
        string archiveToken;
        using (var seed = new SqliteOrchestrationEngine(Db))
        {
            selected = Add(seed, "first", Awake with { SnoozedUntil = Prior });
            archived = Add(seed, "archived", Awake);
            archiveToken = Assert.IsType<string>(seed.TryArchiveSidebarThreadUiState(archived.ThreadId,
                "p", Awake with { IsArchived = true }));
            seed.WriteComposerDraft(selected.ThreadId, "draft");
            // Construct the immediately preceding v1 schema only in this fresh fixture.
            Scalar("""
                DROP TRIGGER sidebar_snooze_claim_insert;
                DROP TRIGGER sidebar_snooze_claim_update;
                DROP TRIGGER sidebar_snooze_claim_delete;
                DROP TABLE sidebar_snooze_claims;
                """);
            var cookie = Convert.ToInt64(Scalar("PRAGMA schema_version;"), CultureInfo.InvariantCulture);
            seed.WriteSetting("storage.desktop-initialization", FormattableString.Invariant($"12:{cookie}"));
        }

        const string count = "SELECT count(*) FROM sqlite_schema WHERE name IN " +
            "('sidebar_snooze_claims','sidebar_snooze_claim_insert','sidebar_snooze_claim_update','sidebar_snooze_claim_delete');";
        Assert.Equal(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.ReadSchemaPreflight(Db).Status);
        using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(Db))
        {
            Assert.Equal("draft", worker.ReadComposerDraft(selected.ThreadId));
            Assert.Equal(0L, Scalar(count));
        }
        using (var desktop = new SqliteOrchestrationEngine(Db))
        {
            Assert.Equal(4L, Scalar(count));
            Assert.Equal(selected.State, desktop.ReadThreadUiStates()[selected.ThreadId]);
            Assert.True(desktop.TryUndoSidebarThreadArchive(archived.ThreadId, "p", Awake with { IsArchived = true }, archiveToken));
            var batch = desktop.SnoozeSidebarThreads([selected], Next);
            Assert.Single(batch);
            Assert.Single(desktop.UndoSidebarSnooze(batch).Restored);
        }
        using var reopened = new SqliteOrchestrationEngine(Db);
        Assert.Equal("draft", reopened.ReadComposerDraft(selected.ThreadId));
        Assert.Equal(selected.State, reopened.ReadThreadUiStates()[selected.ThreadId]);
        Assert.Equal(Awake, reopened.ReadThreadUiStates()[archived.ThreadId]);
        Assert.Equal("ok", Scalar("PRAGMA integrity_check;"));
    }

    [Theory]
    [InlineData(null, "0:30")]
    [InlineData("0:60", "0:120")]
    public void SinglePresetDeniesStalePreferenceWithoutWritingOrIssuingUndo(string? original, string edited)
    {
        using var store = new SqliteOrchestrationEngine(Db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Db);
        var target = Add(store, "ordinary awake row", Awake);
        if (original is not null) store.WriteSetting(SidebarSnoozePresets.SettingKey, original);
        var captured = store.ReadSetting(SidebarSnoozePresets.SettingKey);
        Assert.Equal(original, captured);
        peer.WriteSetting(SidebarSnoozePresets.SettingKey, edited);

        Assert.Null(store.SnoozeSidebarPresetWithUndo(target, Next, captured));
        Assert.Equal(Awake, peer.ReadThreadUiStates()[target.ThreadId]);
        Assert.Equal(edited, peer.ReadSetting(SidebarSnoozePresets.SettingKey));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(SidebarSnoozePresets.Defaults, true)]
    [InlineData("0:60", true)]
    public void ExactCurrentSinglePresetSharesTheOwnedOneShotUndo(string? preference, bool hasUiState)
    {
        using var store = new SqliteOrchestrationEngine(Db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Db);
        var target = Add(store, "ordinary awake row", hasUiState ? Awake : null);
        var neighbor = Add(store, "untouched", Awake with { SortIndex = 9 });
        if (preference is not null) peer.WriteSetting(SidebarSnoozePresets.SettingKey, preference);
        var captured = store.ReadSetting(SidebarSnoozePresets.SettingKey);
        Assert.Equal(preference, captured);

        var claim = Assert.IsType<SidebarSnoozeClaim>(store.SnoozeSidebarPresetWithUndo(target, Next, captured));
        Assert.Equal(target, claim.Prior);
        Assert.Equal(Next, claim.Applied.State?.SnoozedUntil);
        Assert.Equal(claim.Applied.State, peer.ReadThreadUiStates()[target.ThreadId]);
        Assert.Equal(1L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));

        Assert.Equal(target, Assert.Single(store.UndoSidebarSnooze([claim]).Restored));
        Assert.Empty(store.UndoSidebarSnooze([claim]).Restored);
        var restored = peer.ReadThreadUiStates();
        if (hasUiState) Assert.Equal(Awake, restored[target.ThreadId]);
        else Assert.DoesNotContain(target.ThreadId, restored.Keys);
        Assert.Equal(neighbor.State, restored[neighbor.ThreadId]);
        Assert.Equal(preference, peer.ReadSetting(SidebarSnoozePresets.SettingKey));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM sidebar_snooze_claims;"));
    }

    private static SidebarSnoozeTarget Add(SqliteOrchestrationEngine store, string title, ThreadUiState? prior)
    {
        var t = store.CreateThread("p", "Fixture", title, Selection);
        if (prior is not null) store.WriteThreadUiStates([new(t.ThreadId, prior)]);
        return new(t.ThreadId, t.ProjectId, t.Status, t.LastActivityAt, prior);
    }

    private object? Scalar(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Db, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
