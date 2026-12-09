using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SidebarFileDropDraftBoundaryTests
{
    [Fact]
    public void RepeatedNativeDraftAppendsPreserveOrderAndTheOtherConversation()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-draft-");
        try
        {
            using var firstWindow = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            using var secondWindow = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            var pick = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture-model", "");
            var first = firstWindow.CreateThread("fixture-project", "Fixture", "First draft", pick);
            var other = firstWindow.CreateThread("fixture-project", "Fixture", "Other draft", pick);
            const string authoredDraft = "  Sender's draft 📝\nwith its whitespace.  ";
            firstWindow.WriteComposerDraft(first.ThreadId, authoredDraft);
            secondWindow.WriteComposerDraft(other.ThreadId, "Unchanged other draft");

            // Metadata only; no file bytes, clipboard, or drop handlers that open files.
            var a = new ComposerQueueAttachment(new string('A', 64), "same-name.png", "image/png", 7);
            var b = a with { Hash = new string('B', 64) };
            var c = a with { Name = "independent.png" };
            Assert.True(firstWindow.TryAppendComposerDraftAttachment(first.ThreadId, a));
            Assert.True(secondWindow.TryAppendComposerDraftAttachment(other.ThreadId, c));
            Assert.True(secondWindow.TryAppendComposerDraftAttachment(first.ThreadId, b));
            Assert.False(firstWindow.TryAppendComposerDraftAttachment(first.ThreadId, a));

            var target = firstWindow.ReadFullComposerDraftState(first.ThreadId)!.Value;
            var neighbor = secondWindow.ReadFullComposerDraftState(other.ThreadId)!.Value;
            Assert.Equal(authoredDraft, target.Body);
            Assert.Equal([a, b], target.Attachments);
            Assert.Equal("Unchanged other draft", neighbor.Body);
            Assert.Equal(c, Assert.Single(neighbor.Attachments));
            Assert.Empty(firstWindow.ReadComposerQueue());
            Assert.Empty(firstWindow.GetThread(first.ThreadId)!.Turns);
            Assert.Empty(firstWindow.GetThread(other.ThreadId)!.Turns);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
