using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>A local unattended action owns a POSIX process group and a bounded transcript.</summary>
public static class ProjectLifecycleProcess
{
    public const string LauncherArgument = "--libercode-project-action-session";
    private static string? _macHost;
    private static string? _macManagedEntry;

    public static void ConfigureMacLauncher(string host, string? managedEntry) =>
        (_macHost, _macManagedEntry) = (host, managedEntry);

    private static string? LinuxLauncher => File.Exists("/usr/bin/setsid") ? "/usr/bin/setsid"
        : File.Exists("/bin/setsid") ? "/bin/setsid" : null;

    public static bool IsSupported => OperatingSystem.IsLinux() ? LinuxLauncher is not null :
        OperatingSystem.IsMacOS() && _macHost is not null;

    // Keep the session leader alive until the host receives the command's result. The
    // dedicated stdin is a lifeline, not terminal input; EOF also stops inherited jobs.
    private const string Supervisor = """
        owner=$$
        exec 3<&0
        (
          IFS= read -r _ <&3
          /bin/kill -KILL -- "-$owner" 2>/dev/null
        ) &
        exec 3<&-
        /bin/sh -c "$1" </dev/null
        status=$?
        printf '\n%s%d\n' "$2" "$status"
        wait
        """;

    public static async Task<(int ExitCode, string Output)> RunAsync(string directory, string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var marker = "libercode-project-action-exit-" + Guid.NewGuid().ToString("N") + ":";
        var start = new ProcessStartInfo
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true
        };
        if (OperatingSystem.IsLinux() && LinuxLauncher is { } linux)
            start.FileName = linux;
        else if (OperatingSystem.IsMacOS() && _macHost is { } macHost)
        {
            start.FileName = macHost;
            if (_macManagedEntry is { } entry) start.ArgumentList.Add(entry);
            start.ArgumentList.Add(LauncherArgument);
        }
        else throw new PlatformNotSupportedException("Managed automatic project actions are not supported here.");
        foreach (var arg in new[] { "/bin/sh", "-c", Supervisor, "libercode-action", command, marker })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new IOException("Could not start the project action.");
        using var cancellation = token.Register(() => Stop(process));
        var status = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stdout = ReadOutputAsync(process.StandardOutput, marker, status, capture.Token);
        var stderr = ReadOutputAsync(process.StandardError, null, null, capture.Token);
        var exit = process.WaitForExitAsync();
        try
        {
            if (await Task.WhenAny(status.Task, exit, stdout).ConfigureAwait(false) != status.Task)
            {
                token.ThrowIfCancellationRequested();
                if (!status.Task.IsCompletedSuccessfully) throw new IOException("The project action supervisor exited before reporting a result.");
            }
            var code = await status.Task.ConfigureAwait(false);
            Stop(process);
            await exit.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return (code, ((await stdout.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false)) +
                "\n" + (await stderr.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false))).Trim());
        }
        finally
        {
            Stop(process);
            // Drain (or observe cancellation/capture failures) before releasing Process.
            await ObserveAsync(exit).ConfigureAwait(false);
            capture.Cancel();
            await ObserveAsync(stdout).ConfigureAwait(false);
            await ObserveAsync(stderr).ConfigureAwait(false);
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or TimeoutException) { }
    }

    private static void Stop(Process process)
    {
        try
        {
            // Keep the identity pinned while sending the group signal. A failed setup
            // has not executed the action; in that case kill only the owning process.
            if (!process.HasExited && Kill(-process.Id, 9) != 0 && !process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static async Task<string> ReadOutputAsync(StreamReader stream, string? marker, TaskCompletionSource<int>? status,
        CancellationToken token)
    {
        const int cap = 16_384;
        var captured = new StringBuilder();
        var buffer = new char[4096];
        var tail = "";
        while (await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var count && count > 0)
        {
            if (marker is null)
            {
                captured.Append(buffer, 0, Math.Min(count, cap - captured.Length));
                continue;
            }
            var pending = tail + new string(buffer, 0, count);
            var markerLocation = pending.IndexOf(marker, StringComparison.Ordinal);
            var end = markerLocation < 0 ? -1 : pending.IndexOf('\n', markerLocation + marker.Length);
            if (end >= 0 && int.TryParse(pending.AsSpan(markerLocation + marker.Length, end - markerLocation - marker.Length),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var nativeCode) && nativeCode is >= 0 and <= 255)
            {
                captured.Append(pending.AsSpan(0, Math.Min(markerLocation, cap - captured.Length)));
                status!.TrySetResult(nativeCode);
                marker = null;
                tail = "";
                continue;
            }
            var safe = Math.Max(0, pending.Length - marker.Length - 8);
            captured.Append(pending.AsSpan(0, Math.Min(safe, cap - captured.Length)));
            tail = pending[safe..];
        }
        captured.Append(tail.AsSpan(0, Math.Min(tail.Length, cap - captured.Length)));
        return captured.ToString();
    }

    public static bool TryRunMacLauncher(string[] args, out int exitCode)
    {
        exitCode = 126;
        if (args.FirstOrDefault() != LauncherArgument) return false;
        if (!OperatingSystem.IsMacOS() || args.Length != 7 || args[1] != "/bin/sh" || args[2] != "-c" ||
            args[3] != Supervisor || args[4] != "libercode-action" || CreateSession() < 0) return true;
        var argv = Marshal.AllocHGlobal(args.Length * IntPtr.Size);
        var values = new nint[args.Length - 1];
        try
        {
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = Marshal.StringToCoTaskMemUTF8(args[i + 1]);
                Marshal.WriteIntPtr(argv, i * IntPtr.Size, values[i]);
            }
            Marshal.WriteIntPtr(argv, values.Length * IntPtr.Size, 0);
            Execute(values[0], argv);
            return true;
        }
        finally
        {
            foreach (var pointer in values) Marshal.FreeCoTaskMem(pointer);
            Marshal.FreeHGlobal(argv);
        }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static extern int CreateSession();

    [DllImport("libc", EntryPoint = "execv", SetLastError = true)]
    private static extern int Execute(nint file, nint argv);
}
