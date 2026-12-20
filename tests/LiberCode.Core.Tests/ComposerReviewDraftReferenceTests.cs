using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerReviewDraftReferenceTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-owned-review-draft-");
    private string Database => Path.Combine(_fixture.FullName, "workspace.db");
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void PendingEditorBodyAndReviewMutationShareOneExactRawGuard()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var owner = store.CreateThread("project", "Fixture", "Owner", Selection).ThreadId;
        var reply = store.AppendTurn(owner, "question", "answer", Selection).TurnId;
        ComposerQueueAttachment[] files = [new(new string('A', 64), "attachment.txt", "text/plain", 17)];
        store.WriteComposerDraft(owner, "original", reply, files);
        var stale = store.ReadComposerDraftWriteGuard(owner);
        var preserved = stale.AttachmentsJson!.Replace("{", "{ \"future\": true, ", StringComparison.Ordinal);
        using (var raw = OpenRaw())
        using (var write = raw.CreateCommand())
        {
            write.CommandText = "UPDATE composer_drafts SET attachments_json=$raw WHERE thread_id=$id;";
            write.Parameters.AddWithValue("$id", owner);
            write.Parameters.AddWithValue("$raw", preserved);
            Assert.Equal(1, write.ExecuteNonQuery());
        }

        var note = Note('a', '1', leading: false);
        var onlyMarker = note.Marker + " ";
        Assert.False(store.TrySaveReviewDraftReference(owner, stale, onlyMarker, note, null, reply, files, pendingBody: ""));
        var current = stale with { AttachmentsJson = preserved };
        Assert.Equal(current, store.ReadComposerDraftWriteGuard(owner));
        Assert.True(store.TrySaveReviewDraftReference(owner, current, onlyMarker, note, null, reply, files, pendingBody: ""));
        current = current with { Body = onlyMarker };
        Assert.Equal(current, store.ReadComposerDraftWriteGuard(owner));

        var updatedBody = onlyMarker + "more context";
        Assert.True(store.TrySaveReviewDraftReference(owner, current, updatedBody, note with { Note = "edited" },
            1, reply, files, pendingBody: updatedBody));
        current = current with { Body = updatedBody };
        Assert.Equal(current, store.ReadComposerDraftWriteGuard(owner));
        Assert.Equal(2L, Assert.Single(store.ReadReviewDraftReferences(owner)).Revision);

        var lastEditorBody = onlyMarker + "other context";
        Assert.True(store.TryRemoveReviewDraftReference(owner, current, "other context", note.Id, 2, reply, files,
            pendingBody: lastEditorBody));
        Assert.Empty(store.ReadReviewDraftReferences(owner));
        Assert.Equal(current with { Body = "other context" }, store.ReadComposerDraftWriteGuard(owner));
    }

    [Fact]
    public void AddEditAndRemoveOneOwnedMarkerWithoutOverwritingPeerNotesOrDraftMetadata()
    {
        using var original = new SqliteOrchestrationEngine(Database);
        var owner = original.CreateThread("project", "Fixture", "Owner", Selection).ThreadId;
        var other = original.CreateThread("project", "Fixture", "Other", Selection).ThreadId;
        var reply = original.AppendTurn(owner, "question", "answer", Selection).TurnId;
        ComposerQueueAttachment[] files = [new(new string('A', 64), "attachment.txt", "text/plain", 17)];
        original.WriteComposerDraft(owner, "look", reply, files);
        original.WriteProjectComposerDraft("project", "separate project draft", null);
        var generated = original.ReadComposerDraftWriteGuard(owner).AttachmentsJson!;
        // Keep the raw bytes (including properties unknown to this version) on
        // all three operations; lossless parse into DTOs alone is not sufficient.
        var preserved = generated.Replace("{", "{ \"future\": true, ", StringComparison.Ordinal);
        using (var raw = OpenRaw())
        using (var write = raw.CreateCommand())
        {
            write.CommandText = "UPDATE composer_drafts SET attachments_json=$raw WHERE thread_id=$id;";
            write.Parameters.AddWithValue("$id", owner);
            write.Parameters.AddWithValue("$raw", preserved);
            Assert.Equal(1, write.ExecuteNonQuery());
        }

        var first = Note('a', '1', leading: true);
        var body = "look " + first.Marker + " ";
        var before = original.ReadComposerDraftWriteGuard(owner);
        Assert.False(original.TrySaveReviewDraftReference(owner, before, "rewritten " + first.Marker + " ",
            first, null, reply, files));
        Assert.False(original.TrySaveReviewDraftReference(owner, before, body, first, null, "wrong reply", files));
        Assert.False(original.TrySaveReviewDraftReference(owner, before, body, first, null, reply, []));
        Assert.True(original.TrySaveReviewDraftReference(owner, before, body, first, null, reply, files));
        original.WriteComposerDraft(other, "another conversation pasted " + first.Marker);
        Assert.Empty(original.ReadReviewDraftReferences(other));

        using var peer = new SqliteOrchestrationEngine(Database);
        var saved = Assert.Single(peer.ReadReviewDraftReferences(owner));
        Assert.Equal(first with { Revision = 1 }, saved);
        var guard = peer.ReadComposerDraftWriteGuard(owner);
        Assert.Equal(new(body, reply, preserved), guard);
        var changed = saved with { Note = "edited independently" };
        Assert.True(peer.TrySaveReviewDraftReference(owner, guard, body, changed, saved.Revision, reply, files));
        Assert.Equal(guard, peer.ReadComposerDraftWriteGuard(owner)); // same raw body, distinct row revision
        Assert.False(original.TrySaveReviewDraftReference(owner, guard, body, saved with { Note = "stale editor" },
            saved.Revision, reply, files));
        Assert.False(original.TryRemoveReviewDraftReference(owner, guard, "look", saved.Id, saved.Revision, reply, files));
        saved = Assert.Single(peer.ReadReviewDraftReferences(owner));
        Assert.Equal(changed with { Revision = 2 }, saved);

        var second = Note('b', '2', leading: false);
        var two = body + second.Marker + " ";
        Assert.True(peer.TrySaveReviewDraftReference(owner, guard, two, second, null, reply, files));
        var both = peer.ReadComposerDraftWriteGuard(owner);
        Assert.False(original.TrySaveReviewDraftReference(owner, guard, body, saved with { Note = "stale body" },
            saved.Revision, reply, files));
        Assert.False(original.TryRemoveReviewDraftReference(owner, both, "look", saved.Id, saved.Revision, reply, files));
        var remaining = "look " + second.Marker + " ";
        Assert.Equal(remaining, SqliteOrchestrationEngine.RemoveReviewDraftMarker(two, saved));
        Assert.True(original.TryRemoveReviewDraftReference(owner, both, remaining, saved.Id, saved.Revision, reply, files));

        Assert.Equal(second with { Revision = 2, AddedLeadingSpace = true }, Assert.Single(peer.ReadReviewDraftReferences(owner)));
        Assert.Equal(new(remaining, reply, preserved), peer.ReadComposerDraftWriteGuard(owner));
        Assert.Equal("another conversation pasted " + first.Marker, peer.ReadComposerDraft(other));
        Assert.Equal("separate project draft", peer.ReadProjectComposerDraft("project")?.Body);
        Assert.Empty(peer.ReadComposerQueue());
        var remainingGuard = peer.ReadComposerDraftWriteGuard(owner);
        Assert.True(peer.TryReplaceComposerDraftBody(owner, remainingGuard, "ordinary editor deleted its marker"));
        Assert.Empty(original.ReadReviewDraftReferences(owner));
        Assert.Equal(preserved, original.ReadComposerDraftWriteGuard(owner).AttachmentsJson);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM composer_review_draft_references;"));
    }

    [Theory]
    [InlineData("look", true)]
    [InlineData("look", false)]
    [InlineData("look ", true)]
    [InlineData("look ", false)]
    public void RemovingAdjacentReviewNotesInEitherOrderPreservesOnlyAuthoredSpacing(string authored, bool removeFirst)
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var owner = store.CreateThread("project", "Fixture", "Owner", Selection).ThreadId;
        store.WriteComposerDraft(owner, authored);
        var needsSpace = !char.IsWhiteSpace(authored[^1]);
        var a = Note('a', '1', needsSpace);
        var b = Note('b', '2', false);
        var firstBody = authored + (needsSpace ? " " : "") + a.Marker + " ";
        Assert.True(store.TrySaveReviewDraftReference(owner, store.ReadComposerDraftWriteGuard(owner), firstBody, a, null, null, []));
        var two = firstBody + b.Marker + " ";
        Assert.True(store.TrySaveReviewDraftReference(owner, store.ReadComposerDraftWriteGuard(owner), two, b, null, null, []));

        var toRemove = store.ReadReviewDraftReferences(owner).Single(value => value.Id == (removeFirst ? a.Id : b.Id));
        Remove(toRemove);
        using var reopened = new SqliteOrchestrationEngine(Database);
        var remaining = Assert.Single(reopened.ReadReviewDraftReferences(owner));
        Assert.Equal(removeFirst ? b.Id : a.Id, remaining.Id);
        Remove(remaining);
        Assert.Equal(authored, reopened.ReadComposerDraft(owner));
        Assert.Empty(reopened.ReadReviewDraftReferences(owner));

        void Remove(ComposerReviewDraftReference value)
        {
            var guard = store.ReadComposerDraftWriteGuard(owner);
            var without = SqliteOrchestrationEngine.RemoveReviewDraftMarker(guard.Body!, value);
            Assert.NotNull(without);
            Assert.True(store.TryRemoveReviewDraftReference(owner, guard, without, value.Id, value.Revision, null, []));
        }
    }

    [Fact]
    public void RefusesDuplicateMarkersAndScopesAndClearsTheLastOwnedDraft()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var id = store.CreateThread("project", "Fixture", "Owner", Selection).ThreadId;
        var empty = store.ReadComposerDraftWriteGuard(id);
        var value = Note('a', '1', leading: false);
        var body = value.Marker + " ";
        Assert.True(store.TrySaveReviewDraftReference(id, empty, body, value, null, null, []));
        var owned = store.ReadComposerDraftWriteGuard(id);
        var collision = Note('b', '1', leading: false);
        Assert.False(store.TrySaveReviewDraftReference(id, owned, body + collision.Marker + " ", collision, null, null, []));
        Assert.Equal(owned, store.ReadComposerDraftWriteGuard(id));
        Assert.Null(SqliteOrchestrationEngine.RemoveReviewDraftMarker(body + body, value));

        // An imported/pasted duplicate is ordinary text. Ambiguity must never
        // authorize deleting either token using an otherwise-current revision.
        store.WriteComposerDraft(id, body + body);
        var duplicate = store.ReadComposerDraftWriteGuard(id);
        Assert.False(store.TryRemoveReviewDraftReference(id, duplicate, "", value.Id, 1, null, []));
        Assert.Equal(duplicate, store.ReadComposerDraftWriteGuard(id));
        store.WriteComposerDraft(id, body);
        Assert.True(store.TryRemoveReviewDraftReference(id, store.ReadComposerDraftWriteGuard(id), "", value.Id, 1, null, []));
        Assert.Null(store.ReadComposerDraft(id));
        Assert.Empty(store.ReadReviewDraftReferences(id));
    }

    [Fact]
    public void DesktopRefreshAddsReviewReferencesWithoutChangingThePublicVersionOrHealingFromAWorker()
    {
        using (var seed = new SqliteOrchestrationEngine(Database))
        {
            var thread = seed.CreateThread("project", "Fixture", "Keep", Selection).ThreadId;
            seed.WriteComposerDraft(thread, "keep this draft");
        }
        var version = Scalar("PRAGMA user_version;");
        using (var raw = OpenRaw())
        using (var write = raw.CreateCommand())
        {
            write.CommandText = """
                DROP TRIGGER prune_composer_review_refs_on_edit;
                DROP TRIGGER prune_composer_review_refs_on_clear;
                DROP TABLE composer_review_draft_references;
                UPDATE app_settings SET value='8:' || (SELECT schema_version FROM pragma_schema_version)
                    WHERE key='storage.desktop-initialization';
                """;
            write.ExecuteNonQuery();
        }
        using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(Database))
        {
            Assert.Equal(0L, Scalar("SELECT count(*) FROM sqlite_schema WHERE name='composer_review_draft_references';"));
            Assert.StartsWith("8:", Assert.IsType<string>(Scalar(
                "SELECT value FROM app_settings WHERE key='storage.desktop-initialization';")));
        }
        using var reopened = new SqliteOrchestrationEngine(Database);
        Assert.Equal(version, Scalar("PRAGMA user_version;"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM sqlite_schema WHERE name='composer_review_draft_references';"));
        Assert.StartsWith("12:", Assert.IsType<string>(Scalar(
            "SELECT value FROM app_settings WHERE key='storage.desktop-initialization';")));
        Assert.Equal("keep this draft", Scalar("SELECT body FROM composer_drafts;"));
    }

    [Fact]
    public void DesktopAddsSentReviewStorageAfterRevisionTenButWorkerDoesNotModifyIt()
    {
        string owner;
        using (var seed = new SqliteOrchestrationEngine(Database))
        {
            owner = seed.CreateThread("project", "Fixture", "Existing", Selection).ThreadId;
            seed.WriteComposerDraft(owner, "unchanged");
        }
        var version = Scalar("PRAGMA user_version;");
        using (var raw = OpenRaw())
        using (var write = raw.CreateCommand())
        {
            write.CommandText = """
                DROP TRIGGER IF EXISTS drop_sent_reviews_on_delete;
                DROP TABLE IF EXISTS sent_review_comments;
                UPDATE app_settings SET value='10:' || (SELECT schema_version FROM pragma_schema_version)
                    WHERE key='storage.desktop-initialization';
                """;
            write.ExecuteNonQuery();
        }
        const string count = "SELECT count(*) FROM sqlite_schema WHERE name IN ('sent_review_comments','drop_sent_reviews_on_delete');";
        using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(Database))
        {
            Assert.Equal("unchanged", worker.ReadComposerDraft(owner));
            Assert.Equal(0L, Scalar(count));
        }
        using var desktop = new SqliteOrchestrationEngine(Database);
        Assert.Equal(2L, Scalar(count));
        Assert.Equal(version, Scalar("PRAGMA user_version;"));
        Assert.StartsWith("12:", Assert.IsType<string>(desktop.ReadSetting("storage.desktop-initialization")));
        Assert.Equal("unchanged", desktop.ReadComposerDraft(owner));
    }

    private static ComposerReviewDraftReference Note(char id, char scope, bool leading)
    {
        var key = new string(id, 32);
        return new(key, new(scope, 64), $"[b.ts L4](t3-context://v1/review-comment/review-comment_{key})",
            "folder/b.ts", "@@ -4 +4 @@", "Why?", "-old\n+const x = 1;", leading, 0);
    }

    private SqliteConnection OpenRaw()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        conn.Open();
        return conn;
    }

    private object? Scalar(string sql)
    {
        using var conn = OpenRaw();
        using var command = conn.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
