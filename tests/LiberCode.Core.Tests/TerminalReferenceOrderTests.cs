using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalReferenceOrderTests
{
    [Fact]
    public void DistinctCapturesOfTheSameRowFollowTheLivePromptNotTheirIds()
    {
        var temp = Directory.CreateTempSubdirectory("lc-terminal-reference-order-");
        try
        {
            var path = Path.Combine(temp.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(path);
            var owner = store.CreateThread("p", "Fixture", "Output", new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", ""));
            var id = owner.ThreadId;
            // Deliberately put IDs in the opposite order to the authored markers.
            var first = Capture(new string('f', 32), "error: foo");
            var second = Capture(new string('a', 32), "hint: bar");
            var body = $"{first.Marker} {second.Marker} ";
            Assert.True(store.TryInsertTerminalDraftReference(id, store.ReadComposerDraftWriteGuard(id),
                first.Marker + " ", first, null, []));
            Assert.True(store.TryInsertTerminalDraftReference(id, store.ReadComposerDraftWriteGuard(id),
                body, second, null, []));
            using var other = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Equal(body, other.ReadComposerDraft(id));
            Assert.Equal(new[] { first, second }, other.ReadTerminalDraftReferences(id));
            var stale = store.ReadComposerDraftWriteGuard(id);
            other.WriteComposerDraft(id, $"{second.Marker} then {first.Marker}");
            Assert.Equal(new[] { second, first }, store.ReadTerminalDraftReferences(id));
            var third = Capture(new string('c', 32), "obsolete");
            Assert.False(store.TryInsertTerminalDraftReference(id, stale, third.Marker, third, null, []));
            Assert.Equal(new[] { second, first }, store.ReadTerminalDraftReferences(id));
            other.WriteComposerDraft(id, first.Marker);
            Assert.Equal(first, Assert.Single(store.ReadTerminalDraftReferences(id)));
        }
        finally { temp.Delete(recursive: true); }

        static ComposerTerminalReference Capture(string id, string text) =>
            new(id, $"[Build](t3-context://v1/terminal/{id})", 7, 7, text);
    }
}
