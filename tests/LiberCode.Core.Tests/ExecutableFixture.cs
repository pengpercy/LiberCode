namespace LiberCode.Core.Tests;

/// <summary>
/// Writes executable shell fixtures and launches them safely.
/// Linux can report ETXTBSY ("Text file busy") when a freshly written script is
/// exec'd while a write handle on it is still being released, which makes
/// fixture tests flaky under parallel runs. Writing through an explicitly
/// disposed handle plus a short retry on that specific error keeps them stable.
/// </summary>
internal static class ExecutableFixture
{
    public static async Task<string> WriteAsync(string path, string script)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("POSIX shell fixtures require Unix file permissions.");
        await File.WriteAllTextAsync(path, script);

        // Force the write handle closed and flushed before anything execs the file.
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough))
        {
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>
    /// Runs a launch that execs a freshly written fixture, retrying only the
    /// ETXTBSY race. Any other failure surfaces unchanged.
    /// </summary>
    public static async Task<T> RunAsync<T>(Func<Task<T>> launch)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await launch();
            }
            catch (System.ComponentModel.Win32Exception ex) when (attempt < 20 && IsTextFileBusy(ex))
            {
                await Task.Delay(25);
            }
        }
    }

    public static async Task RunAsync(Func<Task> launch)
    {
        await RunAsync(async () =>
        {
            await launch();
            return true;
        });
    }

    private static bool IsTextFileBusy(System.ComponentModel.Win32Exception ex) =>
        ex.Message.Contains("Text file busy", StringComparison.OrdinalIgnoreCase);
}
