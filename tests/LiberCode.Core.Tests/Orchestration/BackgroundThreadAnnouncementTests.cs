using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.BackgroundThreadAnnouncement;

namespace LiberCode.Core.Tests.Orchestration;

public sealed class BackgroundThreadAnnouncementTests
{
    private static readonly Snapshot Login = new("env:login", "Fix login redirect", null, null, "run-1", null, null, false);
    private static readonly Snapshot Docs = Login with { Id = "env:docs", Title = "Update docs" };

    [Fact]
    public void UsesThreadTitleForExactFiveBackgroundTransitions()
    {
        var notices = Speak([Login], [Login with { Pending = Request.Approval }], [Login],
            [Login with { Pending = Request.Input }], [Login with { Terminal = Outcome.Done }],
            [Login with { RunId = "run-2", Terminal = Outcome.Failed }],
            [Login with { RunId = "run-3", Terminal = Outcome.Stopped }]);
        Assert.Equal(new[] { Kind.NeedsApproval, Kind.NeedsInput, Kind.Done, Kind.Failed, Kind.Stopped },
            notices.Select(n => n.Kind));
        Assert.All(notices, n => { Assert.Equal(Login.Id, n.ThreadId); Assert.Equal(Login.Title, n.Title); });
    }

    [Fact]
    public void AnnouncesDistinctRunsOnceEvenWithoutAWorkingFrame()
    {
        var done = Login with { Terminal = Outcome.Done };
        var notices = Speak([Login], [done], [done with { Title = "Fix the login redirect" }],
            [done with { RunId = "run-2" }], [done with { RunId = "run-3", Terminal = Outcome.RolledBack }]);
        Assert.Equal(new[] { new Notice(Kind.Done, Login.Id, Login.Title), new Notice(Kind.Done, Login.Id, Login.Title) },
            notices);
    }

    [Fact]
    public void ColdAndReconnectedSnapshotsAreSilent()
    {
        var end = Login with { Terminal = Outcome.Done };
        var request = Docs with { Pending = Request.Approval };
        Assert.Empty(Speak([end, request], [end, request], [],
            [end with { RunId = "run-2", Terminal = Outcome.Failed }, Docs with { Terminal = Outcome.Done }]));
    }

    [Fact]
    public void OpenSnoozedAndOtherActiveRunAreNotReplayed()
    {
        var previous = Next(new Dictionary<string, MemoryEntry>(), [Login, Docs], null).Memory;
        var done = Login with { Terminal = Outcome.Done };
        var stop = Docs with { RunId = "run-2", Terminal = Outcome.Stopped, Snoozed = true };
        var muted = Next(previous, [done, stop], Login.Id);
        Assert.Empty(muted.Notices);
        var active = Next(muted.Memory, [done, stop with { Snoozed = false }], null);
        Assert.Empty(active.Notices);
        var stillRunning = stop with { RunId = "run-3", Snoozed = false, ActiveRunId = "run-2" };
        var noFalseStop = Next(active.Memory, [done, stillRunning], null);
        Assert.Empty(noFalseStop.Notices);
        Assert.Empty(Next(noFalseStop.Memory, [done, stillRunning with { ActiveRunId = null }], null).Notices);
    }

    [Fact]
    public void SnoozedCompletionIsConsumedButFreshApprovalStillAnnounces()
    {
        var initial = Next(new Dictionary<string, MemoryEntry>(), [Login], null);
        var completion = Login with { Terminal = Outcome.Done, Snoozed = true };
        var muted = Next(initial.Memory, [completion], null);
        Assert.Empty(muted.Notices);
        var awake = Next(muted.Memory, [completion with { Snoozed = false }], null);
        Assert.Empty(awake.Notices);

        var approval = Login with
        {
            RunId = "run-2",
            ActiveRunId = "run-2",
            Pending = Request.Approval,
            RequestId = "run-2:approval",
            Snoozed = true,
        };
        var needsAttention = Next(awake.Memory, [approval], null);
        Assert.Equal([new Notice(Kind.NeedsApproval, Login.Id, Login.Title)], needsAttention.Notices);
        Assert.Empty(Next(needsAttention.Memory, [approval], null).Notices);
        Assert.Empty(Next(needsAttention.Memory, [approval with { Snoozed = false }], null).Notices);
        Assert.Empty(Next(awake.Memory, [approval], Login.Id).Notices);
    }

    private static Notice[] Speak(params Snapshot[][] frames)
    {
        IReadOnlyDictionary<string, MemoryEntry> previous = new Dictionary<string, MemoryEntry>();
        var notices = new List<Notice>();
        foreach (var snapshot in frames)
        {
            var result = Next(previous, snapshot, null);
            previous = result.Memory;
            notices.AddRange(result.Notices);
        }
        return [.. notices];
    }
}
