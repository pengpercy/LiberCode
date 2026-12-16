using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarSearchHistoryPersistenceTests
{
    private const string HistoryKey = "desktop.sidebar-search-history:v1";

    [Fact]
    public async Task IndependentStoresMergeConcurrentWritesAndMoveOnlyAnExactDuplicateToTheFront()
    {
        var folder = Directory.CreateTempSubdirectory("lc-search-history-peer-");
        try
        {
            var path = Path.Combine(folder.FullName, "history.sqlite");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            using var start = new Barrier(2);
            var seeded = first.RememberSidebarSearchQuery("  other tab  ");
            Assert.Equal<string>(["other tab"], Assert.IsAssignableFrom<IReadOnlyList<string>>(seeded));
            Assert.Equal<string>(["other tab"], Assert.IsAssignableFrom<IReadOnlyList<string>>(second.ReadSidebarSearchHistory()));

            var left = Task.Run(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(5)));
                Assert.NotNull(first.RememberSidebarSearchQuery("query from first"));
                Assert.NotNull(first.RememberSidebarSearchQuery("another from first"));
            });
            var right = Task.Run(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(5)));
                Assert.NotNull(second.RememberSidebarSearchQuery("query from second"));
                Assert.NotNull(second.RememberSidebarSearchQuery("another from second"));
            });
            await Task.WhenAll(left, right).WaitAsync(TimeSpan.FromSeconds(10));

            var after = Assert.IsAssignableFrom<IReadOnlyList<string>>(first.ReadSidebarSearchHistory());
            Assert.Equal<string>(
                ["another from first", "another from second", "other tab", "query from first", "query from second"],
                after.OrderBy(x => x, StringComparer.Ordinal));
            Assert.Equal<string>(after, Assert.IsAssignableFrom<IReadOnlyList<string>>(second.ReadSidebarSearchHistory()));
            var reordered = Assert.IsAssignableFrom<IReadOnlyList<string>>(second.RememberSidebarSearchQuery(" other tab "));
            Assert.Equal<string>(new[] { "other tab" }.Concat(after.Where(x => x != "other tab")), reordered);
            Assert.Equal<string>(reordered, Assert.IsAssignableFrom<IReadOnlyList<string>>(first.ReadSidebarSearchHistory()));

            var caseDistinct = Assert.IsAssignableFrom<IReadOnlyList<string>>(first.RememberSidebarSearchQuery("Other tab"));
            Assert.Equal<string>(["Other tab", .. reordered], caseDistinct);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ClearIsDurableForAReopenedStoreAndNeverResurrectsDroppedHistory()
    {
        var folder = Directory.CreateTempSubdirectory("lc-search-history-clear-");
        try
        {
            var path = Path.Combine(folder.FullName, "history.sqlite");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            first.WriteSetting("w1056.fixture.unrelated", "keep");
            for (var i = 0; i < 13; i++)
                Assert.NotNull((i % 2 == 0 ? first : second).RememberSidebarSearchQuery($"query {i}"));
            var latestTen = Enumerable.Range(3, 10).Reverse().Select(i => $"query {i}").ToArray();
            Assert.Equal<string>(latestTen, Assert.IsAssignableFrom<IReadOnlyList<string>>(second.ReadSidebarSearchHistory()));
            Assert.Equal<string>(latestTen, Assert.IsAssignableFrom<IReadOnlyList<string>>(first.RememberSidebarSearchQuery(" ")));
            Assert.Equal<string>(latestTen, Assert.IsAssignableFrom<IReadOnlyList<string>>(first.RememberSidebarSearchQuery("invalid\0control")));

            Assert.True(second.TryClearSidebarSearchHistory());
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(first.ReadSidebarSearchHistory()));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(reopened.ReadSidebarSearchHistory()));
            Assert.Equal("keep", reopened.ReadSetting("w1056.fixture.unrelated"));
            Assert.Equal<string>(["new after clear"], Assert.IsAssignableFrom<IReadOnlyList<string>>(first.RememberSidebarSearchQuery("new after clear")));
            Assert.Equal<string>(["new after clear"], Assert.IsAssignableFrom<IReadOnlyList<string>>(second.ReadSidebarSearchHistory()));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void FailedHistoryMutationLeavesThePersistedOrderAndAnUnrelatedSettingUntouched()
    {
        var folder = Directory.CreateTempSubdirectory("lc-search-history-denial-");
        try
        {
            var path = Path.Combine(folder.FullName, "history.sqlite");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            first.WriteSetting("w1056.fixture.unrelated", "keep");
            Assert.NotNull(first.RememberSidebarSearchQuery("initial"));
            Assert.NotNull(second.RememberSidebarSearchQuery("newer"));
            var baseline = Assert.IsType<string>(second.ReadSetting(HistoryKey));
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = $"""
                CREATE TRIGGER w1056_history_deny_insert BEFORE INSERT ON app_settings
                WHEN NEW.key = '{HistoryKey}' BEGIN SELECT RAISE(ABORT, 'injected history failure'); END;
                CREATE TRIGGER w1056_history_deny_update BEFORE UPDATE ON app_settings
                WHEN NEW.key = '{HistoryKey}' BEGIN SELECT RAISE(ABORT, 'injected history failure'); END;
                CREATE TRIGGER w1056_history_deny_delete BEFORE DELETE ON app_settings
                WHEN OLD.key = '{HistoryKey}' BEGIN SELECT RAISE(ABORT, 'injected history failure'); END;
                """;
            cmd.ExecuteNonQuery();

            Assert.Null(first.RememberSidebarSearchQuery("blocked write"));
            Assert.False(second.TryClearSidebarSearchHistory());
            Assert.Equal(baseline, second.ReadSetting(HistoryKey));
            Assert.Equal<string>(["newer", "initial"], Assert.IsAssignableFrom<IReadOnlyList<string>>(first.ReadSidebarSearchHistory()));
            Assert.Equal("keep", first.ReadSetting("w1056.fixture.unrelated"));

            cmd.CommandText = """
                DROP TRIGGER w1056_history_deny_insert;
                DROP TRIGGER w1056_history_deny_update;
                DROP TRIGGER w1056_history_deny_delete;
                """;
            cmd.ExecuteNonQuery();
            Assert.True(second.TryClearSidebarSearchHistory());
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(first.ReadSidebarSearchHistory()));
        }
        finally { folder.Delete(recursive: true); }
    }
}
