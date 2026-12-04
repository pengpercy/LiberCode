using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkWorkerLifecycleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-cursor-worker-");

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
    public async Task UninterruptibleCreateIsForceReapedAndNotReplayed()
    {
        if (FindNode() is not { } node) return;
        var fixture = await PrepareFixtureAsync(node, "create-hang");
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var stream = ProviderSetup.ExecuteCursorSdkTurnAsync(fixture.Request, caller.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync()); // PermissionNotice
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

    private static string? FindNode() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "node.exe" : "node"))
            .FirstOrDefault(File.Exists);

    private async Task<(ProviderTurnRequest Request, string Trace)> PrepareFixtureAsync(string node, string scenario)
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
            export class Agent {
                static async create() {
                    if (scenario === 'create-hang') {
                        mark('create:' + process.pid);
                        await new Promise(() => { setInterval(() => {}, 500); });
                    }
                    mark('create');
                    return new Agent();
                }
                agentId = 'fixture-agent';
                async send() {
                    mark('send');
                    let finish;
                    const done = new Promise((resolve) => { finish = resolve; });
                    return {
                        async *stream() {
                            yield { type: 'assistant', message: { content: [{ type: 'text', text: 'synthetic' }] } };
                            if (scenario === 'wait-for-cancel') await done;
                        },
                        async wait() { return { status: 'finished' }; },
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
        var launch = new ProviderLaunch(node, [bridge, "turn"], new Dictionary<string, string>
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
