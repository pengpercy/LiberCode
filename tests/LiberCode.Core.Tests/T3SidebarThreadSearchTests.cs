using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SidebarThreadSearchTests
{
    private static readonly DateTimeOffset Now = At("2026-10-23T00:00:00Z");
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void RanksWordStartsAndKeepsOverflowMessageMatches()
    {
        // T3 packages/client-runtime/src/state/threadSearch.test.ts:144 and :166.
        var entries = new[] {
            Entry("thread-1", "Fix workspace search", At("2026-10-20T00:00:00Z"), [Turn("first", "work")]),
            Entry("thread-2", "Review providers", At("2026-10-22T00:00:00Z"), [Turn("second", "work")]),
            Entry("thread-3", "WORKTREE cleanup", At("2026-09-01T00:00:00Z")),
            Entry("thread-4", "Homework notes", At("2026-10-22T00:00:00Z"), [Turn("overflow", "work")])
        };
        var search = new ThreadSearchQuery("work");
        var titles = search.RankMetadata(entries, now: Now).Select(hit => hit.Entry.Thread.ThreadId).ToArray();
        Assert.Equal(["thread-1", "thread-3", "thread-4"], titles);
        Assert.Equal(["thread-2"], new[] { entries[0], entries[1] }.Where(entry =>
            !titles.Contains(entry.Thread.ThreadId) && search.FindMessages(entry.Thread).Any()).Select(Id));

        var capped = Assert.Single(search.RankMetadata(entries, titleLimit: 1, now: Now));
        Assert.Equal("thread-1", Id(capped.Entry));
        Assert.Equal(["thread-4", "thread-2"], new[] { entries[3], entries[1] }.Where(entry =>
            Id(entry) != Id(capped.Entry) && search.FindMessages(entry.Thread).Any()).Select(Id));

        var recent = Entry("recent", "Fix workspace search", Now);
        Assert.Equal(["recent", "thread-1"], search.RankMetadata([entries[0], recent], now: Now).Select(hit => Id(hit.Entry)));
    }

    [Fact]
    public void QualifiesANameWithLocalDeviceAndProjectLabels()
    {
        // T3 :151 mapped to native local shell labels, not a remote RPC.
        var mac = Entry("thread-local", "Fix auth", Now, device: "MacBook");
        var bee = Entry("thread-other-label", "Fix auth", Now, device: "BeeBox");
        Assert.Equal(Id(bee), Id(Assert.Single(new ThreadSearchQuery("beebox auth").RankMetadata([mac, bee], now: Now)).Entry));
        Assert.Equal(2, new ThreadSearchQuery("t3code auth").RankMetadata([mac, bee], now: Now).Count);
    }

    [Fact]
    public void DeprioritizesOnlyANativeWakeWithoutAnyUserAuthoredPrompt()
    {
        // T3 :287 uses authorship timestamps; native records explicitly mark agent wakes.
        var wake = Turn("wake", "automatic", new(Model, null, null, IsAgentWake: true));
        var automated = Entry("untouched", "Automated run", Now, [wake], pinned: true, settled: true);
        var empty = Entry("empty", "Automated run", Now);
        var human = Entry("human", "Automated run", Now, [wake, Turn("user", "hello")]);
        var settled = Entry("settled", "Automated run", Now, settled: true);
        var pinned = Entry("pinned", "Automated run", Now, pinned: true);
        Assert.Equal(["pinned", "empty", "human", "settled", "untouched"],
            new ThreadSearchQuery("automated").RankMetadata([automated, empty, human, settled, pinned], now: Now)
                .Select(hit => Id(hit.Entry)));
    }

    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
    private static string Id(ThreadSearchEntry entry) => entry.Thread.ThreadId;

    private static ChatTurnRecord Turn(string id, string text, TurnExecutionInfo? execution = null) =>
        new(id, text, "", "", "", "", "", [], [], Execution: execution);

    private static ThreadSearchEntry Entry(string id, string title, DateTimeOffset at,
        IReadOnlyList<ChatTurnRecord>? turns = null, string device = "Laptop", bool pinned = false, bool settled = false) =>
        new(new(id, "project", "t3code", "T", title, device, ThreadStatus.Completed, "", Model,
            RuntimeMode.Auto, InteractionMode.Default, pinned, settled, [Model.Driver], turns ?? [])
            { LastActivityAt = at }, title, "t3code", null, null);
}
