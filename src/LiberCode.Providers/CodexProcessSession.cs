using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LiberCode.Providers;

/// <summary>Starts local macOS Codex app servers outside the desktop's POSIX session.</summary>
public static class CodexProcessSession
{
    private const string LauncherMode = "--libercode-codex-session";
    private const string ReadyPrefix = "libercode-codex-session:";
    private const string FailurePrefix = "libercode-codex-session-error:";
    private const string LibSystem = "libc";

    private static string? _host;
    private static string? _managedEntry;
    private static Action<string, int>? _observe;

    // Set once by the desktop before starting provider discovery. Other consumers of
    // this library (including tests/embedders) retain their own process lifecycle.
    public static void ConfigureDesktop(string host, string? managedEntry, Action<string, int> observe)
    {
        _managedEntry = managedEntry;
        _observe = observe;
        _host = host;
    }

    internal static void ApplyLocalEnvironment(ProcessStartInfo start)
    {
        CodexAppServerStartup.ApplyLocalOriginator(start);
        CodexProxyEnvironment.Apply(start);
    }

    internal static (Process Process, Task<string> StandardError) Start(
        ProcessStartInfo start, bool local, CancellationToken ct,
        bool environmentPrepared = false, bool discardStandardError = false)
    {
        if (local && !environmentPrepared) ApplyLocalEnvironment(start);
        var isolated = local && OperatingSystem.IsMacOS() && _host is not null;
        if (isolated)
            WrapStartInfo(start, _host!, _managedEntry);

        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch Codex App Server.");
        if (isolated)
            _observe?.Invoke("codex.app-server.launcher.started", process.Id);

        return (process, isolated
            ? ReadLauncherErrorAsync(process, process.Id, ct, discardStandardError)
            : discardStandardError ? DiscardErrorAsync(process.StandardError, ct) : process.StandardError.ReadToEndAsync(ct));
    }

    internal static void WrapStartInfo(ProcessStartInfo start, string host, string? managedEntry)
    {
        var executable = start.FileName;
        var arguments = start.ArgumentList.ToArray();
        start.FileName = host;
        start.ArgumentList.Clear();
        if (managedEntry is not null) start.ArgumentList.Add(managedEntry);
        start.ArgumentList.Add(LauncherMode);
        start.ArgumentList.Add(executable);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
    }

    private static async Task<string> ReadLauncherErrorAsync(Process process, int pid, CancellationToken ct, bool discard)
    {
        // The launcher sends one machine-readable handshake before exec. Keep it
        // out of the provider UI and preserve the real provider's stderr.
        var stderr = process.StandardError;
        var first = await stderr.ReadLineAsync(ct).ConfigureAwait(false);
        if (first == ReadyPrefix + pid.ToString(CultureInfo.InvariantCulture))
        {
            _observe?.Invoke("codex.app-server.session-isolated", pid);
            first = null;
        }
        else if (first?.StartsWith(FailurePrefix, StringComparison.Ordinal) == true &&
                 int.TryParse(first.AsSpan(FailurePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var errno))
        {
            _observe?.Invoke("codex.app-server.session-failed", pid);
            _observe?.Invoke("codex.app-server.session-errno", errno);
            first = "Could not create an isolated Codex App Server session.";
        }

        if (discard) return await DiscardErrorAsync(stderr, ct).ConfigureAwait(false);
        var rest = await stderr.ReadToEndAsync(ct).ConfigureAwait(false);
        return first is null ? rest : rest.Length == 0 ? first : first + "\n" + rest;
    }

    private static async Task<string> DiscardErrorAsync(StreamReader reader, CancellationToken ct)
    {
        // Keep draining while the warm read-only helper is idle, without retaining
        // raw provider diagnostics or allowing memory to grow during that lease.
        var buffer = new char[4096];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) > 0) { }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        return "";
    }

    public static bool TryRunLauncher(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || args[0] != LauncherMode)
            return false;
        if (args.Length < 3 || string.IsNullOrEmpty(args[1]) ||
            !(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            exitCode = 126;
            return true;
        }

        // The session and group must be initialized BEFORE Codex can spawn Git.
        // execvp preserves the launcher PID, stdio, environment, and working directory.
        var session = CreateSession();
        if (session < 0)
        {
            Console.Error.WriteLine(FailurePrefix + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
            exitCode = 126;
            return true;
        }

        Console.Error.WriteLine(ReadyPrefix + session.ToString(CultureInfo.InvariantCulture));
        Console.Error.Flush();
        var argv = Marshal.AllocHGlobal(checked(args.Length * IntPtr.Size));
        var strings = new nint[args.Length - 1];
        try
        {
            for (var i = 0; i < strings.Length; i++)
            {
                strings[i] = Marshal.StringToCoTaskMemUTF8(args[i + 1]);
                Marshal.WriteIntPtr(argv, i * IntPtr.Size, strings[i]);
            }
            Marshal.WriteIntPtr(argv, strings.Length * IntPtr.Size, 0);
            Execute(strings[0], argv);
            var errno = Marshal.GetLastPInvokeError();
            Console.Error.WriteLine("Could not execute Codex App Server (errno " +
                errno.ToString(CultureInfo.InvariantCulture) + ").");
            exitCode = errno == 2 ? 127 : 126;
            return true;
        }
        finally
        {
            foreach (var pointer in strings) Marshal.FreeCoTaskMem(pointer);
            Marshal.FreeHGlobal(argv);
        }
    }

    [DllImport(LibSystem, EntryPoint = "setsid", SetLastError = true)]
    private static extern int CreateSession();

    [DllImport(LibSystem, EntryPoint = "execvp", SetLastError = true)]
    private static extern int Execute(nint file, nint argv);
}
