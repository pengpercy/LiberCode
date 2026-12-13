using System.Collections;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TimelineHistoryPagingTests
{
    [Fact]
    public void EarlierPagesCoverSevenHundredTurnsInOrderWithoutOverlap()
    {
        var turns = Build(730);
        var start = TimelineHistoryPaging.PageStart(turns, turns.Length, TimelineHistoryPaging.InitialUserTurns);
        Assert.Equal(720, start);
        var rendered = turns[start..].Select(turn => turn.TurnId).ToList();
        while (start > 0)
        {
            var next = TimelineHistoryPaging.PageStart(turns, start, TimelineHistoryPaging.EarlierUserTurns);
            Assert.InRange(start - next, 1, TimelineHistoryPaging.MaximumPageTurns);
            rendered.InsertRange(0, turns[next..start].Select(turn => turn.TurnId));
            start = next;
        }
        Assert.Equal(turns.Select(turn => turn.TurnId), rendered);
    }

    [Fact]
    public void IdentifiesSameCursorAfterInsertionsRevisionsAndRemoval()
    {
        var turns = Build(750);
        var cursor = Assert.IsType<TimelineHistoryPaging.Cursor>(TimelineHistoryPaging.Capture(turns, 610));
        ChatTurnRecord[] shifted = [Turn("new-first"), .. turns[..607], Turn("new-near"),
            .. turns[607..610], turns[610] with { AssistantMarkdown = "updated" }, .. turns[611..]];
        Assert.Equal(612, TimelineHistoryPaging.Resolve(shifted, cursor));

        ChatTurnRecord[] removed = [.. shifted[..612], Turn("replacement"), .. shifted[613..]];
        Assert.Equal("replacement", removed[TimelineHistoryPaging.Resolve(removed, cursor)].TurnId);
        Assert.Equal("610", turns[TimelineHistoryPaging.Resolve(turns, cursor)].TurnId);
    }

    [Fact]
    public void ProviderSettlementKeepsLocalRunCursorEvenWithInsertions()
    {
        var turns = Build(680);
        var cursor = Assert.IsType<TimelineHistoryPaging.Cursor>(TimelineHistoryPaging.Capture(turns, 540));
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "model", "high");
        ChatTurnRecord[] settled = [Turn("other"), .. turns[..540], turns[540] with
        {
            TurnId = "sqlite-id",
            Execution = new(selection, null, null, ApplicationRunId: "540")
        }, .. turns[541..]];
        Assert.Equal(541, TimelineHistoryPaging.Resolve(settled, cursor));
        Assert.Equal(541, TimelineHistoryPaging.Find(settled, "540"));
        Assert.Equal(541, TimelineHistoryPaging.Find(settled, "sqlite-id"));
    }

    [Fact]
    public void DistantExactReferenceAndReturnToTailOnlyReadBoundedProjection()
    {
        var turns = new CountingTurns(Build(1800));
        var hit = TimelineHistoryPaging.Find(turns, "27");
        Assert.Equal(27, hit);
        turns.Reset();
        var window = TimelineHistoryPaging.Around(turns, hit);
        Assert.InRange(hit, window.Start, window.End - 1);
        Assert.InRange(window.End - window.Start, 1, TimelineHistoryPaging.MaximumDetachedTurns);
        Assert.InRange(turns.Reads, 1, TimelineHistoryPaging.MaximumPageTurns);
        turns.Reset();
        var tail = TimelineHistoryPaging.PageStart(turns, turns.Count, TimelineHistoryPaging.InitialUserTurns);
        Assert.Equal(1790, tail);
        Assert.Equal(10, turns.Reads);
        Assert.Equal(-1, TimelineHistoryPaging.Find(turns, "not-present"));
    }

    [Fact]
    public void AutomationOnlyInitialProjectionDoesNotScanOldestHistory()
    {
        var turns = new CountingTurns(Build(1000).Select(turn => turn with { UserMessage = "" }).ToArray());
        Assert.Equal(1000 - TimelineHistoryPaging.MaximumPageTurns,
            TimelineHistoryPaging.PageStart(turns, turns.Count, TimelineHistoryPaging.InitialUserTurns));
        Assert.Equal(TimelineHistoryPaging.MaximumPageTurns, turns.Reads);
    }

    [Fact]
    public void NewerPageLoadsContiguousTurnsAndStopsAtUserPageSize()
    {
        var turns = Build(120);
        turns[21] = turns[21] with { UserMessage = "" };
        turns[23] = turns[23] with { UserMessage = "" };
        var end = TimelineHistoryPaging.PageEnd(turns, 20, TimelineHistoryPaging.EarlierUserTurns);
        Assert.Equal(42, end);
        Assert.Equal("41", turns[end - 1].TurnId);
        Assert.Equal(turns.Length, TimelineHistoryPaging.PageEnd(turns, 116, TimelineHistoryPaging.EarlierUserTurns));
        Assert.Equal(turns.Length, TimelineHistoryPaging.PageEnd(turns, turns.Length, TimelineHistoryPaging.EarlierUserTurns));
    }

    [Fact]
    public void NewerPageWithoutUserTurnsReadsOnlyOneBoundedPage()
    {
        var turns = new CountingTurns(Build(1000).Select(turn => turn with { UserMessage = "" }).ToArray());
        Assert.Equal(210 + TimelineHistoryPaging.MaximumPageTurns,
            TimelineHistoryPaging.PageEnd(turns, 210, TimelineHistoryPaging.EarlierUserTurns));
        Assert.Equal(TimelineHistoryPaging.MaximumPageTurns, turns.Reads);
    }

    private static ChatTurnRecord Turn(string id) => new(id, "prompt", "assistant", "codex", "model",
        "", "00:00", [], []);
    private static ChatTurnRecord[] Build(int count) => Enumerable.Range(0, count).Select(i => Turn(i.ToString())).ToArray();

    private sealed class CountingTurns(ChatTurnRecord[] turns) : IReadOnlyList<ChatTurnRecord>
    {
        public int Reads { get; private set; }
        public int Count => turns.Length;
        public ChatTurnRecord this[int index]
        {
            get
            {
                Reads++;
                return turns[index];
            }
        }
        public void Reset() => Reads = 0;
        IEnumerator<ChatTurnRecord> IEnumerable<ChatTurnRecord>.GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }
}
