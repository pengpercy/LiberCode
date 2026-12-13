using System.Collections.Concurrent;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDetailsReadLaneTests
{
    // GitVcsDriverCore.test.ts:151–198. Observe starts at the command
    // boundary, not the semaphore count. No child processes are needed.
    [Fact]
    public async Task TwelveBackgroundReadsLeaveAllFourPickerStartsIndependent()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = new ConcurrentQueue<string>();
        var git = new GitWorkspaceService(new ProjectMachine(command: async (cwd, exe, args, input, env, token) =>
        {
            Assert.Equal("git", exe);
            Assert.Equal(new[] { "rev-parse", "--abbrev-ref", "HEAD" }, args);
            Assert.Equal(timeout.Token, token);
            starts.Enqueue(cwd);
            await release.Task.WaitAsync(token);
            return (0, cwd + "\n", "");
        }));
        Task<string?>[] Queue(GitDetailsReadLane lane, string label, int count) =>
            Enumerable.Range(0, count).Select(_ => lane.RunAsync(ct => git.GetCurrentBranchAsync(label, ct), timeout.Token)).ToArray();

        var background = Queue(GitDetailsReadLane.Background, "background", 12);
        var picker = Queue(GitDetailsReadLane.Picker, "foreground", 4);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
            Assert.Equal(new[] { "background", "background", "foreground", "foreground", "foreground", "foreground" },
                starts.Order(StringComparer.Ordinal).ToArray());
            Assert.All(background.Concat(picker), job => Assert.False(job.IsCompleted));
        }
        finally { release.TrySetResult(); }
        var ordinary = await Task.WhenAll(background).WaitAsync(timeout.Token);
        var manual = await Task.WhenAll(picker).WaitAsync(timeout.Token);
        Assert.Equal(12, ordinary.Length);
        Assert.Equal(4, manual.Length);
        Assert.All(ordinary, name => Assert.Equal("background", name));
        Assert.All(manual, name => Assert.Equal("foreground", name));
        Assert.Equal(12, starts.Count(name => name == "background"));
        Assert.Equal(4, starts.Count(name => name == "foreground"));
    }

    [Fact]
    public async Task CancellingAQueuedRefreshNeverInvokesItsLauncher()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var lane = GitDetailsReadLane.Background;
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holders = Enumerable.Range(0, 2).Select(_ => lane.RunAsync(ct => release.Task.WaitAsync(ct), timeout.Token)).ToArray();
        var launched = 0;
        var queued = lane.RunAsync(_ => Task.FromResult(Interlocked.Increment(ref launched)), request.Token);
        try
        {
            Assert.False(queued.IsCompleted);
            request.Cancel();
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            Assert.Equal(request.Token, error.CancellationToken);
        }
        finally { release.TrySetResult(1); }
        await Task.WhenAll(holders).WaitAsync(timeout.Token);
        Assert.Equal(0, Volatile.Read(ref launched));
    }

    [Fact]
    public async Task FailedLaunchFaultedReadAndActiveCancellationReturnExactlyOnePermit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var (lane, limit) in new[] { (GitDetailsReadLane.Background, 2), (GitDetailsReadLane.Picker, 8) })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lane.RunAsync<int>(_ => throw new InvalidOperationException(), timeout.Token));
            await Assert.ThrowsAsync<IOException>(() =>
                lane.RunAsync(_ => Task.FromException<int>(new IOException()), timeout.Token));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var active = lane.RunAsync(ct => gate.Task.WaitAsync(ct), stop.Token);
            stop.Cancel();
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
            Assert.Equal(stop.Token, error.CancellationToken);

            var started = 0;
            var jobs = Enumerable.Range(0, limit + 1).Select(_ => lane.RunAsync(ct =>
            {
                Interlocked.Increment(ref started);
                return gate.Task.WaitAsync(ct);
            }, timeout.Token)).ToArray();
            var before = Volatile.Read(ref started);
            gate.SetResult(42);
            Assert.All(await Task.WhenAll(jobs).WaitAsync(timeout.Token), result => Assert.Equal(42, result));
            Assert.Equal(limit, before);
            Assert.Equal(limit + 1, Volatile.Read(ref started));
        }
    }
}
