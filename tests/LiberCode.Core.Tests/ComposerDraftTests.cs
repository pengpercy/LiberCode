using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerDraftTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-drafts-");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_directory.FullName, "workspace.db"));

    [Fact]
    public async Task BackgroundAttachmentAppendsToTheOriginalConversationWithoutReplacingItsDraft()
    {
        using var engine = Open();
        var original = AddConversation(engine, "first");
        var other = AddConversation(engine, "second");
        var turn = engine.AppendTurn(original, "prior question", "prior answer", engine.GetThread(original)!.Selection);
        engine.WriteComposerDraft(original, "Edited while file was copying", turn.TurnId);
        engine.WriteComposerDraft(other, "Leave untouched");

        byte[] bytes = [4, 7, 9];
        var file = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "original.txt", "application/octet-stream", bytes.Length);
        using var buffer = new MemoryStream(bytes, writable: false);
        await engine.QueuedFiles.SaveAsync(file, buffer, CancellationToken.None);
        Assert.True(engine.TryAppendComposerDraftAttachment(original, file));
        Assert.False(engine.TryAppendComposerDraftAttachment(original, file));
        var separateName = file with { Name = "same-bytes-different-name.txt" };
        Assert.True(engine.TryAppendComposerDraftAttachment(original, separateName));
        Assert.False(engine.TryAppendComposerDraftAttachment("discarded-conversation", file));

        using var reopened = Open();
        var draft = reopened.ReadFullComposerDraftState(original)!.Value;
        Assert.Equal("Edited while file was copying", draft.Body);
        Assert.Equal(turn.TurnId, draft.ReplyTurnId);
        Assert.Equal([file, separateName], draft.Attachments);
        Assert.Equal("Leave untouched", reopened.ReadComposerDraft(other));
        Assert.Empty(reopened.ReadFullComposerDraftState(other)!.Value.Attachments);
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Contains(file.Hash, reopened.ReadReferencedComposerFiles());
        reopened.DeleteThread(original);
        Assert.DoesNotContain(file.Hash, reopened.ReadReferencedComposerFiles());
        Assert.False(reopened.TryAppendComposerDraftAttachment(original, file));
    }

    [Fact]
    public void BackgroundAttachmentCanStartAnAttachmentOnlyDraft()
    {
        using var engine = Open();
        var original = AddConversation(engine, "first");
        var attachment = new ComposerQueueAttachment(new string('A', 64), "photo.png", "image/png", 12);
        Assert.True(engine.TryAppendComposerDraftAttachment(original, attachment));
        using var reopened = Open();
        var draft = reopened.ReadFullComposerDraftState(original)!.Value;
        Assert.Equal("", draft.Body);
        Assert.Null(draft.ReplyTurnId);
        Assert.Equal(attachment, Assert.Single(draft.Attachments));
        Assert.Empty(reopened.GetThread(original)!.Turns);
        Assert.Empty(reopened.ReadComposerQueue());
    }

    [Fact]
    public async Task ProjectAttachmentOnlyDraftKeepsItsPrivateSnapshotUntilItsLastOwnerIsRemoved()
    {
        var bytes = new byte[] { 3, 2, 1 };
        var attachment = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "照片 🧪.png", "image/png", bytes.Length);
        using (var engine = Open())
        {
            engine.WriteSetting("project.location:first", _directory.FullName);
            using var stream = new MemoryStream(bytes, writable: false);
            await engine.QueuedFiles.SaveAsync(attachment, stream, CancellationToken.None);
            Assert.NotNull(engine.WriteProjectComposerDraft("first", "", previousRevision: null, [attachment]));
        }

        using var reopened = Open();
        var draft = reopened.ReadProjectComposerDraft("first")!.Value;
        Assert.Empty(draft.Body);
        Assert.Equal(attachment, Assert.Single(draft.Attachments));
        Assert.True(await reopened.QueuedFiles.VerifyAsync(attachment, CancellationToken.None));
        Assert.Contains(attachment.Hash, reopened.ReadReferencedComposerFiles());
        Assert.Empty(reopened.ListThreads());
        Assert.Empty(reopened.SearchThreads("照片"));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.False(reopened.ConsumeProjectComposerDraft("first", "", draft.Revision));
        Assert.True(reopened.ConsumeProjectComposerDraft("first", "", draft.Revision, [attachment]));
        Assert.DoesNotContain(attachment.Hash, reopened.ReadReferencedComposerFiles());
    }

    [Fact]
    public void LateProjectAttachmentsAdvanceTheRevisionWithoutOverwritingTextOrResurrectingDeletedProjects()
    {
        using var engine = Open();
        using var other = Open();
        engine.WriteSetting("project.location:first", _directory.FullName);
        engine.WriteSetting("project.location:second", _directory.FullName);
        engine.WriteNewThreadDraft("first", "Flyout", previousRevision: null);
        var prior = new ComposerQueueAttachment(new string('A', 64), "old.png", "image/png", 12);
        var late = new ComposerQueueAttachment(new string('B', 64), "迟到 🧪.txt", "application/octet-stream", 10);
        var revision = engine.WriteProjectComposerDraft("first", "  Text  ", previousRevision: null, [prior]);
        var next = other.TryAppendProjectComposerDraftAttachment("first", late);
        Assert.NotNull(next);
        Assert.NotEqual(revision, next);
        Assert.Null(other.TryAppendProjectComposerDraftAttachment("first", late));
        Assert.False(engine.ConsumeProjectComposerDraft("first", "  Text  ", revision!, [prior]));
        Assert.False(engine.ConsumeProjectComposerDraft("first", "  Text  ", next!, [late, prior]));
        var draft = engine.ReadProjectComposerDraft("first")!.Value;
        Assert.Equal("  Text  ", draft.Body);
        Assert.Equal([prior, late], draft.Attachments);
        Assert.Equal("Flyout", engine.ReadNewThreadDraft("first")?.Body);
        Assert.Null(engine.ReadProjectComposerDraft("second"));
        Assert.True(engine.ConsumeProjectComposerDraft("first", draft.Body, next!, [prior, late]));
        Assert.NotNull(other.TryAppendProjectComposerDraftAttachment("first", late));
        engine.DeleteProject("first");
        Assert.Null(other.TryAppendProjectComposerDraftAttachment("first", late));
        Assert.Null(engine.ReadProjectComposerDraft("first"));
        Assert.DoesNotContain(late.Hash, engine.ReadReferencedComposerFiles());
    }

    [Fact]
    public void ProjectComposerAttachmentMigrationPreservesExistingTextAndRevision()
    {
        string revision;
        using (var engine = Open())
        {
            engine.WriteSetting("project.location:first", _directory.FullName);
            revision = engine.WriteProjectComposerDraft("first", "  old body  ", previousRevision: null)!;
            using var old = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(_directory.FullName, "workspace.db") }.ToString());
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = "ALTER TABLE project_composer_drafts DROP COLUMN attachments_json;";
            cmd.ExecuteNonQuery();
        }
        using var migrated = Open();
        var draft = migrated.ReadProjectComposerDraft("first")!.Value;
        Assert.Equal("  old body  ", draft.Body);
        Assert.Equal(revision, draft.Revision);
        Assert.Empty(draft.Attachments);
    }

    [Fact]
    public void ProjectComposerDraftsAreIsolatedFromTheNewThreadFlyoutAndConversationDrafts()
    {
        const string body = "  主输入框 📝\nSecond line  ";
        string existing;
        using (var engine = Open())
        {
            engine.WriteSetting("project.location:first", _directory.FullName);
            engine.WriteSetting("project.location:second", _directory.FullName);
            existing = AddConversation(engine, "first");
            engine.WriteProjectComposerDraft("first", body, previousRevision: null);
            engine.WriteProjectComposerDraft("second", "Other project", previousRevision: null);
            engine.WriteNewThreadDraft("first", "Flyout", previousRevision: null);
            engine.WriteComposerDraft(existing, "Existing conversation");
        }
        using var reopened = Open();
        Assert.Equal(body, reopened.ReadProjectComposerDraft("first")?.Body);
        Assert.Equal("Other project", reopened.ReadProjectComposerDraft("second")?.Body);
        Assert.Equal("Flyout", reopened.ReadNewThreadDraft("first")?.Body);
        Assert.Equal("Existing conversation", reopened.ReadComposerDraft(existing));
        Assert.Single(reopened.ListThreads());
        Assert.Empty(reopened.GetThread(existing)!.Turns);
        Assert.Empty(reopened.SearchThreads("Second line"));
        Assert.Empty(reopened.ReadComposerQueue());
    }

    [Fact]
    public void SubmittingProjectTextConsumesOnlyItsExactSavedRevision()
    {
        using var engine = Open();
        using var other = Open();
        engine.WriteSetting("project.location:first", _directory.FullName);
        var first = engine.WriteProjectComposerDraft("first", "  Same body  ", previousRevision: null)!;
        var newer = other.WriteProjectComposerDraft("first", "  Same body  ", first)!;
        Assert.False(engine.ConsumeProjectComposerDraft("first", "  Same body  ", first));
        Assert.False(engine.ConsumeProjectComposerDraft("first", "Same body", newer));
        Assert.Equal(newer, engine.ReadProjectComposerDraft("first")?.Revision);
        Assert.True(engine.ConsumeProjectComposerDraft("first", "  Same body  ", newer));
        Assert.Null(engine.ReadProjectComposerDraft("first"));
    }

    [Fact]
    public void MovingOrDeletingProjectDraftsCannotRecreateDeletedProjectsOrClearNewerText()
    {
        using var engine = Open();
        using var other = Open();
        engine.WriteSetting("project.location:first", _directory.FullName);
        var old = engine.WriteProjectComposerDraft("first", "previous", previousRevision: null);
        var newer = other.WriteProjectComposerDraft("first", "newer", old);
        engine.WriteProjectComposerDraft("first", "", old);
        Assert.Equal("newer", engine.ReadProjectComposerDraft("first")?.Body);
        engine.WriteProjectComposerDraft("first", "", newer);
        Assert.Null(engine.ReadProjectComposerDraft("first"));
        engine.WriteProjectComposerDraft("first", "will be removed", previousRevision: null);
        engine.DeleteProject("first");
        Assert.Null(other.WriteProjectComposerDraft("first", "late edit", newer));
        Assert.Null(engine.ReadProjectComposerDraft("first"));
    }

    [Fact]
    public void NewThreadDraftsPersistByProjectWithoutCreatingASession()
    {
        const string first = "  中文 📝\nsecond line\t  ";
        using (var engine = Open())
        {
            engine.WriteSetting("project.location:alpha", _directory.FullName);
            engine.WriteSetting("project.location:beta", _directory.FullName);
            Assert.NotNull(engine.WriteNewThreadDraft("alpha", first, previousRevision: null));
            Assert.NotNull(engine.WriteNewThreadDraft("beta", "Other project", previousRevision: null));
        }
        using var reopened = Open();
        Assert.Equal(first, reopened.ReadNewThreadDraft("alpha")?.Body);
        Assert.Equal("Other project", reopened.ReadNewThreadDraft("beta")?.Body);
        Assert.Empty(reopened.ListThreads());
        Assert.Empty(reopened.SearchThreads("second"));
    }

    [Fact]
    public void CreatingAThreadTransfersTheExactNewThreadDraftWithoutSendingIt()
    {
        using var engine = Open();
        var id = AddConversation(engine, "alpha");
        const string body = "  new input\n";
        var revision = engine.WriteNewThreadDraft("alpha", body, previousRevision: null);
        Assert.True(engine.TransferNewThreadDraft("alpha", id, body, revision));
        Assert.Null(engine.ReadNewThreadDraft("alpha"));
        Assert.Equal(body, engine.ReadComposerDraft(id));
        Assert.Empty(engine.GetThread(id)!.Turns);
        Assert.Empty(engine.ReadComposerQueue());
    }

    [Fact]
    public void TransferAndClearDoNotConsumeAnotherWritersNewerDraft()
    {
        using var engine = Open();
        using var other = Open();
        var id = AddConversation(engine, "alpha");
        var firstRevision = engine.WriteNewThreadDraft("alpha", "same body", previousRevision: null);
        var secondRevision = other.WriteNewThreadDraft("alpha", "same body", firstRevision);
        Assert.NotEqual(firstRevision, secondRevision);
        Assert.True(engine.TransferNewThreadDraft("alpha", id, "same body", firstRevision));
        Assert.Equal(secondRevision, engine.ReadNewThreadDraft("alpha")?.Revision);
        engine.WriteNewThreadDraft("alpha", "", firstRevision);
        Assert.Equal(secondRevision, engine.ReadNewThreadDraft("alpha")?.Revision);
        engine.WriteNewThreadDraft("alpha", "", secondRevision);
        Assert.Null(engine.ReadNewThreadDraft("alpha"));
    }

    [Fact]
    public void TransferRejectsDifferentProjectsOrExistingThreadDraftsAndDeletionRejectsLateSaves()
    {
        using var engine = Open();
        using var other = Open();
        var local = AddConversation(engine, "alpha");
        var unrelated = AddConversation(engine, "beta");
        engine.WriteComposerDraft(local, "already in this conversation");
        var revision = engine.WriteNewThreadDraft("alpha", "unsent new conversation", previousRevision: null);
        Assert.False(engine.TransferNewThreadDraft("alpha", unrelated, "unsent new conversation", revision));
        Assert.False(engine.TransferNewThreadDraft("alpha", local, "unsent new conversation", revision));
        Assert.Equal(revision, engine.ReadNewThreadDraft("alpha")?.Revision);
        Assert.Equal("already in this conversation", engine.ReadComposerDraft(local));
        Assert.Null(engine.ReadComposerDraft(unrelated));
        engine.DeleteProject("alpha");
        Assert.Null(other.WriteNewThreadDraft("alpha", "late callback", revision));
        Assert.Null(engine.ReadNewThreadDraft("alpha"));
    }

    [Fact]
    public void ReopensIndependentDraftsWithoutPublishingThemToHistoryOrSearch()
    {
        string first;
        string second;
        const string latest = "  Revision 📝\nsecond line\n";
        using (var engine = Open())
        {
            first = AddConversation(engine, "sample");
            second = AddConversation(engine, "sample");
            engine.WriteComposerDraft(first, "Previous");
            engine.WriteComposerDraft(second, "Separate draft");
            engine.WriteComposerDraft(first, latest);
        }

        using var reopened = Open();
        Assert.Equal(latest, reopened.ReadComposerDraft(first));
        Assert.Equal("Separate draft", reopened.ReadComposerDraft(second));
        Assert.Empty(reopened.GetThread(first)!.Turns);
        Assert.Empty(reopened.SearchThreads("Revision"));
    }

    [Fact]
    public void ClearingOneDraftDoesNotTouchAnother()
    {
        using var engine = Open();
        var first = AddConversation(engine, "sample");
        var second = AddConversation(engine, "sample");
        engine.WriteComposerDraft(first, "draft to clear");
        engine.WriteComposerDraft(second, "draft to keep");
        engine.WriteComposerDraft(first, "");

        Assert.Null(engine.ReadComposerDraft(first));
        Assert.Equal("draft to keep", engine.ReadComposerDraft(second));
    }

    [Fact]
    public void DeletingThreadsOrProjectsRemovesTheirDraftsAndRejectsLateWrites()
    {
        using var engine = Open();
        using var otherConnection = Open();
        var first = AddConversation(engine, "removed");
        var second = AddConversation(engine, "removed");
        var retained = AddConversation(engine, "retained");
        foreach (var id in new[] { first, second, retained })
            engine.WriteComposerDraft(id, "unsent");

        engine.DeleteThread(first);
        otherConnection.WriteComposerDraft(first, "late edit");
        Assert.Null(engine.ReadComposerDraft(first));

        engine.DeleteProjects(["removed"]);
        otherConnection.WriteComposerDraft(second, "late edit");
        otherConnection.WriteComposerDraft("draft:retained", "never a persisted thread");
        Assert.Null(engine.ReadComposerDraft(second));
        Assert.Null(engine.ReadComposerDraft("draft:retained"));
        Assert.Equal("unsent", engine.ReadComposerDraft(retained));
    }

    [Fact]
    public void PersistsReplyOnlyDraftsAndClearsReferencesWithoutDroppingText()
    {
        string conversation;
        string turnId;
        using (var engine = Open())
        {
            conversation = AddConversation(engine, "sample");
            var model = engine.GetThread(conversation)!.Selection;
            turnId = engine.AppendTurn(conversation, "Original question", "Original response", model).TurnId;
            engine.WriteComposerDraft(conversation, "", turnId);
        }

        using var reopened = Open();
        Assert.Equal(("", turnId), reopened.ReadComposerDraftState(conversation));
        Assert.Single(reopened.GetThread(conversation)!.Turns);
        reopened.WriteComposerDraft(conversation, "Unsent response", turnId);
        reopened.WriteComposerDraft(conversation, "Unsent response");
        Assert.Equal(("Unsent response", (string?)null), reopened.ReadComposerDraftState(conversation));
        reopened.WriteComposerDraft(conversation, "");
        Assert.Null(reopened.ReadComposerDraftState(conversation));
    }

    [Fact]
    public void OpeningTheOldTableMigrationPreservesExistingDraftText()
    {
        var path = Path.Combine(_directory.FullName, "workspace.db");
        string conversation;
        using (var old = Open())
        {
            conversation = AddConversation(old, "sample");
            old.WriteComposerDraft(conversation, "Old unsent text");
            // Recreate the schema layout from the previous release.
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE composer_drafts DROP COLUMN reply_turn_id;";
            cmd.ExecuteNonQuery();
        }

        using var migrated = Open();
        Assert.Equal(("Old unsent text", (string?)null), migrated.ReadComposerDraftState(conversation));
    }

    [Fact]
    public void RecalledTextIsSavedAsANewDraftWithoutReplacingTextReplyOrFileDrafts()
    {
        using var engine = Open();
        using var otherConnection = Open();
        var id = AddConversation(engine, "sample");
        const string original = "  preserve indentation\nexact text  ";
        var turn = engine.AppendTurn(id, original, "answer", engine.GetThread(id)!.Selection);
        Assert.True(engine.TryInsertRecalledComposerText(id, original));
        Assert.False(otherConnection.TryInsertRecalledComposerText(id, "different draft"));
        Assert.Equal(original, otherConnection.ReadComposerDraft(id));

        otherConnection.WriteComposerDraft(id, "", replyTurnId: turn.TurnId);
        Assert.False(engine.TryInsertRecalledComposerText(id, original));
        Assert.Equal(("", turn.TurnId), engine.ReadComposerDraftState(id));
        otherConnection.WriteComposerDraft(id, "", attachments: [new(new string('A', 64), "test.txt", "text/plain", 6)]);
        Assert.False(engine.TryInsertRecalledComposerText(id, original));
        Assert.Single(engine.ReadFullComposerDraftState(id)!.Value.Attachments);

        var unchanged = Assert.Single(engine.GetThread(id)!.Turns);
        Assert.Equal(turn.TurnId, unchanged.TurnId);
        Assert.Equal(original, unchanged.UserMessage);
        Assert.Equal("answer", unchanged.AssistantMarkdown);
        Assert.Empty(engine.ReadComposerQueue());
        engine.DeleteThread(id);
        Assert.False(otherConnection.TryInsertRecalledComposerText(id, original));
    }

    private static string AddConversation(SqliteOrchestrationEngine engine, string project) =>
        engine.CreateThread(project, project, "Conversation", new("test", ProviderDriverKind.Codex, "model", ""),
            RuntimeMode.ApprovalRequired).ThreadId;

    public void Dispose() => _directory.Delete(recursive: true);
}
