using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DedupedBodyPreviewTests
{
    private static ModelSelection Selection { get; } = new("fixture", ProviderDriverKind.Codex, "fixture-model", "");

    [Fact]
    public void ReadOnlyResultExcerptKeepsDerivedOmissionAfterExactSqliteReopen()
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-result-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            var settled = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - 2) + "😀  final-tail";
            string parentId;
            string otherId;
            using (var engine = new SqliteOrchestrationEngine(path))
            {
                parentId = engine.CreateThread("fixture", "Fixture", "Parent", Selection).ThreadId;
                otherId = engine.CreateThread("fixture", "Fixture", "Other", Selection).ThreadId;
                using var coordinator = Create(engine);
                coordinator.ApplyNative(parentId, "run:first", "wire", "Result", Selection, DelegatedTaskState.Running, null);
                Assert.Null(Assert.Single(coordinator.ListByParent(parentId)).Summary);
                coordinator.ApplyNative(parentId, "run:first", "wire", "Result", Selection, DelegatedTaskState.Completed, settled);
                coordinator.ApplyNative(parentId, "run:first", "wire", "Stale replay", Selection, DelegatedTaskState.Completed, null);
                coordinator.ApplyNative(otherId, "run:first", "wire", "Different owner", Selection, DelegatedTaskState.Completed, "foreign");
                Assert.True(NativeAgentResultPreview.FromSummary(Assert.Single(coordinator.ListByParent(parentId)).Summary).IsOmitted);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            using var reopenedCoordinator = Create(reopened);
            var exact = Assert.Single(reopenedCoordinator.ListByParent(parentId));
            Assert.Equal(settled, exact.Summary);
            Assert.Equal("foreign", Assert.Single(reopenedCoordinator.ListByParent(otherId)).Summary);
            var excerpt = NativeAgentResultPreview.FromSummary(exact.Summary);
            Assert.True(excerpt.IsOmitted);
            Assert.EndsWith("…", excerpt.DisplayText, StringComparison.Ordinal);
            Assert.InRange(excerpt.DisplayText.Length, 1, NativeAgentResultPreview.MaximumDisplayCharacters);
            Assert.DoesNotContain("final-tail", excerpt.DisplayText, StringComparison.Ordinal);
            Assert.DoesNotContain("�", excerpt.DisplayText, StringComparison.Ordinal);
            Assert.Equal(settled, exact.Summary);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void BlankResultUpdatesRetainExactExistingResultForTheSameAttempt()
    {
        using var coordinator = Create(new InMemoryOrchestrationEngine());
        coordinator.ApplyNative("fixture-parent", "run", "wire", "Result", Selection, DelegatedTaskState.Running, "actual result…");
        coordinator.ApplyNative("fixture-parent", "run", "wire", null, Selection, DelegatedTaskState.Waiting, "");
        coordinator.ApplyNative("fixture-parent", "run", "wire", null, Selection, DelegatedTaskState.Completed, "  \n  ");
        var task = Assert.Single(coordinator.ListByParent("fixture-parent"));
        Assert.Equal(DelegatedTaskState.Completed, task.State);
        Assert.Equal("actual result…", task.Summary);
        var excerpt = NativeAgentResultPreview.FromSummary(task.Summary);
        Assert.False(excerpt.IsOmitted); // Authored punctuation isn't an omission marker.
        Assert.Equal("actual result…", excerpt.DisplayText);
    }

    private static DelegationCoordinator Create(IOrchestrationEngine engine) =>
        new(engine, (_, _) => throw new InvalidOperationException("No provider run is expected."));
}
