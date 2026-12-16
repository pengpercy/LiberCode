using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BackgroundProjectDraftReceiptTests
{
    [Fact]
    public void PeerRevisionWinsWithoutGhostAndExactlyOneReceiptConsumesTheCurrentDraft()
    {
        const string project = "atomic-background-draft", body = "Same visible text, new revision";
        var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture-model", "");
        var root = Directory.CreateTempSubdirectory("lc-background-draft-receipt-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var first = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var unrelated = first.CreateThread(project, "Fixture", "Existing conversation", model);
            first.WriteComposerDraft(unrelated.ThreadId, "Preserve peer draft");
            var initial = Assert.IsType<string>(first.WriteProjectComposerDraft(project, body, previousRevision: null));
            var current = Assert.IsType<string>(peer.WriteProjectComposerDraft(project, body, initial));
            Assert.NotEqual(initial, current);

            var losing = Prompt();
            Assert.Null(Claim(first, losing, initial));
            Assert.Equal(unrelated.ThreadId, Assert.Single(peer.ListThreads()).ThreadId);
            Assert.Equal(body, peer.ReadProjectComposerDraft(project)?.Body);
            Assert.Empty(peer.ReadComposerQueue());

            var winning = Prompt();
            var created = Assert.IsType<ThreadRecord>(Claim(peer, winning, current));
            Assert.NotEqual(unrelated.ThreadId, created.ThreadId);
            Assert.Equal(project, created.ProjectId);
            Assert.Equal(model, created.Selection);
            Assert.Null(first.ReadProjectComposerDraft(project));
            Assert.Equal("Preserve peer draft", first.ReadComposerDraft(unrelated.ThreadId));
            Assert.Null(Claim(first, Prompt(), current));
            Assert.Equal(2, peer.ListThreads().Count);
            var receipt = Assert.Single(first.ReadComposerQueue());
            Assert.Equal((winning.Id, created.ThreadId, body, model, false),
                (receipt.Id, receipt.ThreadId, receipt.Text, receipt.Selection, receipt.Claimed));
            Assert.Empty(first.GetThread(created.ThreadId)!.Turns);

            StoredComposerPrompt Prompt() => new(Guid.NewGuid(), "", body, model, null, null, 1);
            ThreadRecord? Claim(SqliteOrchestrationEngine engine, StoredComposerPrompt prompt, string revision) =>
                engine.TryCreateThreadAndQueuePlainProjectDraft(prompt, project, "Fixture", body, body, revision,
                    RuntimeMode.Auto, InteractionMode.Default);
        }
        finally { root.Delete(recursive: true); }
    }
}
