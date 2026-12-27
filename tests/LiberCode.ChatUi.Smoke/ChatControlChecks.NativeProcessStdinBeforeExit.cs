using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private const string StdinBeforeExitPayload = "stdin payload";
    internal const string StdinBeforeExitProbeSwitch = "--native-process-stdin-echo-probe";

    internal static void NativeProcessStdinBeforeExit()
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing smoke process path.");
        var assembly = typeof(ChatControlChecks).Assembly.Location;
        Require(Path.IsPathFullyQualified(host) && File.Exists(host) &&
            Path.IsPathFullyQualified(assembly) && File.Exists(assembly), "the exact running smoke host and assembly exist");
        var start = new ProcessStartInfo(host) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(assembly);
        start.ArgumentList.Add(StdinBeforeExitProbeSwitch);
        Console.WriteLine("Native process stdin preflight: actual local smoke host, fixed inert child selector, exact frozen payload and bounded owned process.");
        // This is the actual production process runner, not a duplicated
        // sequencing helper, mocked command, shell or provider invocation.
        // Run it off the headless UI synchronization context.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, StdinBeforeExitPayload, deadline.Token),
            deadline.Token).GetAwaiter().GetResult();
        Require(result.ExitCode == 0 && result.StdOut == StdinBeforeExitPayload && result.StdErr == "" &&
            !deadline.IsCancellationRequested,
            "child exits successfully only after exact frozen stdin is received and echoes that same payload without a newline");
        Console.WriteLine("Native process stdin accepted: actual production runner delivers stdin payload before child exit, exact stdout and exit 0, no shell or provider.");
    }

    // Only the test executable recognizes this exact argument, before Avalonia
    // initialization. Accept one bounded fixed input through stdin, require
    // EOF, and emit only the actual received bytes. No other data or commands.
    internal static async Task<int> NativeProcessStdinEchoProbe()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var expected = Encoding.UTF8.GetBytes(StdinBeforeExitPayload);
        var buffer = new byte[expected.Length + 1];
        try
        {
            using var input = Console.OpenStandardInput();
            int used = 0;
            while (used < buffer.Length)
            {
                var read = await input.ReadAsync(buffer.AsMemory(used), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                used += read;
            }
            if (used != expected.Length || !buffer.AsSpan(0, used).SequenceEqual(expected)) return 4;
            using var output = Console.OpenStandardOutput();
            await output.WriteAsync(buffer.AsMemory(0, used), deadline.Token).ConfigureAwait(false);
            await output.FlushAsync(deadline.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return 5; }
    }
}
