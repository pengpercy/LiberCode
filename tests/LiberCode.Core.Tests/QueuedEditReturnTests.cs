using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class QueuedEditReturnTests
{
    [Fact]
    public void RestoredEditorCannotMatchANewerPayloadOrAClaimedReceiptFromAnotherConnection()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-queued-edit-token-");
        try
        {
            var file = Path.Combine(dir.FullName, "edit.db");
            using var first = new SqliteOrchestrationEngine(file);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture-model", "");
            var thread = first.CreateThread("fixture", "Fixture", "Queued draft owner", model);
            var other = first.CreateThread("fixture", "Fixture", "Other conversation", model);
            var token = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, "old", model, null, null, 1);
            Assert.True(first.TryQueueComposerPrompt(token, false));
            Assert.True(first.MatchesUnclaimedComposerPromptForEdit(token));
            Assert.False(first.MatchesUnclaimedComposerPromptForEdit(token with { ThreadId = other.ThreadId }));
            Assert.True(second.TryEditComposerPrompt(token, "changed in other window", null));
            Assert.False(first.MatchesUnclaimedComposerPromptForEdit(token));
            var current = token with { Text = "changed in other window" };
            Assert.True(first.MatchesUnclaimedComposerPromptForEdit(current));
            Assert.True(second.TryClaimComposerPrompt(thread.ThreadId, token.Id));
            Assert.False(first.MatchesUnclaimedComposerPromptForEdit(current));
            Assert.Equal(current.Text, second.ReadComposerQueue().Single().Text);
            Assert.Empty(second.GetThread(thread.ThreadId)!.Turns);
        }
        finally { dir.Delete(recursive: true); }
    }
}
