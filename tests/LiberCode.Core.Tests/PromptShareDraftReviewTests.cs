using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PromptShareDraftReviewTests
{
    [Fact]
    public void ConfirmationRefusesWrongOwnerOrAnyOccupiedComposer()
    {
        var (prepared, error) = PromptShareDraftReview.Prepare("thread", "t3code://new?prompt=review+this&provider=ignored");
        var review = Assert.IsType<PromptShareDraftReview>(prepared);
        Assert.Equal(PromptSharePreviewError.None, error);
        Assert.Equal("review this", review.Preview.Body);
        var empty = new PromptShareDraftSnapshot("thread", "", false, false);

        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.ConfirmationRequired), review.Plan(default, empty));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.ConfirmationRequired), review.Plan((PromptShareDraftChoice)900, empty));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.Cancelled), review.Plan(PromptShareDraftChoice.Cancel, empty));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.DestinationChanged), review.Plan(PromptShareDraftChoice.ApplyToDraft, null));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.DestinationChanged), Confirm(empty with { ThreadId = "Thread" }));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.DraftOccupied), Confirm(empty with { Text = " " }));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.DraftOccupied), Confirm(empty with { HasReply = true }));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.DraftOccupied), Confirm(empty with { HasAttachments = true }));
        Assert.Equal(new PromptShareDraftPlan(PromptShareDraftStatus.Ready, "review this"), Confirm(empty));
        var invalid = PromptShareDraftReview.Prepare("thread", "t3code://new?prompt=%FF");
        Assert.Null(invalid.Review);
        Assert.Equal(PromptSharePreviewError.MalformedLink, invalid.Error);

        PromptShareDraftPlan Confirm(PromptShareDraftSnapshot snapshot) => review.Plan(PromptShareDraftChoice.ApplyToDraft, snapshot);
    }

    [Fact]
    public void ManualApplyWritesUnsentBodyOnlyOnceAndDoesNotReplaceOtherInstanceDraft()
    {
        var folder = Directory.CreateTempSubdirectory("lc-share-apply-");
        try
        {
            var database = Path.Combine(folder.FullName, "share.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var writer = new SqliteOrchestrationEngine(database);
            var selection = new ModelSelection("existing-provider", ProviderDriverKind.Codex, "existing-model", "");
            var thread = store.CreateThread("p", "Fixture", "Existing conversation name", selection);
            var review = Assert.IsType<PromptShareDraftReview>(PromptShareDraftReview.Prepare(thread.ThreadId,
                "https://app.t3.codes/new?prompt=Shared+title%0ABody&provider=ignored&repo=someone%2Felse").Review);
            var visible = new PromptShareDraftSnapshot(thread.ThreadId, "", false, false);

            Assert.Null(store.ReadComposerDraft(thread.ThreadId));
            Assert.Equal(PromptShareDraftStatus.ConfirmationRequired,
                store.ApplyPromptShareDraft(review, PromptShareDraftChoice.Pending, visible));
            Assert.Equal(PromptShareDraftStatus.Cancelled,
                store.ApplyPromptShareDraft(review, PromptShareDraftChoice.Cancel, visible));
            Assert.Null(store.ReadComposerDraft(thread.ThreadId));
            Assert.Equal(PromptShareDraftStatus.DestinationChanged,
                store.ApplyPromptShareDraft(review, PromptShareDraftChoice.ApplyToDraft, visible with { ThreadId = "elsewhere" }));

            // The displayed field is still empty, but another owner has already
            // written a structured draft. Atomic insertion must leave it alone.
            writer.WriteComposerDraft(thread.ThreadId, "", replyTurnId: "other-writer-reply");
            Assert.Equal(PromptShareDraftStatus.DestinationUnavailableOrOccupied, Apply());
            Assert.Equal("other-writer-reply", writer.ReadComposerDraftState(thread.ThreadId)?.ReplyTurnId);

            writer.WriteComposerDraft(thread.ThreadId, "");
            Assert.Equal(PromptShareDraftStatus.Applied, Apply());
            Assert.Equal("Shared title\nBody", writer.ReadComposerDraft(thread.ThreadId));
            Assert.Equal(PromptShareDraftStatus.DestinationUnavailableOrOccupied, Apply());
            var unchanged = Assert.Single(writer.ListThreads());
            Assert.Equal(thread.Title, unchanged.Title);
            Assert.Equal(selection, unchanged.Selection);
            Assert.Empty(unchanged.Turns);
            Assert.Empty(writer.ReadComposerQueue());

            writer.DeleteThread(thread.ThreadId);
            Assert.Equal(PromptShareDraftStatus.DestinationUnavailableOrOccupied, Apply());
            Assert.Null(store.ReadComposerDraft(thread.ThreadId));
            Assert.Empty(writer.ListThreads());

            PromptShareDraftStatus Apply() => store.ApplyPromptShareDraft(review, PromptShareDraftChoice.ApplyToDraft, visible);
        }
        finally { folder.Delete(recursive: true); }
    }
}
