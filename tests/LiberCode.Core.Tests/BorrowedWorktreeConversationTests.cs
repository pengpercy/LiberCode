using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BorrowedWorktreeConversationTests
{
    [Fact]
    public async Task TwoActualSqliteConnectionsClaimOnlyOneEmptyBorrowedConversation()
    {
        var root = Directory.CreateTempSubdirectory("libercode-borrowed-worktree-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            var project = root.CreateSubdirectory("primary").FullName;
            var worktree = root.CreateSubdirectory("linked").FullName;
            const string branch = "feature/pr-review";
            var selection = new ModelSelection("inert", ProviderDriverKind.Codex, "fixture", "");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            first.WriteSetting("project.location:fixture", project);
            var alreadyProjectRoot = root.CreateSubdirectory("other-project-root").FullName;
            first.WriteSetting("project.location:other-root", alreadyProjectRoot);
            Assert.Null(first.TryBorrowRegisteredWorktree("fixture", "Fixture", project, "Review no owner", selection,
                checkoutRoot: alreadyProjectRoot, registeredBranch: branch));
            Assert.Empty(second.ListThreads());
            using var launch = new Barrier(2);
            var calls = new[] {first, second}.Select(engine => Task.Run(() =>
            {
                Assert.True(launch.SignalAndWait(TimeSpan.FromSeconds(3)));
                return engine.TryBorrowRegisteredWorktree("fixture", "Fixture", project, "Review pull request", selection,
                    checkoutRoot: worktree, registeredBranch: branch);
            })).ToArray();
            var actual = await Task.WhenAll(calls);
            Assert.All(actual, item => Assert.NotNull(item));
            Assert.Single(actual, item => item!.Created);
            var threadId = actual[0]!.Thread.ThreadId;
            Assert.Equal(threadId, actual[1]!.Thread.ThreadId);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var owner = Assert.Single(observer.ListThreads());
            Assert.True(owner.IsBorrowedWorktree);
            Assert.Empty(owner.Turns);
            var state = observer.ReadThreadUiStates()[threadId];
            Assert.Equal(branch, state.Branch);
            Assert.Equal(worktree, state.WorktreePath);
            Assert.Null(observer.ReadManagedWorktree(worktree));
            Assert.Single(observer.GetEvents(threadId), item => item.EventType == "thread.created");
            observer.WriteSetting("project.location:different", project);
            Assert.Null(observer.TryBorrowRegisteredWorktree("different", "Not the owner", project, "Review", selection,
                checkoutRoot: worktree, registeredBranch: branch));
            observer.WriteSetting("project.settings:different", """{"archived":true}""");
            Assert.Null(observer.TryBorrowRegisteredWorktree("different", "Archived", project, "Review", selection,
                checkoutRoot: root.CreateSubdirectory("additional").FullName, registeredBranch: branch));
            Assert.Single(observer.ListThreads());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void FailingWorktreeAssociationCannotLeaveAThreadEventOrManagedOwner()
    {
        var root = Directory.CreateTempSubdirectory("libercode-borrowed-worktree-atomic-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            var project = root.CreateSubdirectory("primary").FullName;
            var linked = root.CreateSubdirectory("linked").FullName;
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:fixture", project);
            using (var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
            {
                other.Open();
                using var trigger = other.CreateCommand();
                trigger.CommandText = """
                    CREATE TRIGGER fixture_refuse_worktree BEFORE INSERT ON thread_ui_state
                    WHEN NEW.branch = 'feature/test-abort'
                    BEGIN SELECT RAISE(ABORT, 'inert transaction failure'); END;
                    """;
                trigger.ExecuteNonQuery();
            }

            Assert.Throws<SqliteException>(() => store.TryBorrowRegisteredWorktree("fixture", "Fixture", project, "Review",
                new("inert", ProviderDriverKind.Codex, "fixture", ""),
                checkoutRoot: linked, registeredBranch: "feature/test-abort"));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Assert.Empty(reopened.ListThreads());
            Assert.Empty(reopened.ReadThreadUiStates());
            Assert.Null(reopened.ReadManagedWorktree(linked));
        }
        finally { root.Delete(recursive: true); }
    }
}
