using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectMachineCancellationTests
{
    [Fact]
    public async Task CancelledWaitStillStopsOwnedProcessBeforeOlderKillRegistrationCanRun()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-cancel-pipe-");
        var shim = Path.Combine(directory.FullName, "git");
        var ready = Path.Combine(directory.FullName, "ready");
        var allowRead = Path.Combine(directory.FullName, "read");
        var parked = Path.Combine(directory.FullName, "parked");
        var finish = Path.Combine(directory.FullName, "finish");
        using var source = new CancellationTokenSource();
        using var paused = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timedOut = 0;
        var pump = new ContinuationPump();
        var owned = new AsyncLocal<bool>();
        var records = new ConcurrentQueue<GitChildObservation>();
        void Observe(GitChildObservation item) { if (owned.Value) records.Enqueue(item); }
        Task? cancelling = null;
        CancellationTokenRegistration barrier = default;
        GitChildDiagnostics.Observed += Observe;
        try
        {
            // A local shell and an empty pipe, not a repository or an installed Git.
            // Both gates are bounded independently, including on a failed assertion.
            await ExecutableFixture.WriteAsync(shim, """
                #!/bin/sh
                set -eu
                printf '%s\n' "$$" >ready
                i=0
                while [ ! -f read ] && [ "$i" -lt 400 ]; do i=$((i+1)); /bin/sleep 0.05; done
                [ -f read ] || exit 2
                /bin/cat >/dev/null
                printf '%s\n' "$$" >parked
                i=0
                while [ ! -f finish ] && [ "$i" -lt 200 ]; do i=$((i+1)); /bin/sleep 0.1; done
                : >natural
                """ + Environment.NewLine);
            var start = new ProcessStartInfo(shim) { WorkingDirectory = directory.FullName };
            start.ArgumentList.Add("diff");
            owned.Value = true;
            // The child cannot drain 4 MiB: the kill callback exists and WriteAsync must yield.
            var run = pump.Invoke(() => ProjectMachine.RunProcessAsync(start, new string('x', 4 * 1024 * 1024),
                source.Token, Encoding.Latin1));
            var started = Assert.Single(records);
            Assert.True(started is { Operation: "diff", Stage: GitChildStage.Started, Pid: > 0 });
            var pid = started.Pid!.Value;
            pump.Until(() => HasPid(ready, pid), "the blocked child acknowledges its own PID");
            Assert.False(run.IsCompleted);
            using var child = Process.GetProcessById(pid);
            var stamp = ChildStamp(pid) ?? throw new InvalidOperationException("the recorded PID must be our direct child");
            barrier = source.Token.Register(() =>
            {
                paused.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) Interlocked.Exchange(ref timedOut, 1);
            });
            File.WriteAllText(allowRead, "");
            // The pumped continuation closes stdin (EOF) and enters WaitForExitAsync before it returns.
            pump.Until(() => HasPid(parked, pid), "the same child consumed stdin and remains parked");
            Assert.False(run.IsCompleted);
            Assert.False(child.HasExited);
            Assert.Equal(stamp, ChildStamp(pid));
            // LIFO: wake WaitForExitAsync, then park Cancel before the older kill callback.
            cancelling = Task.Factory.StartNew(source.Cancel, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            pump.Until(() => paused.IsSet && run.IsCompleted, "the cancelled wait unwinds before the older callback");
            Assert.True(run.IsCanceled);
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Equal(source.Token, error.CancellationToken);
            Assert.Collection(records, item => Assert.Equal(started, item), item =>
            {
                Assert.Equal(GitChildStage.Cancelled, item.Stage);
                Assert.Equal("diff", item.Operation);
                Assert.Equal(started.Pid, item.Pid);
                Assert.Null(item.ExitCode);
                Assert.True(item.ElapsedMicroseconds is >= 0);
            });
            var exited = child.WaitForExit(2500) && ChildStamp(pid) != stamp;
            Assert.True(Volatile.Read(ref timedOut) == 0 && !cancelling.IsCompleted && !File.Exists(finish) &&
                !File.Exists(Path.Combine(directory.FullName, "natural")), "the separator is held; the child did not exit naturally");
            Assert.True(exited, "Cancellation must terminate the owned Git process even when its older callback cannot run.");
        }
        finally
        {
            release.Set();
            File.WriteAllText(allowRead, "");
            File.WriteAllText(finish, "");
            GitChildDiagnostics.Observed -= Observe;
            if (cancelling is not null) await cancelling.WaitAsync(TimeSpan.FromSeconds(5));
            else source.Cancel();
            await barrier.DisposeAsync();
            if (records.TryPeek(out var first) && first.Pid is int pid)
                pump.Until(() => ChildStamp(pid) is null, "the disposable shim exits before cleanup");
            directory.Delete(recursive: true);
        }

        // /proc: after the parenthesized comm, fields 4 and 22 are PPID and start time.
        // A zombie still has the same stamp; do not count it as reaped.
        static string? ChildStamp(int pid)
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return int.TryParse(fields[1], out var parent) && parent == Environment.ProcessId ? fields[19] : null;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        static bool HasPid(string path, int pid) =>
            File.Exists(path) && int.TryParse(File.ReadAllText(path), out var actual) && actual == pid;
    }

    private sealed class ContinuationPump : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Work, object? State)> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public T Invoke<T>(Func<T> work)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { return work(); }
            finally { SetSynchronizationContext(previous); }
        }

        public void Until(Func<bool> ready, string reason)
        {
            var elapsed = Stopwatch.StartNew();
            while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(6))
            {
                if (_queue.TryDequeue(out var item))
                    Invoke(() => { item.Work(item.State); return true; });
                else Thread.Sleep(2);
            }
            Assert.True(ready(), reason);
        }
    }
}
