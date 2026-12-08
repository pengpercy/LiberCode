using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeThreadFindProjectionTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void RefindPreservesPrecisePlanOccurrenceWhenLeadingTextAndEarlierItemsChange()
    {
        var root = Directory.CreateTempSubdirectory("libercode-find-items-");
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var id = db.CreateThread("local", "Local", "Fixture", Selection).ThreadId;
            db.AppendTurn(id, "user needle", "assistant needle", Selection,
                activities: [Plan("exact-plan", "# needle\nneedle plus needle")]);
            var row = Assert.Single(db.GetThread(id)!.Turns);
            var before = Scan(row);
            var selected = Assert.Single(before, hit => hit.PlanItemId == "exact-plan" && !hit.IsPlanTitle && hit.Occurrence == 1);
            var after = Scan(row with
            {
                Activities = [Plan("other-plan", "needle"), Plan("exact-plan", "# revised needle\nintro for needle plus needle")]
            });
            var index = Array.FindIndex(after, hit => hit.MatchesSameVisibleOccurrence(selected));
            Assert.True(index > 0);
            var preserved = after[index];
            Assert.Equal("exact-plan", preserved.PlanItemId);
            Assert.Equal(1, preserved.Occurrence);
            Assert.NotEqual(selected.Offset, preserved.Offset);
            Assert.NotEqual(selected.PlanActivityIndex, preserved.PlanActivityIndex);
            Assert.False(preserved.MatchesSameVisibleOccurrence(selected with { IsPlanTitle = true }));
            Assert.False(preserved.MatchesSameVisibleOccurrence(selected with { TurnId = "another-turn" }));
            Assert.False(preserved.MatchesSameVisibleOccurrence(selected with { PlanItemId = "other-plan" }));
            Assert.False(preserved.MatchesSameVisibleOccurrence(selected with { Occurrence = 0 }));
            Assert.Equal(after[^1], after[ThreadFindFeedback.Step(index, after.Length, 1)]);
            Assert.Equal(after[0], after[ThreadFindFeedback.Step(after.Length - 1, after.Length, 1)]);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void FindsAnEarlierStoredTurnInExactConversationAndDoesNotReadSiblingOrDeletedThread()
    {
        var root = Directory.CreateTempSubdirectory("libercode-find-scope-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var writer = new SqliteOrchestrationEngine(path);
            var owner = writer.CreateThread("local", "Local", "Owner", Selection);
            var sibling = writer.CreateThread("local", "Local", "Sibling", Selection);
            var target = writer.AppendTurn(owner.ThreadId, "finding needle", "helper", Selection);
            for (var index = 0; index < 70; index++)
                writer.AppendTurn(owner.ThreadId, $"Unrelated {index}", "", Selection);
            writer.AppendTurn(sibling.ThreadId, "Nothing", "[documentation](https://example.invalid/needle)", Selection);

            using var reader = new SqliteOrchestrationEngine(path);
            var result = Assert.Single(reader.GetThread(owner.ThreadId)!.Turns.SelectMany(Scan));
            Assert.Equal(target.TurnId, result.TurnId);
            Assert.True(result.IsUser);
            Assert.Equal(8, result.Offset);
            Assert.Empty(reader.GetThread(sibling.ThreadId)!.Turns.SelectMany(Scan));
            writer.DeleteThread(owner.ThreadId);
            Assert.Null(reader.GetThread(owner.ThreadId));
            Assert.NotNull(reader.GetThread(sibling.ThreadId));
        }
        finally { root.Delete(recursive: true); }
    }

    private static TurnActivityItem Plan(string id, string markdown) =>
        new(id, ActivityKind.Plan, "", "", "time",
            Plan: new(ProviderTurnPlanKind.Proposal, id, "", [], markdown));

    private static ThreadFindHit[] Scan(ChatTurnRecord row) =>
        ThreadFind.TranscriptHits(row.TurnId, row.UserMessage, row.AssistantMarkdown, [], row.Activities,
            row.ReferencedFiles, row.Attachments ?? [], [], text => text, "needle", CancellationToken.None).ToArray();
}
