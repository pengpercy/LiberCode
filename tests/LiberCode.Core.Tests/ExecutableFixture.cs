using System.Text;

namespace LiberCode.Core.Tests;

/// <summary>
/// Writes executable shell fixtures and launches them safely.
/// Linux can report ETXTBSY ("Text file busy") when a freshly written script is
/// exec'd while a write handle on it is still being released, which makes
/// fixture tests flaky under parallel runs. Fixtures are written synchronously
/// with a flushed, fully closed handle, and launches retry that specific error.
/// </summary>
internal static class ExecutableFixture
{
    public static Task<string> WriteAsync(string path, string script)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("POSIX shell fixtures require Unix file permissions.");

        // Write synchronously with a flushed, fully closed handle: an async write can
        // still have its handle close pending after the await completes, and Linux then
        // reports ETXTBSY when the script is exec'd.
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough))
        {
            var bytes = Encoding.UTF8.GetBytes(script);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Task.FromResult(path);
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
