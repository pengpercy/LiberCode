using System.Globalization;

namespace LiberCode.Core.Projects;

[Flags]
public enum HostPressureKind { None = 0, Memory = 1, Cpu = 2, Io = 4, Disk = 8 }

/// <summary>Read-only device telemetry; an unavailable device is not a high-pressure device.</summary>
public sealed class HostPressureMonitor
{
    private const double GiB = 1024d * 1024 * 1024;
    private (double Total, double Idle, DateTimeOffset At)? _previousCpu;
    private DateTimeOffset? _lastSampleAt;
    private HostPressureKind _severe;

    private const string Probe = """
        export LC_ALL=C
        printf 'libercode-pressure-v1\n'
        case "$(uname -s)" in
        Linux)
            for pressure in cpu memory io; do
                if [ -r "/proc/pressure/$pressure" ]; then
                    awk -v p="$pressure" 'p=="cpu" && $1=="some" {sub(/^avg60=/,"",$3); print "cpu-pressure",$3}
                       p=="memory" && $1=="full" {sub(/^avg10=/,"",$2); print "memory-pressure",$2}
                       p=="io" && $1=="full" {sub(/^avg60=/,"",$3); print "io-pressure",$3}' "/proc/pressure/$pressure"
                fi
            done
            if [ -r /proc/stat ]; then
                awk '/^cpu / {printf "cpu-times %.0f %.0f\n",$2+$3+$4+$5+$6+$7+$8+$9,$5; exit}' /proc/stat
                awk '/^cpu[0-9]/ {n++} END {if(n>0) print "cores",n}' /proc/stat
            fi
            if [ -r /proc/loadavg ]; then awk '{print "load",$1}' /proc/loadavg; fi
            ;;
        Darwin)
            { /usr/sbin/sysctl -n kern.memorystatus_vm_pressure_level 2>/dev/null || :; } | awk 'NF {print "mac-memory",$1}'
            /usr/sbin/sysctl -n vm.loadavg 2>/dev/null | awk '$1=="{" {print "load",$2}'
            /usr/sbin/sysctl -n hw.logicalcpu 2>/dev/null | awk 'NF {print "cores",$1}'
            /usr/bin/top -l 2 -s 1 -n 0 2>/dev/null | awk '/^CPU usage:/ {idle=$7} END {if(idle!="") {sub(/%/,"",idle); print "idle",idle/100}}'
            ;;
        esac
        df -Pk "$HOME" 2>/dev/null | awk 'NR==2 && $2 ~ /^[0-9]+$/ && $4 ~ /^[0-9]+$/ {print "disk",$4,$2}'
        """;

    public async Task<HostPressureKind> SampleAsync(ProjectMachine machine, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            string output;
            if (machine.IsRemote) output = await machine.ShellAsync(Probe, [], timeout.Token);
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var response = await machine.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "/bin/sh", ["-c", Probe], timeout.Token);
                output = response.ExitCode == 0 ? response.StdOut : "";
            }
            else if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if (root is null) return Clear();
                var drive = new DriveInfo(root);
                return ApplySample(FormattableString.Invariant(
                    $"libercode-pressure-v1\ndisk {drive.AvailableFreeSpace / 1024} {drive.TotalSize / 1024}"), DateTimeOffset.UtcNow);
            }
            else return Clear();
            return ApplySample(output, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Clear(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Clear();
        }
    }

    public HostPressureKind Clear()
    {
        _previousCpu = null;
        _lastSampleAt = null;
        return _severe = HostPressureKind.None;
    }

    public HostPressureKind ApplySample(string output, DateTimeOffset now)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var header = Array.IndexOf(lines, "libercode-pressure-v1");
        if (header == -1) return Clear();
        // A corrected clock can put the prior sample in the future.
        // Discard its warning hysteresis as well as its CPU baseline.
        if (_lastSampleAt is { } last && now < last) Clear();
        _lastSampleAt = now;
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var line in lines.Skip(header + 1))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1) fields[parts[0]] = parts;
        }
        double? V(string key, int index = 1) => fields.TryGetValue(key, out var values) && values.Length > index &&
            double.TryParse(values[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            double.IsFinite(value) && value >= 0 ? value : null;
        double Threshold(HostPressureKind kind, double limit) => _severe.HasFlag(kind) ? limit * .4 : limit;

        var idle = V("idle");
        if (V("cpu-times") is double total && V("cpu-times", 2) is double ticksIdle && ticksIdle <= total)
        {
            if (_previousCpu is { } before && now - before.At <= TimeSpan.FromSeconds(30) &&
                now > before.At && total > before.Total && ticksIdle >= before.Idle)
                idle = (ticksIdle - before.Idle) / (total - before.Total);
            _previousCpu = (total, ticksIdle, now);
        }
        else _previousCpu = null;

        var next = HostPressureKind.None;
        if (V("mac-memory") >= 4 || V("memory-pressure") >= Threshold(HostPressureKind.Memory, 10))
            next |= HostPressureKind.Memory;
        if (V("io-pressure") >= Threshold(HostPressureKind.Io, 30)) next |= HostPressureKind.Io;
        var cpuPsi = V("cpu-pressure");
        var load = V("load");
        var cores = V("cores");
        var busy = idle >= 0 && idle < (_severe.HasFlag(HostPressureKind.Cpu) ? .25 : .1);
        if (cpuPsi >= Threshold(HostPressureKind.Cpu, 60) && (busy || idle is null) ||
            cpuPsi is null && cores > 0 && load / cores >= Threshold(HostPressureKind.Cpu, 3) && busy)
            next |= HostPressureKind.Cpu;
        if (V("disk") is double free && V("disk", 2) is double capacity && capacity > 0 && free <= capacity &&
            free < Math.Min(5 * GiB / 1024, capacity * .05) * (_severe.HasFlag(HostPressureKind.Disk) ? 1.25 : 1))
            next |= HostPressureKind.Disk;
        return _severe = next;
    }
}
