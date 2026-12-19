using System.Text.Json;
using Microsoft.Data.Sqlite;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ConsumeLocalComposerDraftTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lc-consume-local-draft-");
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "fixture-model", "");

    [Fact]
    public void TheExactOwnedDraftCanBeConsumedOnlyOnce()
    {
        using var store = Open();
        using var peer = Open();
        var thread = store.CreateThread("local", "Local", "Ordinary owner", Model);
        store.WriteComposerDraft(thread.ThreadId, "See the owned quote.");
        var exact = store.ReadComposerDraftWriteGuard(thread.ThreadId);
        Assert.False(store.TryConsumeLocalComposerDraft("wrong", thread.ThreadId, exact));
        Assert.Equal(exact, peer.ReadComposerDraftWriteGuard(thread.ThreadId));
        Assert.True(peer.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, exact));
        Assert.True(string.IsNullOrEmpty(store.ReadComposerDraft(thread.ThreadId)));
        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, exact));
        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, store.ReadComposerDraftWriteGuard(thread.ThreadId)));
        Assert.Empty(store.ReadComposerQueue());
        Assert.Empty(store.GetThread(thread.ThreadId)!.Turns);
    }

    [Fact]
    public void StaleOrMetadataBearingDraftsRemainUntouched()
    {
        using var store = Open();
        using var peer = Open();
        var thread = store.CreateThread("local", "Local", "Concurrent owner", Model);
        var turn = store.AppendTurn(thread.ThreadId, "Previous", "Source reply", Model);
        store.WriteComposerDraft(thread.ThreadId, "Original");
        var stale = store.ReadComposerDraftWriteGuard(thread.ThreadId);
        peer.WriteComposerDraft(thread.ThreadId, "Peer draft");
        var newer = peer.ReadComposerDraftWriteGuard(thread.ThreadId);
        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, stale));
        Assert.Equal(newer, store.ReadComposerDraftWriteGuard(thread.ThreadId));

        peer.WriteComposerDraft(thread.ThreadId, "Peer draft", turn.TurnId);
        var withReply = peer.ReadComposerDraftWriteGuard(thread.ThreadId);
        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, withReply));
        Assert.Equal(withReply, store.ReadComposerDraftWriteGuard(thread.ThreadId));

        peer.WriteComposerDraft(thread.ThreadId, "Peer draft");
        var file = new ComposerQueueAttachment(new string('A', 64), "retained.txt", "text/plain", 10);
        Assert.True(peer.TryAppendComposerDraftAttachment(thread.ThreadId, file));
        var withFile = peer.ReadComposerDraftWriteGuard(thread.ThreadId);
        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, withFile));
        Assert.Equal(withFile, store.ReadComposerDraftWriteGuard(thread.ThreadId));
        Assert.Equal(file, Assert.Single(store.ReadFullComposerDraftState(thread.ThreadId)!.Value.Attachments));
    }

    [Fact]
    public void PersistedArchivedThreadAndUnavailableProjectCannotBeConsumed()
    {
        using var store = Open();
        using var peer = Open();
        var thread = store.CreateThread("local", "Local", "Now archived", Model);
        var project = store.CreateThread("archive-p", "Other", "Project owner", Model);
        var remote = store.CreateThread("remote-p", "Remote fixture", "Project owner", Model);
        store.WriteComposerDraft(thread.ThreadId, "Keep archived thread");
        store.WriteComposerDraft(project.ThreadId, "Keep archived project");
        store.WriteComposerDraft(remote.ThreadId, "Keep remote project");
        var threadDraft = store.ReadComposerDraftWriteGuard(thread.ThreadId);
        var projectDraft = store.ReadComposerDraftWriteGuard(project.ThreadId);
        var remoteDraft = store.ReadComposerDraftWriteGuard(remote.ThreadId);

        peer.WriteThreadUiStates([KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(false, false, true, null, false, null, null, null))]);
        peer.WriteSetting(ProjectConfiguration.SettingKey(project.ProjectId), new ProjectConfiguration { Archived = true }.Serialize());
        peer.WriteSetting(ProjectConfiguration.SettingKey(remote.ProjectId), new ProjectConfiguration { RemoteHost = "fixture-remote" }.Serialize());

        Assert.False(store.TryConsumeLocalComposerDraft(thread.ProjectId, thread.ThreadId, threadDraft));
        Assert.False(store.TryConsumeLocalComposerDraft(project.ProjectId, project.ThreadId, projectDraft));
        Assert.False(store.TryConsumeLocalComposerDraft(remote.ProjectId, remote.ThreadId, remoteDraft));
        Assert.Equal(threadDraft, peer.ReadComposerDraftWriteGuard(thread.ThreadId));
        Assert.Equal(projectDraft, peer.ReadComposerDraftWriteGuard(project.ThreadId));
        Assert.Equal(remoteDraft, peer.ReadComposerDraftWriteGuard(remote.ThreadId));
    }

    [Fact]
    public void OwnedMainBodyReplacementPreservesReplyMetadataAttachmentsAndPeers()
    {
        using var store = Open();
        using var peer = Open();
        var owner = store.CreateThread("local", "Local", "Body owner", Model);
        var other = store.CreateThread("local", "Local", "Other draft", Model);
        var turn = store.AppendTurn(owner.ThreadId, "Previous", "Source reply", Model);
        var attachment = new ComposerQueueAttachment(new string('A', 64), "retained.txt", "text/plain", 10);
        store.WriteComposerDraft(owner.ThreadId, "Before", turn.TurnId, [attachment]);
        store.WriteComposerDraft(other.ThreadId, "Peer content");
        var exact = store.ReadComposerDraftWriteGuard(owner.ThreadId);
        var otherBefore = store.ReadComposerDraftWriteGuard(other.ThreadId);
        Assert.True(SqliteOrchestrationEngine.ComposerDraftWriteGuardMatchesVisible(exact, "Before", turn.TurnId, [attachment]));
        Assert.False(SqliteOrchestrationEngine.ComposerDraftWriteGuardMatchesVisible(exact, "Before", turn.TurnId, []));
        Assert.False(store.TryReplaceOwnedLocalMainComposerDraftBody("wrong", owner.ThreadId, exact, "Suggested"));
        Assert.True(store.TryReplaceOwnedLocalMainComposerDraftBody(owner.ProjectId, owner.ThreadId, exact, "Suggested"));
        Assert.Equal(exact with { Body = "Suggested" }, peer.ReadComposerDraftWriteGuard(owner.ThreadId));
        Assert.Equal(otherBefore, peer.ReadComposerDraftWriteGuard(other.ThreadId));

        peer.WriteComposerDraft(owner.ThreadId, "Peer replacement", turn.TurnId, [attachment]);
        Assert.False(store.TryReplaceOwnedLocalMainComposerDraftBody(owner.ProjectId, owner.ThreadId, exact, "Second"));
        Assert.Equal("Peer replacement", store.ReadComposerDraft(owner.ThreadId));
        Assert.Empty(store.ReadComposerQueue());
    }

    [Theory]
    [InlineData("side")]
    [InlineData("delegated")]
    [InlineData("imported")]
    [InlineData("archived")]
    [InlineData("remote")]
    [InlineData("mismatched-payload")]
    public void OwnedMainBodyReplacementRefusesIneligibleStoredScope(string kind)
    {
        using var store = Open();
        var thread = store.CreateThread("local", "Local", "Body owner", Model);
        store.WriteComposerDraft(thread.ThreadId, "Before");
        var exact = store.ReadComposerDraftWriteGuard(thread.ThreadId);
        if (kind == "archived")
            store.WriteThreadUiStates([KeyValuePair.Create(thread.ThreadId,
                new ThreadUiState(false, false, true, null, false, null, null, null))]);
        else if (kind == "remote")
            store.WriteSetting(ProjectConfiguration.SettingKey(thread.ProjectId),
                new ProjectConfiguration { RemoteHost = "fixture.invalid" }.Serialize());
        else
        {
            using var fixture = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(_directory.FullName, "fixture.sqlite") }.ToString());
            fixture.Open();
            using var command = fixture.CreateCommand();
            command.Parameters.AddWithValue("$thread", thread.ThreadId);
            command.CommandText = kind == "delegated"
                ? "INSERT INTO delegated_tasks (task_id, parent_id, child_id, payload_json) VALUES ('fixture', 'parent', $thread, '{}');"
                : "UPDATE threads SET payload_json = $payload WHERE thread_id = $thread;";
            if (kind != "delegated")
            {
                var payload = kind switch
                {
                    "side" => thread with { LocalSideChatParentId = "parent" },
                    "imported" => thread with { ImportedConversation = new("fixture", "session", "/checkout", "", "", "") },
                    _ => thread with { ProjectId = "different-payload-project" }
                };
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(payload, LiberCodeJsonContext.Default.ThreadRecord));
            }
            command.ExecuteNonQuery();
        }

        Assert.False(store.TryReplaceOwnedLocalMainComposerDraftBody(thread.ProjectId, thread.ThreadId, exact, "Suggested"));
        Assert.Equal(exact, store.ReadComposerDraftWriteGuard(thread.ThreadId));
    }

    private SqliteOrchestrationEngine Open() => new(Path.Combine(_directory.FullName, "fixture.sqlite"));

    public void Dispose() => _directory.Delete(recursive: true);
}
