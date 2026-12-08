using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkWorkerLifecycleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-cursor-worker-");

    [Theory]
    [InlineData(false, "quota-result", true)]
    [InlineData(true, "quota-throw", true)]
    [InlineData(true, "quota-text-only", false)]
    public async Task RealBridgeReportsTypedQuotaWithoutLeakingSdkErrorBody(bool warm, string scenario, bool quota)
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, scenario, warm);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var pool = warm ? new ProviderSetup.CursorSdkWorkerPool() : null;
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, deadline.Token, pool))
            frames.Add(frame);
        var error = Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error);
        Assert.Equal(quota, error.UsageLimit is not null);
        Assert.Null(error.UsageLimit?.ResetAt);
        Assert.DoesNotContain("private fixture marker", error.Text);
        if (scenario == "quota-throw")
        {
            var identity = Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.SessionIdentity);
            Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Cursor, identity.Text, identity));
            Assert.DoesNotContain(frames, frame => frame.Kind == ProviderStreamEventKind.PromptAccepted);
        }
        Assert.Single(await File.ReadAllLinesAsync(fixture.Trace), entry => entry == "send");
    }

    [Theory]
    [InlineData("finish", ProviderStreamEventKind.Completed)]
    [InlineData("dispose-error", ProviderStreamEventKind.Error)]
    [InlineData("dispose-hang", ProviderStreamEventKind.Error)]
    public async Task TerminalIsPublishedAfterBoundedDisposalAndNeverReplays(string scenario, ProviderStreamEventKind kind)
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, scenario);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, deadline.Token))
            frames.Add(frame);
        Assert.Equal(kind, Assert.Single(frames, frame =>
            frame.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error).Kind);
        Assert.Equal("synthetic", Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.TextDelta).Text);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.Equal("send", trace[1]);
        Assert.Equal(scenario == "finish" ? "dispose-done" : "dispose-start", trace[^1]);
        Assert.Single(trace, entry => entry == "send");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrAbandonedIteratorCancelsTheRunAndDisposesTheAgent(bool cancelCaller)
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "wait-for-cancel");
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await using (var stream = ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, caller.Token).GetAsyncEnumerator())
        {
            while (await stream.MoveNextAsync() && stream.Current.Kind != ProviderStreamEventKind.TextDelta) { }
            Assert.Equal(ProviderStreamEventKind.TextDelta, stream.Current.Kind);
            if (cancelCaller)
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await stream.MoveNextAsync(); });
            }
        }
        Assert.Equal(new[] { "create", "send", "cancel", "dispose-start", "dispose-done" },
            await File.ReadAllLinesAsync(fixture.Trace));
    }

    [Fact]
    public async Task WrongResumedAgentDoesNotReceiveThePromptOrCreateAReplacement()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "wrong-resume", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        Assert.Contains(await ReadTurn(fixture.Request, pool), item => item.Kind == ProviderStreamEventKind.Completed);
        await File.WriteAllTextAsync(fixture.Trace, "");
        var frames = await ReadTurn(fixture.Request with { ResumeSessionId = "fixture-agent" }, pool);
        Assert.Contains(frames, item => item.Kind == ProviderStreamEventKind.Error && item.Text.Contains("未发送消息"));
        Assert.DoesNotContain(frames, item => item.Kind == ProviderStreamEventKind.SessionIdentity);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.Contains(trace, item => item.StartsWith("resume:", StringComparison.Ordinal));
        Assert.DoesNotContain(trace, item => item == "send" || item.StartsWith("create", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("rotated-credential")]
    [InlineData("different-owner")]
    [InlineData("different-instance")]
    [InlineData("missing-binding")]
    [InlineData("corrupt-binding")]
    public async Task UnprovenResumeNeverReachesCursorSdkOrSends(string change)
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "reuse", warm: true);
        var first = fixture.Request with { ConversationOwnerId = "thread-a" };
        using (var originalPool = new ProviderSetup.CursorSdkWorkerPool())
            Assert.Contains(await ReadTurn(first, originalPool), frame => frame.Kind == ProviderStreamEventKind.Completed);
        var record = Assert.Single(Directory.GetFiles(Path.Combine(first.SessionDirectory!, "cursor-ownership-v1")));
        Assert.DoesNotContain("fake-fixture-only", await File.ReadAllTextAsync(record));
        await File.WriteAllTextAsync(fixture.Trace, "");

        var resume = first with { ResumeSessionId = "fixture-agent" };
        if (change == "rotated-credential")
            resume = resume with { Launch = resume.Launch! with { Environment = new Dictionary<string, string>(
                resume.Launch.Environment) { ["LIBERCODE_CURSOR_KEY"] = "different-fixture-only" } } };
        if (change == "different-owner") resume = resume with { ConversationOwnerId = "different-thread" };
        if (change == "different-instance") resume = resume with { Selection = resume.Selection with { InstanceId = "other" } };
        if (change == "missing-binding") File.Delete(record);
        if (change == "corrupt-binding") await File.WriteAllTextAsync(record, "partial");
        using var newPool = new ProviderSetup.CursorSdkWorkerPool();
        var frames = await ReadTurn(resume, newPool);
        Assert.Contains("未发送消息", Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error).Text);
        Assert.DoesNotContain(frames, frame => frame.Kind == ProviderStreamEventKind.SessionIdentity);
        Assert.Empty(await File.ReadAllLinesAsync(fixture.Trace));
    }

    [Fact]
    public async Task ExactCredentialCanResumeAfterWorkerLifetimeEnds()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "reuse", warm: true);
        using (var originalPool = new ProviderSetup.CursorSdkWorkerPool())
            Assert.Contains(await ReadTurn(fixture.Request, originalPool), frame => frame.Kind == ProviderStreamEventKind.Completed);
        using var newPool = new ProviderSetup.CursorSdkWorkerPool();
        var frames = await ReadTurn(fixture.Request with { ResumeSessionId = "fixture-agent" }, newPool);
        Assert.Contains(frames, frame => frame.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal("fixture-agent", Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        var receipt = Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.PromptAccepted);
        Assert.True(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Cursor, "fixture-agent", receipt));
        Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Cursor, "other-agent", receipt));
        Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Cursor, "fixture-agent", receipt with { PromptReceiptId = "" }));
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.StartsWith("resume:", trace[4]);
        Assert.NotEqual(trace[0].Split(':')[1], trace[4].Split(':')[1]);
    }

    [Fact]
    public async Task AuthenticationErrorClosesWorkerWithoutAReplacementOrAutomaticSend()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "auth-resume", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        Assert.Contains(await ReadTurn(fixture.Request, pool), frame => frame.Kind == ProviderStreamEventKind.Completed);
        await File.WriteAllTextAsync(fixture.Trace, "");
        var frames = await ReadTurn(fixture.Request with { ResumeSessionId = "fixture-agent" }, pool);
        Assert.Contains("重新登录", Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error).Text);
        Assert.Equal(new[] { "auth-resume" }, await File.ReadAllLinesAsync(fixture.Trace));
    }

    [Fact]
    public async Task UninterruptibleCreateIsForceReapedAndNotReplayed()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "create-hang");
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var stream = ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, caller.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync()); // PermissionNotice
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.StartupPhase, stream.Current.Kind);
        var next = stream.MoveNextAsync().AsTask();
        while (!File.Exists(fixture.Trace)) await Task.Delay(25, caller.Token);
        var start = Stopwatch.StartNew();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.True(start.Elapsed < TimeSpan.FromSeconds(9));
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        var pid = int.Parse(Assert.Single(trace).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            using var process = Process.GetProcessById(pid);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (ArgumentException) { } // Already reaped.
    }

    [Fact]
    public async Task WarmWorkerReusesProcessButCreatesFreshAgentAndBridgeForEachTurn()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "reuse", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        var initial = fixture.Request with
        {
            ConversationOwnerId = "thread-a", Prompt = "first", Orchestrator = new("bridge-first", ["pipe-a"])
        };
        var first = await ReadTurn(initial, pool);
        var second = await ReadTurn(initial with
        {
            Prompt = "second", Orchestrator = new("bridge-second", ["pipe-b"]), ResumeSessionId = "fixture-agent"
        }, pool);
        Assert.Equal(["starting", "ready"], first.Where(frame => frame.Kind == ProviderStreamEventKind.StartupPhase).Select(frame => frame.Text));
        Assert.Equal(["resume", "ready"], second.Where(frame => frame.Kind == ProviderStreamEventKind.StartupPhase).Select(frame => frame.Text));
        Assert.Equal("first", Assert.Single(first, frame => frame.Kind == ProviderStreamEventKind.TextDelta).Text);
        Assert.Equal("second", Assert.Single(second, frame => frame.Kind == ProviderStreamEventKind.TextDelta).Text);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.Equal(8, trace.Length);
        var create = trace[0].Split(':');
        var resume = trace[4].Split(':');
        Assert.Equal("create", create[0]);
        Assert.Equal("resume", resume[0]);
        Assert.Equal(create[1], resume[1]); // same warm OS process
        Assert.Equal(new[] { "bridge-first", "pipe-a", "1" }, create[2..]);
        Assert.Equal(new[] { "bridge-second", "pipe-b", "2" }, resume[2..]); // new Agent and MCP handle
        Assert.Equal("dispose-done", trace[3]); // disposal before the second Agent opens
        Assert.Equal("dispose-done", trace[7]);
    }

    [Theory]
    [InlineData("credential")]
    [InlineData("owner")]
    [InlineData("sandbox")]
    [InlineData("store")]
    public async Task WarmWorkersDoNotCrossScopeBoundaries(string difference)
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "reuse", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        var first = fixture.Request with { ConversationOwnerId = "thread-a" };
        var second = difference switch
        {
            "credential" => first with { Launch = first.Launch! with { Environment =
                new Dictionary<string, string>(first.Launch!.Environment) { ["LIBERCODE_CURSOR_KEY"] = "different-fake-key" } } },
            "owner" => first with { ConversationOwnerId = "thread-b" },
            "sandbox" => first with { RuntimeMode = RuntimeMode.FullAccess, ResumeSessionId = "fixture-agent" },
            _ => first with { SessionDirectory = first.SessionDirectory + "-other" }
        };
        await ReadTurn(first, pool);
        var afterChange = await ReadTurn(second, pool);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.NotEqual(trace[0].Split(':')[1], trace[4].Split(':')[1]);
        if (difference == "sandbox")
            Assert.Contains(afterChange, frame => frame.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task ASecondWorkerCannotWriteTheSameStoreWhileFirstIsActive()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "wait-for-cancel", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await using var first = ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, deadline.Token, pool).GetAsyncEnumerator();
        while (await first.MoveNextAsync() && first.Current.Kind != ProviderStreamEventKind.TextDelta) { }
        Assert.Equal(ProviderStreamEventKind.TextDelta, first.Current.Kind);
        var second = await ReadTurn(fixture.Request with { ConversationOwnerId = "different-owner" }, pool);
        Assert.Contains(second, frame => frame.Kind == ProviderStreamEventKind.Error);
        Assert.Single(await File.ReadAllLinesAsync(fixture.Trace), value => value == "send");
    }

    [Fact]
    public async Task PoolDisposalReapsIdleProcess()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "reuse", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        await ReadTurn(fixture.Request, pool);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        var pid = int.Parse(trace[0].Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        using var process = Process.GetProcessById(pid);
        Assert.False(process.HasExited);
        pool.Dispose();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await process.WaitForExitAsync(deadline.Token);
    }

    [Fact]
    public async Task CursorTimesOutBeforeSendAcknowledgementWithoutRetryingAnAmbiguousSend()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "send-hang", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        var frames = await ReadTurn(fixture.Request, pool, startupDeadline: TimeSpan.FromSeconds(2));

        Assert.Contains(frames, frame => frame.Kind == ProviderStreamEventKind.SessionIdentity);
        var error = Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error);
        Assert.Contains("启动本轮超时", error.Text);
        var trace = await File.ReadAllLinesAsync(fixture.Trace);
        Assert.Single(trace, entry => entry == "send");
        Assert.DoesNotContain(frames, frame => frame.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task CursorStreamCanContinuePastTheStartupDeadlineAfterAcknowledgement()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "slow-stream", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        var frames = await ReadTurn(fixture.Request, pool, startupDeadline: TimeSpan.FromSeconds(1));

        Assert.Contains(frames, frame => frame.Kind == ProviderStreamEventKind.TextDelta);
        Assert.Contains(frames, frame => frame.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task OversizedWorkerOutputIsNeverDeliveredOrReplayed()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "oversize", warm: true);
        using var pool = new ProviderSetup.CursorSdkWorkerPool();
        var frames = await ReadTurn(fixture.Request, pool);

        Assert.Contains("数据过大", Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error).Text);
        Assert.DoesNotContain(frames, frame => frame.Kind is ProviderStreamEventKind.TextDelta or ProviderStreamEventKind.Completed);
        Assert.Single(await File.ReadAllLinesAsync(fixture.Trace), entry => entry == "send");
    }

    private static async Task<List<ProviderStreamEvent>> ReadTurn(ProviderTurnRequest request,
        ProviderSetup.CursorSdkWorkerPool pool, TimeSpan? startupDeadline = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in ProviderSetup.ExecuteCursorSdkTurnAsync(request, deadline.Token, pool, startupDeadline))
            frames.Add(frame);
        return frames;
    }

    private static string? FindNode() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "node.exe" : "node"))
            .FirstOrDefault(File.Exists);

    private async Task<(ProviderTurnRequest Request, string Trace)> PrepareFixtureAsync(string node, string scenario, bool warm = false)
    {
        var bridge = Path.Combine(_root.FullName, "cursor-sdk.mjs");
        await using (var resource = typeof(ProviderSetup).Assembly.GetManifestResourceStream("LiberCode.Providers.cursor-sdk.mjs")!)
        await using (var output = File.Create(bridge))
            await resource.CopyToAsync(output);
        var sdk = Path.Combine(_root.FullName, "node_modules", "@cursor", "sdk");
        Directory.CreateDirectory(sdk);
        await File.WriteAllTextAsync(Path.Combine(sdk, "package.json"), """{"type":"module","exports":"./stub.mjs"}""");
        await File.WriteAllTextAsync(Path.Combine(sdk, "stub.mjs"), """
            import { appendFileSync } from 'node:fs';
            const scenario = process.env.TEST_CURSOR_SCENARIO;
            const mark = (line) => appendFileSync(process.env.TEST_CURSOR_TRACE, line + '\n');
            export const Cursor = {};
            export class JsonlLocalAgentStore {}
            let next = 0;
            export class Agent {
                static async create(options) {
                    if (scenario === 'reuse') return Agent.open('create', options);
                    if (scenario === 'create-hang') {
                        mark('create:' + process.pid);
                        await new Promise(() => { setInterval(() => {}, 500); });
                    }
                    mark('create');
                    return new Agent();
                }
                static async resume(id, options) {
                    if (id !== 'fixture-agent') throw new Error('unexpected continuation');
                    if (scenario === 'auth-resume') {
                        mark('auth-resume');
                        throw Object.assign(new Error('private fixture marker'), { name: 'AuthenticationError' });
                    }
                    const resumed = Agent.open('resume', options);
                    if (scenario === 'wrong-resume') resumed.agentId = 'different-agent';
                    return resumed;
                }
                static open(action, options) {
                    const mcp = options.mcpServers?.libercode;
                    if (!options.local.sandboxOptions.enabled) throw new Error('sandbox disabled');
                    mark(action + ':' + process.pid + ':' + (mcp?.command ?? '') + ':' + (mcp?.args?.[0] ?? '') + ':' + (++next));
                    return new Agent();
                }
                agentId = 'fixture-agent';
                async send(message) {
                    mark('send');
                    if (scenario === 'send-hang') await new Promise(() => { setInterval(() => {}, 500); });
                    if (scenario === 'quota-throw')
                        throw Object.assign(new Error('private fixture marker'), { status: 429 });
                    let finish;
                    const done = new Promise((resolve) => { finish = resolve; });
                    return {
                        async *stream() {
                            if (scenario === 'slow-stream') await new Promise((resolve) => setTimeout(resolve, 1500));
                            const text = scenario === 'reuse' ? message : scenario === 'oversize' ? 'X'.repeat(5 * 1024 * 1024) : 'synthetic';
                            yield { type: 'assistant', message: { content: [{ type: 'text', text }] } };
                            if (scenario === 'wait-for-cancel') await done;
                        },
                        async wait() {
                            if (scenario === 'quota-result')
                                return { status: 'failed', error: { code: 'PRO_USER_USAGE_LIMIT', message: 'private fixture marker' } };
                            if (scenario === 'quota-text-only')
                                return { status: 'failed', error: { message: '429 quota: private fixture marker' } };
                            return { status: 'finished' };
                        },
                        async cancel() { mark('cancel'); finish(); },
                    };
                }
                async [Symbol.asyncDispose]() {
                    mark('dispose-start');
                    if (scenario === 'dispose-error') throw new Error('private fixture marker');
                    if (scenario === 'dispose-hang') await new Promise(() => {});
                    await new Promise((resolve) => setTimeout(resolve, 60));
                    mark('dispose-done');
                }
            }
            """);

        var trace = Path.Combine(_root.FullName, "trace");
        var launch = new ProviderLaunch(node, [bridge, warm ? "worker" : "turn"], new Dictionary<string, string>
        {
            ["LIBERCODE_CURSOR_KEY"] = "fake-fixture-only",
            ["TEST_CURSOR_SCENARIO"] = scenario,
            ["TEST_CURSOR_TRACE"] = trace
        });
        return (new(_root.FullName, "Synthetic prompt", new("fixture", ProviderDriverKind.Cursor, "model", ""),
            RuntimeMode.Auto, InteractionMode.Default, launch, SessionDirectory: Path.Combine(_root.FullName, "session")), trace);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
