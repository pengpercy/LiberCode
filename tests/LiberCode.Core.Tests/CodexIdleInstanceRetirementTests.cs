using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexIdleInstanceRetirementTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetirementClosesOnlyExactParkedStreamsOnce(bool removedOwnsUnloadedSlot)
    {
        const string removed = "fixture-first";
        const string sibling = "fixture-sibling";
        using var firstLoaded = new FakeIdle(removed);
        using var peerLoaded = new FakeIdle(sibling);
        using var unloaded = new FakeIdle(removedOwnsUnloadedSlot ? removed : sibling);
        var loaded = new Dictionary<string, FakeIdle>(StringComparer.Ordinal)
        {
            ["first-owner"] = firstLoaded,
            ["sibling-owner"] = peerLoaded
        };
        FakeIdle? parked = unloaded;
        var detach = typeof(CodexCliDriver).GetMethod("DetachParkedForProviderInstance",
            BindingFlags.Static | BindingFlags.NonPublic)?.MakeGenericMethod(typeof(FakeIdle));

        await CloseRetiredAsync();
        Assert.True(firstLoaded.StreamEnded);
        Assert.Equal(1, firstLoaded.CloseCount);
        Assert.Same(peerLoaded, Assert.Single(loaded).Value);
        Assert.False(peerLoaded.StreamEnded);
        Assert.Equal(removedOwnsUnloadedSlot, unloaded.StreamEnded);
        Assert.Equal(removedOwnsUnloadedSlot ? 1 : 0, unloaded.CloseCount);
        Assert.Same(removedOwnsUnloadedSlot ? null : unloaded, parked);

        await CloseRetiredAsync();
        Assert.Equal(1, firstLoaded.CloseCount);
        Assert.Equal(removedOwnsUnloadedSlot ? 1 : 0, unloaded.CloseCount);

        async ValueTask CloseRetiredAsync()
        {
            if (detach is null) return;
            object?[] args = [loaded, parked, removed, (Func<FakeIdle, string>)(item => item.InstanceId)];
            foreach (var item in (FakeIdle[])detach.Invoke(null, args)!)
                await item.CloseAsync();
            parked = (FakeIdle?)args[1];
        }
    }

    [Fact]
    public async Task ExactGenerationRejectsLateNativeBindingWithoutClearingOldProofOrSibling()
    {
        using var driver = new CodexCliDriver();
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var enter = typeof(CodexCliDriver).GetMethod("EnterLiveOwner", hidden)!;
        var leave = typeof(CodexCliDriver).GetMethod("LeaveLiveOwner", hidden)!;
        var bind = typeof(CodexCliDriver).GetMethod("ClaimNativeOwner", hidden)!;
        static ProviderTurnRequest Request(string id, string owner) => new(Path.GetTempPath(), "unused fixture text",
            new(id, ProviderDriverKind.Codex, "fixture-model", ""), RuntimeMode.ApprovalRequired, InteractionMode.Default,
            ConversationOwnerId: owner, CodexThreadReuseScope: "fixture-account");
        var old = Request("fixture-a", "owner-a");
        var sibling = Request("fixture-b", "owner-b");
        long Enter(ProviderTurnRequest r)
        {
            object?[] args = [r.Selection.InstanceId, r.ConversationOwnerId, 0L];
            Assert.True((bool)enter.Invoke(driver, args)!);
            return (long)args[2]!;
        }
        bool Bind(ProviderTurnRequest request, string native, long gen) =>
            (bool)bind.Invoke(driver, [request, native, gen, false])!;

        var oldGeneration = Enter(old);
        var siblingGeneration = Enter(sibling);
        Assert.True(Bind(old, "already-confirmed-native", oldGeneration));
        Assert.Equal(0, await driver.RetireParkedProviderInstanceAsync(old.Selection.InstanceId));
        Assert.False(Bind(old, "late-native", oldGeneration));
        Assert.True(Bind(sibling, "sibling-native", siblingGeneration));
        leave.Invoke(driver, [old.ConversationOwnerId]);

        var freshGeneration = Enter(old);
        Assert.NotEqual(oldGeneration, freshGeneration);
        Assert.True(Bind(old, "already-confirmed-native", freshGeneration));
        var otherOwner = Request("fixture-a", "owner-new");
        Assert.Equal(freshGeneration, Enter(otherOwner));
        Assert.False(Bind(otherOwner, "already-confirmed-native", freshGeneration));
        Assert.True(Bind(otherOwner, "late-native", freshGeneration));
    }

    private sealed class FakeIdle(string instanceId) : IDisposable
    {
        private readonly CancellationTokenSource _streamLifetime = new();
        public string InstanceId => instanceId;
        public bool StreamEnded => _streamLifetime.IsCancellationRequested;
        public int CloseCount { get; private set; }
        public ValueTask CloseAsync()
        {
            CloseCount++;
            _streamLifetime.Cancel();
            return ValueTask.CompletedTask;
        }
        public void Dispose() => _streamLifetime.Dispose();
    }
}
