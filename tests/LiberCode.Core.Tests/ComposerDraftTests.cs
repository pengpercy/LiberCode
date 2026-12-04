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
