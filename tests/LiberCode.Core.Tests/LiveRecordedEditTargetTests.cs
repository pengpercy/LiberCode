using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LiveRecordedEditTargetTests
{
    [Fact]
    public void FrozenLiveTargetRetainsItsIdentityUntilItsOwnExactFileItemCompletes()
    {
        var target = new LiveRecordedEditTarget("child", "run", "edit");
        var updated = new DateTimeOffset(2026, 10, 28, 0, 0, 0, TimeSpan.Zero);
        var running = new LiveRecordedEditObservation("child", "run", "edit", ActivityKind.FileEdit,
            TurnActivityLifecycle.Running, updated);
        Assert.Same(target, target.Resolve(running));
        var completed = running with { Lifecycle = TurnActivityLifecycle.Completed };
        Assert.Equal(target with { Revision = "2026-10-28T00:00:00.000Z" }, target.Resolve(completed));
        Assert.Same(target, target.Resolve(completed with { ThreadId = "other" }));
        Assert.Same(target, target.Resolve(null));
        Assert.Same(target, target.Resolve(completed with { RunId = "other" }));
        Assert.Same(target, target.Resolve(completed with { ItemId = "other" }));
        Assert.Same(target, target.Resolve(completed with { Kind = ActivityKind.Command }));
        Assert.Same(target, target.Resolve(completed with { Lifecycle = TurnActivityLifecycle.Failed }));
        var sealedTarget = target.Resolve(completed);
        Assert.Same(sealedTarget, sealedTarget.Resolve(completed with { UpdatedAt = updated.AddSeconds(1) }));
    }
}
