using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeSessionReimportTests
{
    [Fact]
    public void BackfillRestoresVisibleImportedAnswersWithoutRevealingLaterUnstartedLocalTurns()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-imported-search-backfill-");
        try
        {
            var db = Path.Combine(fixture.FullName, "history.db");
            var selection = new ModelSelection("provider", ProviderDriverKind.Codex, "fixture-model", "");
            var saved = new ChatTurnRecord("source-answer", "Imported question", "importedanswerword",
                "Codex", "Fixture model", "", "", [], [], Execution: new(selection, null, null, Started: false));
            var local = saved with { TurnId = "later-local", AssistantMarkdown = "localunstartedword" };
            var marker = new ImportedProviderConversation("provider", "source", fixture.FullName, "", "", saved.TurnId);
            using (var store = new SqliteOrchestrationEngine(db))
            {
                var thread = new ThreadRecord("import-repair", "project", "Project", "P", "Imported conversation", "Local",
                    ThreadStatus.Completed, "", selection, RuntimeMode.Auto, InteractionMode.Default, false, false,
                    [selection.Driver], [saved, local]) { ImportedConversation = marker };
                Assert.Equal(1, store.ImportProjectHistory("project", fixture.FullName, new(), [thread]));
            }

            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, Pooling = false }.ToString()))
            {
                connection.Open();
                using var edit = connection.CreateCommand();
                edit.CommandText = """
                    UPDATE threads_fts SET content = 'Imported question';
                    DELETE FROM app_settings WHERE key = 'search.visible-transcript-index-v3';
                    INSERT OR IGNORE INTO app_settings (key, value) VALUES ('search.visible-transcript-index-v2', '1');
                    """;
                Assert.True(edit.ExecuteNonQuery() > 0);
            }
            using var reopened = new SqliteOrchestrationEngine(db);
            var transcript = Assert.Single(reopened.SearchThreads("importedanswerword"));
            Assert.Equal(saved.TurnId, Assert.Single(new ThreadSearchQuery("importedanswerword").FindMessages(transcript)).TurnId);
            Assert.Empty(reopened.SearchThreads("localunstartedword"));
            Assert.Empty(new ThreadSearchQuery("localunstartedword").FindMessages(transcript));
            Assert.Empty(new ThreadSearchQuery("importedanswerword").FindMessages(transcript with
            {
                ImportedConversation = marker with { LastImportedTurn = "absent" }
            }));
            Assert.Empty(new ThreadSearchQuery("importedanswerword").FindMessages(transcript with
            {
                ImportedConversation = marker with { InstanceId = "other-provider" }
            }));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public void AFailedStoredTranscriptDoesNotAbortLaterReimportsAndCanBeRetried()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-reimport-retry-");
        try
        {
            var path = Path.Combine(fixture.FullName, "history.db");
            using var store = new SqliteOrchestrationEngine(path);
            var selected = new ModelSelection("provider", ProviderDriverKind.Codex, "fixture-model", "");
            ChatTurnRecord Turn(string id, string answer) =>
                new(id, "Question " + id, answer, "Codex", "Fixture model", "", "", [], [],
                    Execution: new(selected, null, null, Started: false));
            ThreadRecord Source(string id)
            {
                var first = Turn(id + "-first", "First saved reply");
                return new(id, "project", "Fixture", "F", "Local " + id, "Fixture device",
                    ThreadStatus.Completed, "", selected, RuntimeMode.Auto, InteractionMode.Default,
                    false, false, [selected.Driver], [first])
                {
                    ImportedConversation = new("provider", id, fixture.FullName, "", "", first.TurnId)
                };
            }
            ThreadRecord Extension(ThreadRecord source, string newText)
            {
                var second = Turn(source.ThreadId + "-second", newText);
                return source with
                {
                    Title = "Replacement title must not win",
                    Turns = [source.Turns[0], second],
                    ImportedConversation = source.ImportedConversation! with { LastImportedTurn = second.TurnId },
                };
            }

            var failed = Source("first");
            var later = Source("later");
            Assert.Equal(2, store.ImportProjectHistory("project", fixture.FullName, new(), [failed, later]));
            var failedNext = Extension(failed, "retrysearchneedle");
            var laterNext = Extension(later, "latersearchneedle");
            var known = new HashSet<string> { failed.ThreadId, later.ThreadId };
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString());
            raw.Open();
            using var read = raw.CreateCommand();
            read.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id;";
            read.Parameters.AddWithValue("$id", failed.ThreadId);
            var original = Assert.IsType<string>(read.ExecuteScalar());
            using var setPayload = raw.CreateCommand();
            setPayload.CommandText = "UPDATE threads SET payload_json = $json WHERE thread_id = $id;";
            setPayload.Parameters.AddWithValue("$id", failed.ThreadId);
            var payload = setPayload.Parameters.AddWithValue("$json", "{unreadable old fixture");
            Assert.Equal(1, setPayload.ExecuteNonQuery());

            using var reopened = new SqliteOrchestrationEngine(path);
            var imported = reopened.ImportProjectHistoryChanges("project", fixture.FullName, new(), [failedNext, laterNext], known);
            Assert.Equal(0, imported.Inserted);
            Assert.Equal(later.ThreadId, Assert.Single(imported.Accepted).ThreadId);
            Assert.Equal("{unreadable old fixture", read.ExecuteScalar());
            Assert.Single(reopened.GetEvents(failed.ThreadId));
            Assert.Equal(later.ThreadId, Assert.Single(reopened.SearchThreads("latersearchneedle")).ThreadId);

            payload.Value = original;
            Assert.Equal(1, setPayload.ExecuteNonQuery());
            var retried = reopened.ImportProjectHistoryChanges("project", fixture.FullName, new(), [failedNext, laterNext], known);
            Assert.Equal(0, retried.Inserted);
            var recovered = Assert.Single(retried.Accepted);
            Assert.Equal(failed.ThreadId, recovered.ThreadId);
            Assert.Equal(failed.Title, recovered.Title);
            Assert.Equal(failed.ThreadId, Assert.Single(reopened.SearchThreads("retrysearchneedle")).ThreadId);
            Assert.Equal(2, reopened.GetEvents(failed.ThreadId).Count);
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public void ExtendsOnlyPristineMatchingHistoryWithoutReplacingThreadMetadata()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-reimport-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "history.db"));
            var selection = new ModelSelection("provider", ProviderDriverKind.Codex, "fixture-model", "");
            ChatTurnRecord Turn(string id, string answer) =>
                new(id, "Question " + id, answer, "Codex", "Fixture model", "", "", [], [],
                    Execution: new(selection, null, null, Started: false));

            var first = Turn("import-first", "original text");
            var second = Turn("import-second", "continuation word");
            var marker = new ImportedProviderConversation("provider", "source", fixture.FullName, "", "", first.TurnId);
            var initial = new ThreadRecord("import", "project", "Local project", "LP", "Local title", "Local device",
                ThreadStatus.Completed, "", selection, RuntimeMode.Auto, InteractionMode.Default, true, false,
                [selection.Driver], [first])
            {
                ImportedConversation = marker,
                LastActivityAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            };
            var extension = initial with
            {
                Title = "Refreshed source title", IsPinned = false, ProjectName = "Source renamed",
                Turns = [first, second], ImportedConversation = marker with { LastImportedTurn = second.TurnId },
                LastActivityAt = initial.LastActivityAt!.Value.AddDays(1),
            };
            var refresh = new HashSet<string> { initial.ThreadId };
            Assert.Equal(1, store.ImportProjectHistory("project", fixture.FullName, new(), [initial]));
            Assert.Equal(0, store.ImportProjectHistory("project", fixture.FullName, new(), [extension]));
            Assert.Empty(Apply(extension with { Turns = [first with { AssistantMarkdown = "rewritten" }, second] }).Accepted);
            Assert.Empty(Apply(extension with { ImportedConversation = extension.ImportedConversation! with { ConfiguredHome = "other" } }).Accepted);
            Assert.Single(store.GetEvents(initial.ThreadId));

            var pending = new StoredComposerPrompt(Guid.NewGuid(), initial.ThreadId, "locally queued", selection,
                null, null, 1);
            Assert.True(store.TryQueueComposerPrompt(pending, promote: false));
            Assert.Empty(Apply(extension).Accepted);
            Assert.True(store.RemoveComposerPrompt(initial.ThreadId, pending.Id));

            var result = Apply(extension);
            Assert.Equal(0, result.Inserted);
            var saved = Assert.Single(result.Accepted);
            Assert.Equal(initial.Title, saved.Title);
            Assert.Equal(initial.ProjectName, saved.ProjectName);
            Assert.True(saved.IsPinned);
            Assert.Equal(extension.LastActivityAt, saved.LastActivityAt);
            Assert.Equal(second.TurnId, saved.ImportedConversation?.LastImportedTurn);
            Assert.Equal(new[] { first.TurnId, second.TurnId }, saved.Turns.Select(turn => turn.TurnId));
            Assert.Equal(initial.ThreadId, Assert.Single(store.SearchThreads("continuation")).ThreadId);
            Assert.Empty(Apply(extension).Accepted);
            Assert.Equal(2, store.GetEvents(initial.ThreadId).Count);

            store.AppendTurn(initial.ThreadId, "local question", "local answer", selection);
            var third = Turn("import-third", "More at the source");
            Assert.Empty(Apply(extension with
            {
                Turns = [first, second, third], ImportedConversation = marker with { LastImportedTurn = third.TurnId },
            }).Accepted);
            Assert.Equal("local answer", store.GetThread(initial.ThreadId)?.Turns[^1].AssistantMarkdown);
            Assert.Equal(3, store.GetEvents(initial.ThreadId).Count);

            store.DeleteThread(initial.ThreadId);
            Assert.Empty(Apply(extension).Accepted);
            Assert.Null(store.GetThread(initial.ThreadId));

            (int Inserted, IReadOnlyList<ThreadRecord> Accepted) Apply(ThreadRecord candidate) =>
                store.ImportProjectHistoryChanges("project", fixture.FullName, new(), [candidate], refresh);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
