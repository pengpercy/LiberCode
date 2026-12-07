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
            Assert.Equal(ProviderStreamEventKind.StartupPhase, turn.Current.Kind);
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
                Assert.Equal(ProviderStreamEventKind.StartupPhase, item.Kind);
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

    [Fact]
    public async Task CancellationWhilePausedAfterTheVendorResultWritesNeitherApprovalNorInterrupt()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' '{"type":"control_request","request_id":"pending","request":{"subtype":"can_use_tool","tool_name":"Read","input":{}}}'
            while [ ! -f send-result ]; do sleep 0.02; done
            printf '%s\n' '{"type":"result","result":"done"}'
            if IFS= read -r extra; then printf '%s\n' "$extra" > extra; fi
            """);
        using var caller = new CancellationTokenSource();
        await ExecutableFixture.RunAsync(async () =>
        {
            await using var turn = new ClaudeCliDriver().ExecuteTurnAsync(request, caller.Token).GetAsyncEnumerator();
            Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(ProviderStreamEventKind.StartupPhase, turn.Current.Kind);
            Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(ProviderStreamEventKind.ApprovalRequired, turn.Current.Kind);
            var approval = Assert.IsType<ProviderApproval>(turn.Current.Approval);
            await File.WriteAllTextAsync(Path.Combine(_root.FullName, "send-result"), "");
            Assert.Equal(ProviderApprovalDecision.Cancelled, await approval.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        });
        Assert.False(File.Exists(Path.Combine(_root.FullName, "extra")));
    }

    [Fact]
    public async Task CancellingOneVendorApprovalDoesNotGrantItOrAffectAnotherQueuedRequest()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' '{"type":"control_request","request_id":"cancelled","request":{"subtype":"can_use_tool","tool_name":"Read","input":{"file_path":"first"}}}'
            while [ ! -f cancel-first ]; do sleep 0.02; done
            printf '%s\n' '{"type":"control_request","request_id":"remaining","request":{"subtype":"can_use_tool","tool_name":"Read","input":{"file_path":"second"}}}'
            printf '%s\n' '{"type":"control_cancel_request","request_id":"cancelled"}'
            IFS= read -r reply || exit 4
            printf '%s\n' "$reply" > reply
            printf '%s\n' '{"type":"result","result":"done"}'
            """);

        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var turn = new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token).GetAsyncEnumerator();
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.StartupPhase, turn.Current.Kind);
            Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(ProviderStreamEventKind.ApprovalRequired, turn.Current.Kind);
            var first = Assert.IsType<ProviderApproval>(turn.Current.Approval);
            await File.WriteAllTextAsync(Path.Combine(_root.FullName, "cancel-first"), "", deadline.Token);
            Assert.Equal(ProviderApprovalDecision.Cancelled, await first.WaitAsync().WaitAsync(deadline.Token));
            Assert.False(first.TryDecide(ProviderApprovalDecision.AllowOnce));
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.ApprovalResolved, turn.Current.Kind);
            Assert.Same(first, turn.Current.Approval);
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.ApprovalRequired, turn.Current.Kind);
            var remaining = Assert.IsType<ProviderApproval>(turn.Current.Approval);
            Assert.NotSame(first, remaining);
            Assert.True(remaining.TryDecide(ProviderApprovalDecision.AllowOnce));
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.ApprovalResolved, turn.Current.Kind);
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.Completed, turn.Current.Kind);
            Assert.False(await turn.MoveNextAsync());
        });
        using var reply = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply")));
        var response = reply.RootElement.GetProperty("response");
        Assert.Equal("remaining", response.GetProperty("request_id").GetString());
        Assert.Equal("allow", response.GetProperty("response").GetProperty("behavior").GetString());
        Assert.Equal("second", response.GetProperty("response").GetProperty("updatedInput").GetProperty("file_path").GetString());
    }

    [Fact]
    public async Task PrematureStdoutClosureBoundsCleanupAndKeepsVendorStderrPrivate()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' "$$" > fixture-pid
            printf '%s\n' 'PRIVATE-STDERR-FIXTURE' >&2
            exec 1>&-
            IFS= read -r extra
            """);

        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await using var turn = new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token).GetAsyncEnumerator();
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.StartupPhase, turn.Current.Kind);
            Assert.True(await turn.MoveNextAsync());
            Assert.Equal(ProviderStreamEventKind.Error, turn.Current.Kind);
            Assert.Contains("关闭了连接", turn.Current.Text);
            Assert.DoesNotContain("PRIVATE-", turn.Current.Text);
            Assert.False(await turn.MoveNextAsync());
        });
        var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "fixture-pid")));
        using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (IsRunning(pid)) await Task.Delay(20, exitDeadline.Token);
    }

    [Fact]
    public async Task SecondNativeRunResumesTheParentAndSendsOnlyTheNextPrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        const string identity = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        var request = await RequestAsync("""
            #!/bin/sh
            run=first
            previous=
            for arg in "$@"; do
                if [ "$previous" = "--resume" ]; then
                    [ "$arg" = "70cd36ea-804c-4d12-aaa1-cee2312067e8" ] || exit 7
                    run=second
                fi
                previous=$arg
            done
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' "$prompt" > "$run-prompt"
            printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
            printf '%s\n' '{"type":"system","subtype":"init","parent_tool_use_id":"child","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e9"}'
            printf '%s\n' '{"type":"result","result":"done"}'
            if IFS= read -r extra; then printf '%s\n' "$extra" > extra; fi
            """);

        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var driver = new ClaudeCliDriver();
            foreach (var turn in new[] { request, request with { Prompt = "Next unique message", ResumeSessionId = identity } })
            {
                var kinds = new List<ProviderStreamEventKind>();
                await foreach (var item in driver.ExecuteTurnAsync(turn, deadline.Token))
                {
                    kinds.Add(item.Kind);
                    if (item.Kind == ProviderStreamEventKind.SessionIdentity) Assert.Equal(identity, item.Text);
                    if (item.Kind == ProviderStreamEventKind.StartupPhase)
                        Assert.Equal(turn.ResumeSessionId is null ? "starting" : "resume", item.Text);
                }
                ProviderStreamEventKind[] expected =
                    [ProviderStreamEventKind.StartupPhase, ProviderStreamEventKind.SessionIdentity, ProviderStreamEventKind.Completed];
                Assert.Equal(expected, kinds);
            }
        });
        var first = await File.ReadAllTextAsync(Path.Combine(_root.FullName, "first-prompt"));
        var second = await File.ReadAllTextAsync(Path.Combine(_root.FullName, "second-prompt"));
        Assert.Contains("Read sample.txt", first);
        Assert.Contains("Next unique message", second);
        Assert.DoesNotContain("Read sample.txt", second);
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
