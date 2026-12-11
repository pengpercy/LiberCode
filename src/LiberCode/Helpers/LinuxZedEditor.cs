using System.ComponentModel;
using System.Diagnostics;
using LiberCode.Core.Processes;

namespace LiberCode.Helpers;

internal static class LinuxZedEditor
{
    public static async Task<string?> FindAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) return null;
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        scan.CancelAfter(TimeSpan.FromSeconds(2));
        var environment = NewStart().Environment;
        var path = environment.TryGetValue("PATH", out var inherited) ? inherited : null;
        var home = environment.TryGetValue("HOME", out var directory) ? directory : null;
        IEnumerable<string> candidates = (path ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (home is not null && Path.IsPathFullyQualified(home))
            candidates = candidates.Prepend(Path.Combine(home, ".local", "bin"));
        foreach (var bin in candidates.Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal).Take(32))
        {
            foreach (var name in new[] { "zed", "zeditor" })
            {
                if (scan.IsCancellationRequested) return null;
                var executable = Path.Combine(bin, name);
                if (await IsZedAsync(executable, scan.Token).ConfigureAwait(false)) return executable;
            }
        }
        return null;
    }

    private static async Task<bool> IsZedAsync(string executable, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
        Process? process = null;
        try
        {
            const UnixFileMode executableBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if (!File.Exists(executable) || (File.GetUnixFileMode(executable) & executableBits) == 0)
                return false;
            var start = NewStart();
            start.FileName = executable;
            // Editor discovery does not inspect or start anything in the current project.
            start.WorkingDirectory = Path.GetDirectoryName(executable)!;
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.ArgumentList.Add("--version");
            process = Process.Start(start);
            if (process is null) return false;

            var stdout = ReadPrefixAsync(process.StandardOutput, deadline.Token);
            var stderr = ReadPrefixAsync(process.StandardError, deadline.Token);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return process.ExitCode == 0 && (LooksLikeZed(await stdout.ConfigureAwait(false)) ||
                LooksLikeZed(await stderr.ConfigureAwait(false)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
                process.Dispose();
            }
        }
    }

    private static bool LooksLikeZed(string output)
    {
        var line = output.TrimStart();
        if (!line.StartsWith("Zed ", StringComparison.OrdinalIgnoreCase)) return false;
        var version = line[4..].Split([' ', '\t', '\r', '\n', '-', '+'], 2)[0];
        return Version.TryParse(version, out _);
    }

    private static async Task<string> ReadPrefixAsync(StreamReader stream, CancellationToken token)
    {
        var prefix = new char[512];
        var length = await stream.ReadBlockAsync(prefix.AsMemory(), token).ConfigureAwait(false);
        return new string(prefix, 0, length);
    }

    public static async Task<bool> OpenAsync(string executable, string fullPath, CancellationToken token)
    {
        // Check again so a CLI that disappeared or was replaced while the
        // chooser was open does not silently become a different tool.
        if (!Path.IsPathFullyQualified(fullPath) || !await IsZedAsync(executable, token).ConfigureAwait(false) ||
            token.IsCancellationRequested)
            return false;
        try
        {
            var start = NewStart();
            start.FileName = executable;
            start.ArgumentList.Add(fullPath);
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException)
        {
            return false;
        }
    }

    private static ProcessStartInfo NewStart()
    {
        var start = new ProcessStartInfo { UseShellExecute = false };
        AppImageChildEnvironment.StripInherited(start.Environment, linux: true);
        start.Environment.Remove("ELECTRON_RUN_AS_NODE");
        return start;
    }
}
