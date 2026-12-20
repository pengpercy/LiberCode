using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Native draft storage counterparts to T3 composerDraftStore.test.ts at 15a3ce8.</summary>
public sealed class T3NativeComposerDraftStoreTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-draft-store-");
    private string Database => Path.Combine(_fixture.FullName, "drafts.db");
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void CenteredDraftWorkspaceChoiceIsScopedToExactRevisionAndClearedOnMove()
    {
        const string project = "centered-workspace";
        const string target = "other-workspace";
        var location = _fixture.CreateSubdirectory("original").FullName;
        var destination = _fixture.CreateSubdirectory("destination").FullName;
        var choice = new ProjectComposerWorkspaceChoice(location, true, "topic", "refs/heads/topic");
        using var owner = new SqliteOrchestrationEngine(Database);
        using var peer = new SqliteOrchestrationEngine(Database);
        owner.WriteSettings([($"project.location:{project}", location), ($"project.location:{target}", destination)]);
        var initial = Assert.IsType<string>(owner.WriteProjectComposerDraft(project, "owned body", null));
        var id = owner.ReadProjectComposerDraftIdentity(project)!.DraftId;
        Assert.True(owner.TryReadProjectComposerDraftWorkspaceChoice(project, id, initial, location, out var absent));
        Assert.Null(absent);
        Assert.False(peer.TryReadProjectComposerDraftWorkspaceChoice(project, id, initial, destination, out _));
        Assert.Null(peer.TryUpdateProjectComposerDraftWorkspaceChoice(project, "wrong", initial, location, choice));
        Assert.Null(peer.TryUpdateProjectComposerDraftWorkspaceChoice(project, id, initial, location,
            choice with { CanonicalRef = "refs/remotes/origin/topic" }));
        var selected = Assert.IsType<string>(owner.TryUpdateProjectComposerDraftWorkspaceChoice(project, id, initial, location, choice));
        Assert.Null(peer.TryUpdateProjectComposerDraftWorkspaceChoice(project, id, initial, location, null));
        Assert.False(peer.TryReadProjectComposerDraftWorkspaceChoice(project, id, initial, location, out _));
        using var reopened = new SqliteOrchestrationEngine(Database);
        Assert.True(reopened.TryReadProjectComposerDraftWorkspaceChoice(project, id, selected, location, out var restored));
        Assert.Equal(choice, restored);
        var edited = Assert.IsType<string>(peer.WriteProjectComposerDraft(project, "peer's newer body", selected));
        Assert.True(reopened.TryReadProjectComposerDraftWorkspaceChoice(project, id, edited, location, out var preserved));
        Assert.Equal(choice, preserved);
        foreach (var settings in new[] { "{", "{\"archived\":true}", "{\"remoteHost\":\"test\"}" })
        {
            owner.WriteSetting($"project.settings:{project}", settings);
            Assert.False(peer.TryReadProjectComposerDraftWorkspaceChoice(project, id, edited, location, out _));
            Assert.Null(peer.TryUpdateProjectComposerDraftWorkspaceChoice(project, id, edited, location, null));
        }
        owner.WriteSetting($"project.settings:{project}", "{}");
        Assert.True(owner.MoveProjectComposerDraft(project, location, target, destination, id, edited, Selection));
        Assert.False(peer.TryReadProjectComposerDraftWorkspaceChoice(project, id, edited, location, out _));
        var moved = peer.ReadProjectComposerDraft(target)!.Value;
        Assert.Equal("peer's newer body", moved.Body);
        Assert.Equal(id, peer.ReadProjectComposerDraftIdentity(target)!.DraftId);
        Assert.True(peer.TryReadProjectComposerDraftWorkspaceChoice(target, id, moved.Revision, destination, out var cleared));
        Assert.Null(cleared);
        Assert.Empty(owner.ListThreads());
        Assert.Empty(owner.ReadComposerQueue());
    }

    [Fact]
    public void DesktopRepairsMissingWorkspaceChoiceColumnWithMatchingReceiptAndWorkerDoesNot()
    {
        const string project = "old-workspace";
        var path = _fixture.CreateSubdirectory("old-checkout").FullName;
        string revision;
        string id;
        using (var seed = new SqliteOrchestrationEngine(Database))
        {
            seed.WriteSetting("project.location:" + project, path);
            revision = Assert.IsType<string>(seed.WriteProjectComposerDraft(project, "keep old draft", null));
            id = seed.ReadProjectComposerDraftIdentity(project)!.DraftId;
        }
        using var raw = OpenFixtureConnection();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = """
            ALTER TABLE project_composer_drafts DROP COLUMN workspace_choice_json;
            UPDATE app_settings SET value='12:' || (SELECT schema_version FROM pragma_schema_version)
                WHERE key='storage.desktop-initialization';
            """;
        cmd.ExecuteNonQuery();
        const string column = "SELECT COUNT(*) FROM pragma_table_info('project_composer_drafts') WHERE name = 'workspace_choice_json';";
        using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(Database))
        {
            Assert.Equal("keep old draft", worker.ReadProjectComposerDraft(project)!.Value.Body);
            Assert.False(worker.TryReadProjectComposerDraftWorkspaceChoice(project, id, revision, path, out _));
            cmd.CommandText = column;
            Assert.Equal(0L, cmd.ExecuteScalar());
        }
        using var desktop = new SqliteOrchestrationEngine(Database);
        Assert.Equal(1L, cmd.ExecuteScalar());
        Assert.Equal("keep old draft", desktop.ReadProjectComposerDraft(project)!.Value.Body);
        Assert.Equal(revision, desktop.ReadProjectComposerDraft(project)!.Value.Revision);
        Assert.Equal(id, desktop.ReadProjectComposerDraftIdentity(project)!.DraftId);
        Assert.True(desktop.TryReadProjectComposerDraftWorkspaceChoice(project, id, revision, path, out var choice));
        Assert.Null(choice);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("\"not-an-array\"")]
    [InlineData("null")]
    public async Task UnreadableAttachmentMetadataKeepsBothDraftOwnersAndCannotBeDereferenced(string malformed)
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var thread = store.CreateThread("project", "Fixture", "Existing conversation", Selection);
        var reply = store.AppendTurn(thread.ThreadId, "question", "answer", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Keep the thread text", reply.TurnId);
        var revision = store.WriteProjectComposerDraft(thread.ProjectId, "Keep the project text", null);
        using var fixtureWrite = OpenFixtureConnection();
        SetMetadata(fixtureWrite, "composer_drafts", "thread_id", thread.ThreadId, malformed);
        SetMetadata(fixtureWrite, "project_composer_drafts", "project_id", thread.ProjectId, malformed);

        var room = store.ReadFullComposerDraftState(thread.ThreadId)!.Value;
        var project = store.ReadProjectComposerDraft(thread.ProjectId)!.Value;
        Assert.Equal("Keep the thread text", room.Body);
        Assert.Equal(reply.TurnId, room.ReplyTurnId);
        Assert.Equal("Keep the project text", project.Body);
        Assert.Equal(revision, project.Revision);
        foreach (var unreadable in new[] { Assert.Single(room.Attachments), Assert.Single(project.Attachments) })
        {
            Assert.Throws<InvalidDataException>(() => store.QueuedFiles.PathFor(unreadable));
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, store.QueuedFiles.Inspect(unreadable));
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, await store.QueuedFiles.VerifyIntegrityAsync(unreadable, default));
        }
        Assert.Equal(malformed, store.ReadComposerDraftWriteGuard(thread.ThreadId).AttachmentsJson);
        using var check = fixtureWrite.CreateCommand();
        check.CommandText = "SELECT attachments_json FROM project_composer_drafts WHERE project_id='project';";
        Assert.Equal(malformed, (string?)check.ExecuteScalar());
        Assert.Empty(store.ReadComposerQueue());
    }

    [Fact]
    public async Task MalformedEntriesDoNotHideReadableDescriptorOrPersistTheSnapshotContents()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var thread = store.CreateThread("project", "Fixture", "Existing conversation", Selection);
        const string content = "Fixture file content; only the snapshot store may hold it.";
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var file = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "fixture.txt", "text/plain", bytes.Length);
        using var source = new MemoryStream(bytes, writable: false);
        await store.QueuedFiles.SaveAsync(file, source, default);
        store.WriteComposerDraft(thread.ThreadId, "Draft", attachments: [file]);
        var raw = store.ReadComposerDraftWriteGuard(thread.ThreadId).AttachmentsJson!;
        Assert.DoesNotContain(content, raw);
        Assert.DoesNotContain(store.QueuedFiles.PathFor(file), raw);
        var mixed = raw.Insert(1, "null,{\"Hash\":\"bad\",\"Name\":\"invalid\",\"MimeType\":\"text/plain\",\"SizeBytes\":\"wat\"},");
        using var fixtureWrite = OpenFixtureConnection();
        SetMetadata(fixtureWrite, "composer_drafts", "thread_id", thread.ThreadId, mixed);

        var saved = store.ReadFullComposerDraftState(thread.ThreadId)!.Value;
        Assert.Equal("Draft", saved.Body);
        Assert.Equal(2, saved.Attachments.Count);
        Assert.Equal(AttachmentSnapshotStatus.Corrupt, store.QueuedFiles.Inspect(saved.Attachments[0]));
        Assert.Equal(file, saved.Attachments[1]);
        Assert.Equal(AttachmentSnapshotStatus.Available, await store.QueuedFiles.VerifyIntegrityAsync(saved.Attachments[1], default));
        Assert.Equal(mixed, store.ReadComposerDraftWriteGuard(thread.ThreadId).AttachmentsJson);
    }

    [Fact]
    public async Task SeparateHandlesCommitDifferentThreadDraftsWithoutTouchingProjectDraftKinds()
    {
        using var first = new SqliteOrchestrationEngine(Database);
        using var second = new SqliteOrchestrationEngine(Database);
        var alpha = first.CreateThread("project", "Fixture", "Alpha", Selection);
        var beta = first.CreateThread("project", "Fixture", "Beta", Selection);
        first.WriteProjectComposerDraft(alpha.ProjectId, "ordinary project draft", null);
        first.WriteNewThreadDraft(alpha.ProjectId, "separate flyout draft", null);
        var alphaBefore = first.ReadComposerDraftWriteGuard(alpha.ThreadId);
        var betaBefore = second.ReadComposerDraftWriteGuard(beta.ThreadId);
        var results = await Task.WhenAll(
            Task.Run(() => first.TryRetryComposerDraftWrite(alpha.ThreadId, alphaBefore, "alpha draft")),
            Task.Run(() => second.TryRetryComposerDraftWrite(beta.ThreadId, betaBefore, "beta draft")));
        Assert.All(results, result => Assert.True(result));
        Assert.False(first.TryRetryComposerDraftWrite(beta.ThreadId, betaBefore, "stale overwrite"));
        using var reopened = new SqliteOrchestrationEngine(Database);
        Assert.Equal("alpha draft", reopened.ReadComposerDraft(alpha.ThreadId));
        Assert.Equal("beta draft", reopened.ReadComposerDraft(beta.ThreadId));
        Assert.Equal("ordinary project draft", reopened.ReadProjectComposerDraft(alpha.ProjectId)?.Body);
        Assert.Equal("separate flyout draft", reopened.ReadNewThreadDraft(alpha.ProjectId)?.Body);
        Assert.Empty(reopened.ReadComposerQueue());
    }

    private SqliteConnection OpenFixtureConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void SetMetadata(SqliteConnection connection, string table, string key, string owner, string data)
    {
        using var write = connection.CreateCommand();
        write.CommandText = $"UPDATE {table} SET attachments_json=$json WHERE {key}=$owner;";
        write.Parameters.AddWithValue("$json", data);
        write.Parameters.AddWithValue("$owner", owner);
        Assert.Equal(1, write.ExecuteNonQuery());
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
