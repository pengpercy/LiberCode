using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerQueueCorruptionTests
{
    [Theory]
    [InlineData("syntax")]
    [InlineData("wrong-thread")]
    [InlineData("wrong-prompt")]
    [InlineData("null-selection")]
    [InlineData("null-attachment")]
    public void ReopeningIsolatesUnreadableRowsWithoutClaimingOrMutatingThem(string damage)
    {
        var folder = Directory.CreateTempSubdirectory("libercode-queue-corruption-");
        try
        {
            var database = Path.Combine(folder.FullName, "workspace.db");
            ModelSelection original = new("original", ProviderDriverKind.Claude, "model-a", "");
            ModelSelection staged = new("pending", ProviderDriverKind.Codex, "model-b", "");
            StoredComposerPrompt damaged;
            StoredComposerPrompt valid;
            string otherThread;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                var owner = store.CreateThread("owner", "Owner", "First", original).ThreadId;
                otherThread = store.CreateThread("other", "Other", "Second", original).ThreadId;
                damaged = new(Guid.NewGuid(), owner, "preserve original row when unreadable", staged, null, null, 1);
                valid = new(Guid.NewGuid(), owner, "valid next prompt", original, null, null, 2);
                Assert.True(store.TryWritePendingComposerModel(owner, original, staged));
                Assert.True(store.TryQueueComposerPrompt(damaged, promote: false));
                Assert.True(store.TryQueueComposerPrompt(valid, promote: false));
                Assert.Equal(2, store.ReadComposerQueue().Count);
            }

            var payload = damage switch
            {
                "syntax" => "{ this is not JSON",
                "wrong-thread" => JsonSerializer.Serialize(damaged with { ThreadId = otherThread }),
                "wrong-prompt" => JsonSerializer.Serialize(damaged with { Id = Guid.NewGuid() }),
                "null-selection" => JsonSerializer.Serialize(damaged with { Selection = null! }),
                "null-attachment" => JsonSerializer.Serialize(damaged with { Attachments = [null!] }),
                _ => throw new ArgumentOutOfRangeException(nameof(damage))
            };
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            raw.Open();
            using var patch = raw.CreateCommand();
            patch.CommandText = "UPDATE composer_queue SET payload_json = $payload WHERE prompt_id = $id;";
            patch.Parameters.AddWithValue("$payload", payload);
            patch.Parameters.AddWithValue("$id", damaged.Id.ToString("N"));
            Assert.Equal(1, patch.ExecuteNonQuery());

            using var reopened = new SqliteOrchestrationEngine(database);
            Assert.Equal(valid, Assert.Single(reopened.ReadComposerQueue()));
            reopened.WriteComposerDraft(damaged.ThreadId, "independent current draft");
            Assert.False(reopened.MoveComposerPromptToDraft(damaged, replacement: null));
            Assert.Equal("independent current draft", reopened.ReadComposerDraft(damaged.ThreadId));
            Assert.False(reopened.TryClaimComposerPrompt(damaged.ThreadId, damaged.Id));
            Assert.False(reopened.TryClaimComposerPrompt(otherThread, damaged.Id));
            Assert.False(reopened.TryClaimComposerPromptAndApplyStagedModel(damaged.ThreadId, damaged.Id, out var changed));
            Assert.Null(changed);
            Assert.Equal(original, reopened.GetThread(damaged.ThreadId)!.Selection);
            Assert.Equal(staged, reopened.ReadPendingComposerModel(damaged.ThreadId, original));
            Assert.Throws<JsonException>(() => reopened.ReadReferencedComposerFiles());

            // The next valid row is still usable, and recovery leaves the
            // original data untouched for repair rather than replaying it.
            Assert.True(reopened.TryClaimComposerPrompt(valid.ThreadId, valid.Id));
            Assert.True(Assert.Single(reopened.ReadComposerQueue()).Claimed);
            patch.CommandText = "SELECT payload_json, claimed FROM composer_queue WHERE prompt_id = $id;";
            using var row = patch.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal(payload, row.GetString(0));
            Assert.False(row.GetBoolean(1));
        }
        finally { folder.Delete(recursive: true); }
    }
}
