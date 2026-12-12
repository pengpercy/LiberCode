using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderStartupReceiptTests
{
    [Fact]
    public void TwoConnectionsPreserveTheSameRunAcrossSafeFallbackAndStopIsAnExactWriteFence()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-provider-startup-lease-");
        try
        {
            var file = Path.Combine(folder.FullName, "fixture.sqlite");
            using var first = new SqliteOrchestrationEngine(file);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var select = new ModelSelection("codex-fixture", ProviderDriverKind.Codex, "fixture", "");
            var owner = first.CreateThread("fixture", "Fixture", "Native startup across windows", select);
            const string route = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
            var id = Guid.NewGuid().ToString("N");
            var starting = first.TryReserveProviderStartup(owner.ThreadId, id, route);
            Assert.NotNull(starting);
            Assert.Equal(starting, observer.ReadProviderStartup(owner.ThreadId));
            Assert.Null(observer.TryReserveProviderStartup(owner.ThreadId, Guid.NewGuid().ToString("N"), route));

            var fallback = first.TryAdvanceProviderStartup(starting);
            Assert.NotNull(fallback);
            Assert.Equal((id, 2, ProviderStartupPhase.Starting), (fallback.RunId, fallback.Attempt, fallback.Phase));
            Assert.Equal(fallback, observer.ReadProviderStartup(owner.ThreadId));
            Assert.Null(first.TryAdvanceProviderStartup(starting));
            Assert.Null(first.TryMarkProviderStartupWrite(starting));
            Assert.Empty(observer.GetThread(owner.ThreadId)!.Turns);

            var stopped = observer.TryStopBeforeProviderStartupWrite(fallback);
            Assert.NotNull(stopped);
            Assert.Equal(ProviderStartupPhase.StoppedBeforeWrite, stopped.Phase);
            Assert.Null(first.TryMarkProviderStartupWrite(fallback));
            Assert.False(first.TryReleaseUndeliveredProviderStartup(starting));
            Assert.False(first.TryReleaseUndeliveredProviderStartup(fallback));
            Assert.True(observer.TryReleaseUndeliveredProviderStartup(stopped));
            Assert.Null(first.ReadProviderStartup(owner.ThreadId));
            Assert.Empty(observer.GetThread(owner.ThreadId)!.Turns);

            var next = first.TryReserveProviderStartup(owner.ThreadId, Guid.NewGuid().ToString("N"), route);
            Assert.NotNull(next);
            var wire = first.TryMarkProviderStartupWrite(next);
            Assert.NotNull(wire);
            Assert.Equal(ProviderStartupPhase.WriteMayHaveStarted, wire.Phase);
            Assert.False(observer.TryReleaseUndeliveredProviderStartup(wire));
            Assert.Null(observer.TryStopBeforeProviderStartupWrite(next));
            Assert.Null(observer.TryAdvanceProviderStartup(next));
            Assert.Null(observer.TryReserveProviderStartup(owner.ThreadId, Guid.NewGuid().ToString("N"), route));
            Assert.Equal(wire, observer.ReadProviderStartup(owner.ThreadId));
            var execution = new TurnExecutionInfo(select, null, null, Status: ThreadStatus.Failed, ApplicationRunId: wire.RunId);
            var work = new TurnWorkLog(DateTimeOffset.UtcNow.ToString("O"), 0, [], "");
            Assert.Throws<InvalidOperationException>(() => first.AppendProviderStartupTurn(wire, "possibly sent", "",
                select, [], [], execution, work, null));
            Assert.Equal(wire, observer.ReadProviderStartup(owner.ThreadId));
            Assert.Empty(observer.GetThread(owner.ThreadId)!.Turns);
            Assert.Null(observer.TryReserveProviderStartup(owner.ThreadId, Guid.NewGuid().ToString("N"), route));
            var queuedId = Guid.NewGuid();
            Assert.True(observer.TryQueueComposerPrompt(new(queuedId, owner.ThreadId, "later item", select, null, null, 1), false));
            Assert.False(observer.TryClaimComposerPrompt(owner.ThreadId, queuedId));
            Assert.False(observer.ReadComposerQueue().Single().Claimed);
            Assert.Equal(wire, observer.ReadProviderStartup(owner.ThreadId));
            var accepted = first.TryAcknowledgeProviderStartup(wire);
            Assert.NotNull(accepted);
            Assert.Equal(ProviderStartupPhase.Accepted, accepted.Phase);
            Assert.Null(observer.TryAcknowledgeProviderStartup(wire));
            // A late transport call cannot revoke an acknowledged prompt.
            Assert.Null(observer.TryAbandonProviderStartupBeforePhysicalWrite(wire));
        }
        finally { folder.Delete(recursive: true); }
    }
}
