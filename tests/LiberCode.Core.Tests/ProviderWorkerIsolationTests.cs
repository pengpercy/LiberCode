using System.Diagnostics;
using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderWorkerIsolationTests
{
    [Fact]
    public async Task CursorWorkerIsOwnedByRouterAndNeverCrossesConversationCredentialsWorkspaceOrMode()
    {
        var executable = OperatingSystem.IsWindows() ? "node.exe" : "node";
        var node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, executable)).FirstOrDefault(File.Exists);
        if (node is null) return;
        var root = Directory.CreateTempSubdirectory("libercode-worker-isolation-");
        try
        {
            var bridge = Path.Combine(root.FullName, "cursor-sdk.mjs");
            await using (var resource = typeof(ProviderSetup).Assembly.GetManifestResourceStream("LiberCode.Providers.cursor-sdk.mjs")!)
            await using (var output = File.Create(bridge))
                await resource.CopyToAsync(output);
            var sdk = root.CreateSubdirectory("node_modules").CreateSubdirectory("@cursor").CreateSubdirectory("sdk");
            await File.WriteAllTextAsync(Path.Combine(sdk.FullName, "package.json"), """{"type":"module","exports":"./stub.mjs"}""");
            await File.WriteAllTextAsync(Path.Combine(sdk.FullName, "stub.mjs"), """
                import { randomUUID } from 'node:crypto';
                export const Cursor = {};
                export class JsonlLocalAgentStore {}
                export class Agent {
                    static async create(options) { return new Agent(randomUUID(), options); }
                    static async resume(id, options) { return new Agent(id, options); }
                    constructor(id, options) { this.agentId = id; this.options = options; }
                    async send() {
                        const { apiKey, local, mcpServers } = this.options;
                        const result = [process.pid, apiKey, local.cwd, local.autoReview,
                            mcpServers?.libercode?.args?.[0] ?? 'absent'].join('|');
                        return {
                            async *stream() {
                                yield { type: 'assistant', message: { content: [{ type: 'text', text: result }] } };
                            },
                            async wait() { return { status: 'finished' }; },
                        };
                    }
                    async [Symbol.asyncDispose]() {}
                }
                """);
            var workA = root.CreateSubdirectory("work-a").FullName;
            var workB = root.CreateSubdirectory("work-b").FullName;
            var store = root.CreateSubdirectory("shared-fixture-store").FullName;
            ProviderLaunch Launch(string key) => new(node, [bridge, "worker"],
                new Dictionary<string, string> { ["LIBERCODE_CURSOR_KEY"] = key });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var router = new ProviderRouter();
            var adapter = Assert.IsAssignableFrom<IStreamingProviderDriver>(router.Resolve(ProviderDriverKind.Cursor));
            var request = new ProviderTurnRequest(workA, "input",
                new("fixture", ProviderDriverKind.Cursor, "fixture-model", ""), RuntimeMode.Auto,
                InteractionMode.Default, Launch("fixture-key-a"), new(LoginMethod: "sdk"),
                SessionDirectory: store, Orchestrator: new("fixture-bridge", ["first"]),
                ConversationOwnerId: "conversation-a");

            var first = await RunAsync(adapter, request, timeout.Token);
            var same = await RunAsync(adapter, request with
            {
                Orchestrator = new("fixture-bridge", ["second"]),
                ResumeSessionId = first.AgentId
            }, timeout.Token);
            Assert.Equal(first.Pid, same.Pid); // Reuse only the process, never the prior Agent or MCP options.
            Assert.Equal("first", first.Bridge);
            Assert.Equal("second", same.Bridge);

            var differentOwner = await RunAsync(adapter, request with { ConversationOwnerId = "conversation-b" }, timeout.Token);
            var differentKey = await RunAsync(adapter, request with { Launch = Launch("fixture-key-b") }, timeout.Token);
            var differentWorkspace = await RunAsync(adapter, request with { WorkingDirectory = workB }, timeout.Token);
            var differentPolicy = await RunAsync(adapter, request with { RuntimeMode = RuntimeMode.FullAccess }, timeout.Token);
            var plan = await RunAsync(adapter, request with { InteractionMode = InteractionMode.Plan }, timeout.Token);
            Assert.Equal(6, new[] { first.Pid, differentOwner.Pid, differentKey.Pid, differentWorkspace.Pid, differentPolicy.Pid, plan.Pid }.Distinct().Count());
            Assert.Equal("fixture-key-b", differentKey.Key);
            Assert.Equal(workB, differentWorkspace.Workspace);
            Assert.True(first.AutoReview);
            Assert.False(differentPolicy.AutoReview);

            using var idleProcess = Process.GetProcessById(plan.Pid);
            Assert.False(idleProcess.HasExited);
            router.Dispose();
            Assert.Null(router.Resolve(ProviderDriverKind.Cursor));
            await idleProcess.WaitForExitAsync(timeout.Token);

            using var newRouter = new ProviderRouter();
            var fresh = await RunAsync(Assert.IsAssignableFrom<IStreamingProviderDriver>(newRouter.Resolve(ProviderDriverKind.Cursor)),
                request with { RuntimeMode = RuntimeMode.FullAccess }, timeout.Token);
            Assert.NotEqual(differentPolicy.Pid, fresh.Pid);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<(int Pid, string Key, string Workspace, bool AutoReview, string Bridge, string AgentId)> RunAsync(
        IStreamingProviderDriver adapter, ProviderTurnRequest request, CancellationToken token)
    {
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in adapter.ExecuteTurnAsync(request, token)) frames.Add(frame);
        Assert.Equal(ProviderStreamEventKind.Completed, Assert.Single(frames,
            frame => frame.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error).Kind);
        var text = Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.TextDelta).Text.Split('|');
        Assert.Equal(5, text.Length);
        return (int.Parse(text[0], CultureInfo.InvariantCulture), text[1], text[2], bool.Parse(text[3]), text[4],
            Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.SessionIdentity).Text);
    }
}
