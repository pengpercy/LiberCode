using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class HostPressureMonitorTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
    private const string Header = "libercode-pressure-v1\n";

    [Fact]
    public void CpuAndIoUseSevereThresholdsAndHysteresis()
    {
        var monitor = new HostPressureMonitor();
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(Header + "cpu-pressure 25\nio-pressure 10\n", Start));
        Assert.Equal(HostPressureKind.Cpu | HostPressureKind.Io, monitor.ApplySample(Header + "cpu-pressure 60\nio-pressure 30\n", Start));
        Assert.Equal(HostPressureKind.Cpu | HostPressureKind.Io, monitor.ApplySample(Header + "cpu-pressure 25\nio-pressure 12\n", Start));
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(Header + "cpu-pressure 23\nio-pressure 11\n", Start));
    }

    [Fact]
    public void BackwardClockDoesNotKeepHysteresisFromAPreviousFutureSample()
    {
        var monitor = new HostPressureMonitor();
        const string severe = Header + "cpu-pressure 70\nidle 0.02\nmemory-pressure 11\nio-pressure 36\ndisk 960000 20000000\n";
        const string recovering = Header + "cpu-pressure 40\nidle 0.15\nmemory-pressure 6\nio-pressure 20\ndisk 1100000 20000000\n";
        const HostPressureKind all = HostPressureKind.Cpu | HostPressureKind.Memory | HostPressureKind.Io | HostPressureKind.Disk;

        Assert.Equal(all, monitor.ApplySample(severe, Start.AddSeconds(20)));
        Assert.Equal(all, monitor.ApplySample(recovering, Start.AddSeconds(21)));
        Assert.True(monitor.ApplySample(recovering, Start) == HostPressureKind.None,
            "Clock correction must not keep an earlier future pressure warning latched.");

        Assert.Equal(HostPressureKind.Memory, monitor.ApplySample(Header + "memory-pressure 11\n", Start.AddSeconds(1)));
        Assert.Equal(HostPressureKind.Memory, monitor.ApplySample(recovering, Start.AddSeconds(2)));
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(recovering, Start));
        Assert.Equal(all, monitor.ApplySample(severe, Start.AddSeconds(-1)));
    }

    [Fact]
    public void LoadWithoutBusyCpusIsNotSevere()
    {
        var monitor = new HostPressureMonitor();
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(Header + "cores 8\nload 24\ncpu-times 1000 500\n", Start));
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(Header + "cores 8\nload 24\ncpu-times 2000 1000\n", Start.AddSeconds(5)));
        Assert.Equal(HostPressureKind.Cpu, monitor.ApplySample(Header + "cores 8\nload 24\ncpu-times 3000 1050\n", Start.AddSeconds(10)));
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(Header + "cores 8\nload 24\ncpu-times 4000 1060\n", Start.AddSeconds(45)));
    }

    [Fact]
    public void MostlyIdleCpusVetoHostPressureEvenAfterSeverePressure()
    {
        var monitor = new HostPressureMonitor();
        const string cappedButIdle = Header + "cpu-pressure 59.5\nidle 0.78\n";
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(cappedButIdle, Start));
        Assert.Equal(HostPressureKind.Cpu, monitor.ApplySample(Header + "cpu-pressure 70\nidle 0.02\n", Start.AddSeconds(1)));
        Assert.Equal(HostPressureKind.None, monitor.ApplySample(cappedButIdle, Start.AddSeconds(2)));
    }

    [Theory]
    [InlineData("mac-memory 2\ndisk 1000000 20000000\n", HostPressureKind.None)]
    [InlineData("mac-memory 4\ndisk 999999 20000000\n", HostPressureKind.Memory | HostPressureKind.Disk)]
    [InlineData("memory-pressure 10\ndisk 5242880 200000000\n", HostPressureKind.Memory)]
    [InlineData("disk 1000 0\ncpu-pressure NaN\n", HostPressureKind.None)]
    public void DiskAndMemoryMatchUpstreamBands(string sample, HostPressureKind expected) =>
        Assert.Equal(expected, new HostPressureMonitor().ApplySample(Header + sample, Start));

    [Fact]
    public async Task RegisteredRemoteTransportUsesItsOwnReadingsAndClearsWhenDisconnected()
    {
        var calls = 0;
        var machine = new ProjectMachine("fixture-host", (_, executable, args, _, _, _) =>
        {
            Assert.Equal("/bin/sh", executable);
            Assert.Contains("/proc/pressure/", args[1], StringComparison.Ordinal);
            Assert.Contains("df -Pk", args[1], StringComparison.Ordinal);
            return Task.FromResult(++calls == 1 ? (0, Header + "io-pressure 62\n", "") : (255, "", "host disconnected"));
        });
        var monitor = new HostPressureMonitor();
        Assert.Equal(HostPressureKind.Io, await monitor.SampleAsync(machine, CancellationToken.None));
        Assert.Equal(HostPressureKind.None, await monitor.SampleAsync(machine, CancellationToken.None));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void NonTelemetryOutputCannotTriggerWarning()
    {
        var monitor = new HostPressureMonitor();
        Assert.Equal(HostPressureKind.None, monitor.ApplySample("io-pressure 99\n", Start));
    }
}
