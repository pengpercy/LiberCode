using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Tests;

/// <summary>
/// Writes executable shell fixtures and launches them safely.
/// Linux can report ETXTBSY ("Text file busy") when a freshly written script is
/// exec'd while a forked child still holds a writable descriptor. Have a
/// separate process write the fixture so the parallel test host never owns
/// that descriptor, and wait for the writer to exit before returning the path.
/// </summary>
internal static class ExecutableFixture
{
    public static async Task<string> WriteAsync(string path, string script)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("POSIX shell fixtures require Unix file permissions.");

        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("umask 077; /bin/cat > \"$1\" && /bin/chmod 700 \"$1\"");
        start.ArgumentList.Add("executable-fixture");
        start.ArgumentList.Add(Path.GetFullPath(path));

        using var writer = Process.Start(start) ?? throw new IOException("Could not start the fixture writer.");
        using (var input = writer.StandardInput)
            await input.WriteAsync(script);
        await writer.WaitForExitAsync();
        if (writer.ExitCode != 0)
            throw new IOException($"The fixture writer exited with status {writer.ExitCode}.");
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
