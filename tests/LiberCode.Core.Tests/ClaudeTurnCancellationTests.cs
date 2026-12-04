using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeTurnCancellationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-cancel-");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationWhileAnApprovalIsPendingSendsOnlyAnInterruptAndThenStops(bool ignoreInterrupt)
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' '{"type":"control_request","request_id":"fixture-approval","request":{"subtype":"can_use_tool","tool_name":"Read","input":{"file_path":"sample.txt"}}}'
            IFS= read -r interrupt || exit 4
            printf '%s\n' "$interrupt" > interrupt
            __IGNORE__
            """.Replace("__IGNORE__", ignoreInterrupt ? """
                printf '%s\n' "$$" > fixture-pid
                while IFS= read -r extra; do printf '%s\n' "$extra" > extra; done
                """ : "exit 0", StringComparison.Ordinal));
        using var caller = new CancellationTokenSource();
        await ExecutableFixture.RunAsync(async () =>
        {
            await using var turn = new ClaudeCliDriver().ExecuteTurnAsync(request, caller.Token).GetAsyncEnumerator();
            Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(ProviderStreamEventKind.ApprovalRequired, turn.Current.Kind);

            // Cancellation while paused on the approval must clear pending work even if
            // the app has not yet resumed enumeration. The provider can only see interrupt.
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        });

        using var frame = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "interrupt")));
        Assert.Equal("control_request", frame.RootElement.GetProperty("type").GetString());
        Assert.Equal("libercode-interrupt", frame.RootElement.GetProperty("request_id").GetString());
        Assert.Equal("interrupt", frame.RootElement.GetProperty("request").GetProperty("subtype").GetString());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "extra")));
        if (ignoreInterrupt)
        {
            var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "fixture-pid")));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (IsRunning(pid)) await Task.Delay(20, deadline.Token);
        }
    }

    [Fact]
    public async Task CancellationBeforeInitializeSucceedsDoesNotWriteAnInterrupt()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' "$init" > startup
            if IFS= read -r extra; then printf '%s\n' "$extra" > extra; fi
            """);
        using var caller = new CancellationTokenSource();
        var collect = ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var item in new ClaudeCliDriver().ExecuteTurnAsync(request, caller.Token))
                Assert.Fail($"Unexpected event: {item.Kind}");
        });
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!File.Exists(Path.Combine(_root.FullName, "startup")))
                await Task.Delay(20, deadline.Token);
        }
        finally { caller.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collect.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "extra")));
    }

    private async Task<ProviderTurnRequest> RequestAsync(string script)
    {
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude-fixture"), script);
        return new(_root.FullName, "Read sample.txt", new("fixture", ProviderDriverKind.Claude, "fixture", "default"),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
