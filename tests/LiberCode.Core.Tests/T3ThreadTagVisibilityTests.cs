using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ThreadTagVisibilityTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    // T3 threadTagFilter.test.ts:56, local inheritance and fork behavior. Cross-machine links
    // are not part of LiberCode's local task registry and are not asserted as runtime parity.
    [Fact]
    public void ReopenedHiddenParentOwnsDelegatedVisibilityButNotForkVisibility()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-tag-parent-");
        try
        {
            var path = Path.Combine(fixture.FullName, "test.db");
            string hidden, inherited, fork, privateChild, visible;
            using (var db = new SqliteOrchestrationEngine(path))
            {
                var first = db.CreateThread("local", "Local", "Private", Selection);
                var second = db.CreateThread("local", "Local", "Plain", Selection);
                hidden = first.ThreadId;
                visible = second.ThreadId;
                inherited = db.CreateThread("local", "Local", "Inherited", Selection).ThreadId;
                var turn = db.AppendTurn(hidden, "fixture", "fixture reply", Selection);
                fork = db.ForkThread(hidden, "Fork", turn.TurnId).ThreadId;
                privateChild = db.CreateThread("local", "Local", "Individually tagged child", Selection).ThreadId;
                db.SetThreadTag(hidden, "private", true);
                db.SetThreadTag(privateChild, "private", true);
                db.SetThreadTag(fork, "Private", true);
                db.WriteDelegatedTask(Completed(hidden, inherited));
                db.WriteDelegatedTask(Completed(visible, privateChild));
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            using var delegations = new DelegationCoordinator(reopened,
                (_, _) => throw new InvalidOperationException("Visibility must never launch a provider."));
            var loaded = reopened.ListThreads().Select(thread => thread.ThreadId).ToHashSet(StringComparer.Ordinal);
            var parents = delegations.ReadTagVisibilityParents();
            Assert.True(loaded.SetEquals([hidden, inherited, fork, privateChild, visible]));
            Assert.Equal(visible, parents[privateChild]);
            Assert.NotNull(reopened.GetThread(fork)!.ForkedFrom);
            Assert.DoesNotContain(fork, parents.Keys);
            Assert.True(LocalThreadTagVisibility.Hidden(loaded, parents, reopened.ReadThreadIdsWithAnyTag(["private"]))
                .SetEquals([hidden, inherited]));
        }
        finally { fixture.Delete(recursive: true); }
    }

    // T3 :74 local subset: orphan suppressed only when the product calls active hiding.
    [Fact]
    public void MissingParentAndItsDescendantsStayHiddenWithActiveFiltering()
    {
        IReadOnlyDictionary<string, string> parents = new Dictionary<string, string>(StringComparer.Ordinal)
            { ["orphan"] = "unloaded", ["grandchild"] = "orphan", ["cyclic"] = "cyclic" };
        Assert.True(LocalThreadTagVisibility.Hidden(
            new HashSet<string>(["orphan", "grandchild", "unrelated", "cyclic"], StringComparer.Ordinal),
            parents, new HashSet<string>(StringComparer.Ordinal)).SetEquals(["orphan", "grandchild"]));
    }

    private static DelegatedTaskRecord Completed(string parent, string child) =>
        new(Guid.NewGuid().ToString("N"), parent, child, "fixture", Selection, DelegationIsolation.Shared,
            null, DelegatedTaskState.Completed, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
}
