using LiberCode.Contracts;
using LiberCode.Core.Persistence;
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

    private static string AddConversation(SqliteOrchestrationEngine engine, string project) =>
        engine.CreateThread(project, project, "Conversation", new("test", ProviderDriverKind.Codex, "model", ""),
            RuntimeMode.ApprovalRequired).ThreadId;

    public void Dispose() => _directory.Delete(recursive: true);
}
