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
