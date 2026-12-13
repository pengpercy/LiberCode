using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinuxForegroundCommandTests
{
    [Fact]
    public void QuietJobBacksOffAndOutputWakesTheVeryNextTick()
    {
        // Manager.test.ts:1276–1313. Advance the production one-second poll
        // policy on virtual ticks, not ten minutes of wall time.
        var monitor = new LinuxForegroundCommand(101, 102);
        LinuxForegroundCommand.Job? foreground = new(103, 30, "node");
        var events = new List<string?>();
        var queries = 0;
        long mark = 0;
        void Advance(int seconds)
        {
            for (var tick = 0; tick < seconds; tick++)
                monitor.Tick(mark, () => { queries++; return foreground; }, events.Add);
        }

        Advance(600);
        Assert.InRange(queries, 115, 125);
        Assert.Equal(["node"], events);
        queries = 0;
        mark++; // "rebuilt" output from a nested process, still the same leader
        Advance(1);
        Assert.Equal(1, queries);
        Advance(60);
        foreground = null;
        Advance(5);
        Assert.Equal(["node", null], events);
    }

    [Fact]
    public void OnlyTheFirstCompleteBrokerRecordCanIdentifyTheShell()
    {
        Assert.Equal(102, LinuxForegroundCommand.ShellPid("LCS1\0\0\0f"u8));
        Assert.Null(LinuxForegroundCommand.ShellPid("LCS1\0\0\0"u8));
        Assert.Null(LinuxForegroundCommand.ShellPid("LCS1\0\0\0\0"u8));
        Assert.Null(LinuxForegroundCommand.ShellPid("LCP2\0\0\0f"u8));
        Assert.Null(LinuxForegroundCommand.ShellPid("xLCS1\0\0\0f"u8));
        Assert.Null(LinuxForegroundCommand.ShellPid("LCS1xxxx"u8));
    }

    [Fact]
    public void OnlyThePinnedBrokersDirectForegroundJobIsAccepted()
    {
        var monitor = new LinuxForegroundCommand(101, 102);
        var seen = new List<int>();
        var entries = Entries();
        string? Read(int pid) { seen.Add(pid); return entries[pid]; }
        Assert.Equal(new LinuxForegroundCommand.Job(103, 30, "sleep"), monitor.Observe(default, Read));
        Assert.Equal([101, 102, 103, 103, 102, 101], seen);
        entries[102] = Stat(102, "bash", 101, 102, 102, 8, 103, 21);
        Assert.Null(monitor.Observe(default, Read));
        entries = Entries();
        entries[101] = Stat(101, "broker", Environment.ProcessId, 101, 101, 0, -1, 11);
        Assert.Null(monitor.Observe(default, Read));
        Assert.Throws<OperationCanceledException>(() => monitor.Observe(new CancellationToken(true), Read));
    }

    [Fact]
    public void MalformedPrivateUnverifiedOrChangingForegroundNamesStayHidden()
    {
        foreach (var job in new[]
        {
            Stat(103, "sleep", 999, 103, 102, 8, 103, 30),
            Stat(103, "sleep", 102, 103, 999, 8, 103, 30),
            Stat(103, "sleep", 102, 999, 102, 8, 103, 30),
            Stat(103, "sleep", 102, 103, 102, 9, 103, 30),
            Stat(103, "sleep", 102, 103, 102, 8, 999, 30),
            Stat(103, "sleep", 102, 103, 102, 8, 103, 1),
            Stat(103, "bad\nname", 102, 103, 102, 8, 103, 30),
            Stat(103, "bad\u202ename", 102, 103, 102, 8, 103, 30),
            Stat(103, "name secret", 102, 103, 102, 8, 103, 30),
            Stat(103, "sleep", 102, 103, 102, 8, 103, 30).Replace(") S ", ") Z "),
            new string('x', 4100), "bad stat"
        })
        {
            var entries = Entries();
            entries[103] = job;
            Assert.Null(new LinuxForegroundCommand(101, 102).Observe(default, pid => entries[pid]));
        }
        var changing = Entries();
        var reads = 0;
        Assert.Null(new LinuxForegroundCommand(101, 102).Observe(default, pid =>
            pid == 103 && ++reads == 2 ? Stat(103, "sleep", 102, 103, 102, 8, 103, 31) : changing[pid]));
    }

    private static Dictionary<int, string> Entries() => new()
    {
        [101] = Stat(101, "broker", Environment.ProcessId, 101, 101, 0, -1, 10),
        [102] = Stat(102, "bash", 101, 102, 102, 8, 103, 20),
        [103] = Stat(103, "sleep", 102, 103, 102, 8, 103, 30)
    };

    private static string Stat(int pid, string name, int parent, int group, int session, int tty, int foreground, int start) =>
        FormattableString.Invariant($"{pid} ({name}) S {parent} {group} {session} {tty} {foreground} 0 0 0 0 0 0 0 0 0 0 0 0 0 {start} 0\n");
}
