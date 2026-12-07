using System.Diagnostics;
using System.Text;

namespace LiberCode.Providers;

internal static class ProviderProbeProcess
{
    // Each stream can retain at most 8 MiB of UTF-16 data. Live RPC has a
    // separate streaming lifecycle; this helper is for finite CLI commands.
    private const int DefaultMaxCharacters = 4 * 1024 * 1024;

    internal static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        ProcessStartInfo start, CancellationToken ct, int maxCharacters = DefaultMaxCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharacters);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch provider.");
        if (start.RedirectStandardInput) process.StandardInput.Close();
        using var stop = ct.Register(() => ProviderProcess.Stop(process));
        var stdout = ReadBoundedAsync(process.StandardOutput);
        var stderr = ReadBoundedAsync(process.StandardError);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        finally
        {
            ProviderProcess.Stop(process);
        }

        async Task<string> ReadBoundedAsync(StreamReader reader)
        {
            var builder = new StringBuilder(Math.Min(maxCharacters, 8192));
            var buffer = new char[8192];
            try
            {
                while (await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) is > 0 and var count)
                {
                    if (count > maxCharacters - builder.Length)
                        throw new ProviderStartupOutputLimitException("Provider startup command exceeded its output limit.");
                    builder.Append(buffer, 0, count);
                }
                return builder.ToString();
            }
            catch
            {
                // Stop immediately; otherwise the child can block trying to write
                // the stream we just stopped draining while WhenAll waits.
                ProviderProcess.Stop(process);
                throw;
            }
        }
    }
}
