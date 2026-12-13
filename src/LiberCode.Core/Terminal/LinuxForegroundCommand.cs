using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Terminal;

/// <summary>Linux framed PTY only. Never enumerate processes or read command lines.</summary>
internal sealed class LinuxForegroundCommand(int broker, int shell)
{
    internal sealed record Job(int Pid, ulong Start, string Name);
    private sealed record Stat(int Parent, int Group, int Session, int Tty, int Foreground, ulong Start, string Name);
    private (ulong Broker, ulong Shell, int Tty)? _owner;
    private long _mark;
    private int _skipped;
    private bool _steady;
    private Job? _last;

    internal static int? ShellPid(ReadOnlySpan<byte> stamp)
    {
        if (stamp.Length != 8 || !stamp[..4].SequenceEqual("LCS1"u8)) return null;
        var pid = BinaryPrimitives.ReadInt32BigEndian(stamp[4..]);
        return pid is > 1 and <= 4194304 ? pid : null;
    }

    // One tick per second. A changed output mark wakes the next sample.
    // Stable activity is checked every fifth tick, never inferred from output.
    internal void Tick(long mark, Func<Job?> observe, Action<string?> publish)
    {
        if (_steady && _mark == mark && ++_skipped < 5) return;
        _skipped = 0;
        var job = observe();
        _steady = job is not null && _mark == mark && job == _last;
        _mark = mark;
        var previous = _last;
        _last = job;
        if (previous?.Name != job?.Name) publish(job?.Name);
    }

    // Two passes over at most three stat files. The foreground group leader
    // must itself be a direct child. Pipelines without such a leader, shell
    // builtins, other terminals, and systems without job control show no hint.
    internal Job? Observe(CancellationToken token, Func<int, string?>? read = null)
    {
        var started = Stopwatch.GetTimestamp();
        read ??= ReadStat;
        try
        {
            if (Read(broker) is not { } parent || parent.Parent != Environment.ProcessId ||
                Read(shell) is not { } owner || owner.Parent != broker || owner.Start < parent.Start ||
                owner.Group != shell || owner.Session != shell || owner.Tty == 0) return null;
            _owner ??= (parent.Start, owner.Start, owner.Tty);
            if (_owner != (parent.Start, owner.Start, owner.Tty)) return null;
            var pid = owner.Foreground;
            if (pid is <= 1 or > 4194304 || pid == shell || pid == broker ||
                Read(pid) is not { } job || job.Parent != shell || job.Start < owner.Start ||
                job.Group != pid || job.Session != shell || job.Tty != owner.Tty || job.Foreground != pid ||
                job.Name.Length is 0 or > 15 ||
                job.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '+')) ||
                Read(pid) != job || Read(shell) != owner || Read(broker) != parent ||
                Stopwatch.GetElapsedTime(started).TotalMilliseconds > 200) return null;
            return new(pid, job.Start, job.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        { return null; }

        Stat? Read(int pid)
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 200 ||
                read(pid) is not { Length: > 0 and <= 4096 } line) return null;
            var left = line.IndexOf(" (", StringComparison.Ordinal);
            var end = line.LastIndexOf(") ", StringComparison.Ordinal);
            if (left <= 0 || end <= left + 2 || !Integer(line[..left], out var id) || id != pid) return null;
            var fields = line[(end + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length <= 19 || fields[0] is not ("R" or "S" or "D") ||
                !Integer(fields[1], out var ppid) || !Integer(fields[2], out var group) ||
                !Integer(fields[3], out var session) || !Integer(fields[4], out var tty) ||
                !Integer(fields[5], out var foreground) ||
                !ulong.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var time) ||
                time == 0) return null;
            return new(ppid, group, session, tty, foreground, time, line[(left + 2)..end]);
        }

        static bool Integer(string field, out int value) =>
            int.TryParse(field, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static string? ReadStat(int pid)
    {
        using var file = File.OpenRead($"/proc/{pid}/stat");
        Span<byte> bytes = stackalloc byte[4097];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length == bytes.Length ? null : Encoding.UTF8.GetString(bytes[..length]);
    }
}
