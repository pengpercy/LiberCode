using System.Text.Json;
using Microsoft.Data.Sqlite;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalSideQueuedFollowUpPreviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lc-side-queue-core-");
    private readonly SqliteOrchestrationEngine _store;
    private readonly SqliteOrchestrationEngine _reader;
    private readonly ThreadMailbox _mailbox;
    private readonly ModelSelection _selection = new("side-fixture", ProviderDriverKind.Codex, "fixture-model", "");
    private readonly ThreadRecord _parent, _child, _peer, _other;

    public LocalSideQueuedFollowUpPreviewTests()
    {
        var path = Path.Combine(_root.FullName, "fixture.sqlite");
        _store = new(path);
        _parent = _store.CreateThread("p", "Fixture", "Parent", _selection);
        _child = _store.CreateLocalSideChat(_parent.ThreadId, "p", "Child", _selection,
            _parent.RuntimeMode, _parent.InteractionMode)!;
        _peer = _store.CreateLocalSideChat(_parent.ThreadId, "p", "Peer", _selection,
            _parent.RuntimeMode, _parent.InteractionMode)!;
        _other = _store.CreateThread("p", "Fixture", "Other owner", _selection);
        _reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        _mailbox = new(_store);
    }

    private ThreadDelivery Accept(string text, long order, ThreadRecord? sender = null, ThreadRecord? target = null,
        bool enforce = false, bool fresh = false, string delivery = "queued")
    {
        sender ??= _parent;
        target ??= _child;
        var id = ThreadMailbox.RunIdFor(sender.ThreadId, null);
        var receipt = new ThreadDelivery(id, "message:" + id, sender.ThreadId, sender.Title, target.ThreadId,
            text, _selection, target.RuntimeMode, target.InteractionMode, fresh, delivery, ThreadStatus.Queued, order, enforce);
        _mailbox.Accept(receipt);
        return receipt;
    }

    private LocalSideQueuedFollowUpPreview Read(ThreadRecord? target = null) =>
        _reader.ReadLocalSideQueuedFollowUps(_parent.ThreadId, "p", (target ?? _child).ThreadId);

    [Fact]
    public void ExactOwnQueuedReceiptsAreOrderedAndNeverBorrowPeersOrAgents()
    {
        var later = Accept("later", 50);
        var earlier = Accept("earlier", 10);
        var peer = Accept("different child", 1, target: _peer);
        var other = Accept("different sender", 2, sender: _other);
        var agent = Accept("agent delivery", 3, enforce: true);
        var fresh = Accept("fresh context delivery", 4, fresh: true);
        var restarted = Accept("non-queue delivery", 5, delivery: "restarted");
        var preview = Read();
        Assert.False(preview.HasMore);
        Assert.Equal(new[] { earlier.RunId, later.RunId }, preview.Rows.Select(row => row.RunId));
        Assert.Equal(new[] { "earlier", "later" }, preview.Rows.Select(row => row.Message));
        Assert.Equal(peer.RunId, Assert.Single(Read(_peer).Rows).RunId);
        Assert.Empty(_reader.ReadLocalSideQueuedFollowUps(_other.ThreadId, "p", _child.ThreadId).Rows);
        Assert.Empty(_reader.ReadLocalSideQueuedFollowUps(_parent.ThreadId, "other", _child.ThreadId).Rows);
        Assert.Empty(_reader.ReadLocalSideQueuedFollowUps(_parent.ThreadId, "p", _parent.ThreadId).Rows);
        Assert.All(new[] { earlier, later, peer, other, agent, fresh, restarted }, receipt =>
            Assert.Equal(receipt, _mailbox.Get(receipt.RunId)));
    }

    [Fact]
    public void ExistingPeerClaimAndCancelRetireOnlyExactReceipt()
    {
        var claim = Accept("claim next", 1);
        var cancel = Accept("cancel next", 2);
        var peer = Accept("peer stays", 3, target: _peer);
        Assert.Equal(2, Read().Rows.Count);
        Assert.True(_mailbox.TryStart(claim.RunId));
        Assert.Equal(cancel.RunId, Assert.Single(Read().Rows).RunId);
        _mailbox.CancelIfQueued(cancel.RunId);
        Assert.Empty(Read().Rows);
        Assert.Equal(peer.RunId, Assert.Single(Read(_peer).Rows).RunId);
        Assert.Equal(ThreadStatus.Starting, _mailbox.Get(claim.RunId)!.Status);
        Assert.Equal(ThreadStatus.Cancelled, _mailbox.Get(cancel.RunId)!.Status);
        Assert.Equal(peer, _mailbox.Get(peer.RunId));
        Assert.Empty(_reader.ReadComposerQueue());
        Assert.All(_reader.ListThreads(), row => Assert.Empty(row.Turns));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedParentOrChildRetiresPreviewWithoutCancellingReceipt(bool parent)
    {
        var row = Accept("untouched", 1);
        Assert.Single(Read().Rows);
        var id = parent ? _parent.ThreadId : _child.ThreadId;
        var ui = _store.ReadThreadUiStates().GetValueOrDefault(id) ??
            new ThreadUiState(false, false, false, null, true, null, null, null);
        _store.WriteThreadUiStates([KeyValuePair.Create(id, ui with { IsArchived = true })]);
        Assert.Empty(Read().Rows);
        Assert.Equal(row, _mailbox.Get(row.RunId));
    }

    [Fact]
    public void RemoteOrArchivedProjectRetiresPreviewWithoutCancellingReceipt()
    {
        var row = Accept("untouched", 1);
        Assert.Single(Read().Rows);
        _store.WriteSetting("project.settings:p", """{"remoteHost":"synthetic-remote"}""");
        Assert.Empty(Read().Rows);
        _store.WriteSetting("project.settings:p", """{"archived":true}""");
        Assert.Empty(Read().Rows);
        Assert.Equal(row, _mailbox.Get(row.RunId));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ImportedOrDelegatedParentOrChildRetiresPreview(bool parent, bool delegated)
    {
        var row = Accept("untouched", 1);
        Assert.Single(Read().Rows);
        var thread = parent ? _parent : _child;
        // Private synthetic fixture, not a real import or delegation execution.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(_root.FullName, "fixture.sqlite") }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$thread", thread.ThreadId);
        if (delegated)
            command.CommandText = "INSERT INTO delegated_tasks(task_id,parent_id,child_id,payload_json) VALUES ('fixture','other',$thread,'{}');";
        else
        {
            command.CommandText = "UPDATE threads SET payload_json=$payload WHERE thread_id=$thread;";
            var imported = thread with { ImportedConversation = new("fixture", "session", "/checkout", "", "", "") };
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(imported, LiberCodeJsonContext.Default.ThreadRecord));
        }
        Assert.Equal(1, command.ExecuteNonQuery());
        Assert.Empty(Read().Rows);
        Assert.Equal(row, _mailbox.Get(row.RunId));
    }

    [Fact]
    public void BoundedPreviewPreservesOrderAndExplicitlyReportsRemainder()
    {
        // Cut would bisect the supplementary character at the exact UTF-16 cap.
        var firstText = new string('a', 4094) + "🚀" + "tail";
        var first = Accept(firstText, 0);
        for (var i = 1; i <= 32; i++) Accept($"message {i}", i);
        var preview = Read();
        Assert.True(preview.HasMore);
        Assert.Equal(32, preview.Rows.Count);
        Assert.Equal(first.RunId, preview.Rows[0].RunId);
        Assert.Equal(new string('a', 4094) + "…", preview.Rows[0].Message);
        Assert.Equal("message 31", preview.Rows[^1].Message);
        Assert.Equal(firstText, _mailbox.Get(first.RunId)!.Message);
        _mailbox.CancelIfQueued(first.RunId);
        preview = Read();
        Assert.False(preview.HasMore);
        Assert.Equal("message 32", preview.Rows[^1].Message);
    }

    [Fact]
    public void OversizedPersistedReceiptCannotMaterializeAVisiblePartialProjection()
    {
        var ordinary = Accept("ordinary", 1);
        var oversized = Accept(new string('雪', 150_000), 2);
        Assert.Empty(Read().Rows);
        Assert.Equal(ThreadStatus.Queued, _mailbox.Get(ordinary.RunId)!.Status);
        Assert.Equal(ThreadStatus.Queued, _mailbox.Get(oversized.RunId)!.Status);
        _mailbox.CancelIfQueued(oversized.RunId);
        Assert.Equal(ordinary.RunId, Assert.Single(Read().Rows).RunId);
    }

    public void Dispose()
    {
        _reader.Dispose();
        _store.Dispose();
        _root.Delete(recursive: true);
    }
}
