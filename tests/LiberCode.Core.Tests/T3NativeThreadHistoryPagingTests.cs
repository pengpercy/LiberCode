using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Native history-window counterparts to T3 threadHistoryPaging.test.ts at 15a3ce8.</summary>
public sealed class T3NativeThreadHistoryPagingTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-history-");
    private string Database => Path.Combine(_fixture.FullName, "history.db");
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ExactDurableTurnWinsWhenItsPreviousPositionNowContainsAnAlias()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var thread = store.CreateThread("fixture", "Fixture", "Alias fixture", Selection);
        var exact = store.AppendTurn(thread.ThreadId, "ordinary durable point", "", Selection);
        var alias = store.AppendTurn(thread.ThreadId, "alias point", "", Selection,
            execution: new(Selection, null, null, ApplicationRunId: exact.TurnId));
        var previous = TimelineHistoryPaging.Capture([alias, exact], 1)!.Value;
        using var reopened = new SqliteOrchestrationEngine(Database);
        var turns = reopened.GetThread(thread.ThreadId)!.Turns;
        Assert.Equal(0, TimelineHistoryPaging.Find(turns, exact.TurnId));
        Assert.Equal(0, TimelineHistoryPaging.Resolve(turns, previous));
        Assert.Equal(exact.TurnId, turns[TimelineHistoryPaging.Resolve(turns, previous)].TurnId);

        // An alias is still useful when no durable exact row exists.
        var aliasOnly = turns[1];
        var secondAlias = aliasOnly with { TurnId = "different-durable-row" };
        Assert.Equal(0, TimelineHistoryPaging.Resolve([aliasOnly, secondAlias], previous with { Position = 0 }));
    }

    [Fact]
    public void AppendsFromAnotherHandleDoNotMoveTheIndexedThreadHistoryBoundary()
    {
        using var first = new SqliteOrchestrationEngine(Database);
        var thread = first.CreateThread("fixture", "Fixture", "Indexed fixture", Selection);
        for (var i = 0; i < 20; i++)
            first.AppendTurn(thread.ThreadId, $"historyneedle note {i}", "", Selection);
        var initial = first.GetThread(thread.ThreadId)!.Turns;
        var recentStart = TimelineHistoryPaging.PageStart(initial, initial.Count, 5);
        var cursor = TimelineHistoryPaging.Capture(initial, recentStart)!.Value;
        var expectedOlder = initial.Skip(10).Take(5).Select(turn => turn.TurnId).ToArray();

        using (var other = new SqliteOrchestrationEngine(Database))
        {
            other.AppendTurn(thread.ThreadId, "historyneedle appended later", "", Selection);
            other.AppendTurn(thread.ThreadId, "historyneedle appended last", "", Selection);
        }

        using var reopened = new SqliteOrchestrationEngine(Database);
        // The existing native FTS path returns the current durable thread, not
        // a cached snapshot. Native page policy runs over the returned turns.
        var result = Assert.Single(reopened.SearchThreads("historyneedle"));
        Assert.Equal(22, result.Turns.Count);
        var end = TimelineHistoryPaging.Resolve(result.Turns, cursor);
        var start = TimelineHistoryPaging.PageStart(result.Turns, end, 5);
        Assert.Equal(expectedOlder, result.Turns.Skip(start).Take(end - start).Select(turn => turn.TurnId));
        Assert.Equal(initial[15].TurnId, result.Turns[end].TurnId);
    }

    [Fact]
    public void PersistedBackgroundOnlyHistoryKeepsAllEarlierTurnsReachableWithoutSplittingAnOversizedTurn()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var template = store.CreateThread("fixture", "Fixture", "Template", Selection);
        var large = new string('x', 110_000);
        ChatTurnRecord[] seeded = [.. Enumerable.Range(0, 170).Select(i => new ChatTurnRecord(
            $"fixture-{i}", "", i == 169 ? large : $"background {i}", "Fixture", "model", "", "",
            i == 169 ? Enumerable.Range(0, 220).Select(at =>
                new TurnActivityItem($"activity:{at}", ActivityKind.Command, "Synthetic", "", "")).ToArray() : [],
            [], Execution: new(Selection, null, null, IsAgentWake: true)))];
        const string historyId = "imported-fixture-only";
        Assert.Equal(1, store.ImportProjectHistory(template.ProjectId, _fixture.FullName,
            new ProjectConfiguration(), [template with { ThreadId = historyId, Turns = seeded }]));
        var recovered = store.GetThread(historyId)!.Turns;
        var seen = new List<string>();
        for (var end = recovered.Count; end > 0;)
        {
            var start = TimelineHistoryPaging.PageStart(recovered, end, TimelineHistoryPaging.InitialUserTurns);
            Assert.InRange(end - start, 1, TimelineHistoryPaging.MaximumPageTurns);
            seen.InsertRange(0, recovered.Skip(start).Take(end - start).Select(turn => turn.TurnId));
            end = start;
        }
        Assert.Equal(seeded.Select(turn => turn.TurnId), seen);
        Assert.Equal(220, recovered[^1].Activities.Count);
        Assert.Equal(large, recovered[^1].AssistantMarkdown);
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
