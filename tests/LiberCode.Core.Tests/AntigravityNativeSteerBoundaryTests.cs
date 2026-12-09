using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AntigravityNativeSteerBoundaryTests
{
    [Theory]
    [InlineData("1.4.9")]
    [InlineData("unknown")]
    [InlineData("")]
    public async Task OlderOrUnknownRuntimeDoesNotSendConcurrentPrompt(string version)
    {
        if (OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateTempSubdirectory("libercode-agy-steer-");
        try
        {
            // Even a same-session notification with a purported turn ID and a generic
            // capability flag are not evidence that a follow-up is conditional or acknowledged.
            await File.WriteAllTextAsync(Path.Combine(workspace.FullName, "acp"), """
                IFS= read -r init || exit 1
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentInfo":{"name":"agy","version":"__VERSION__"},"agentCapabilities":{"sessionCapabilities":{"resume":{},"steer":{}},"promptCapabilities":{"steer":true}}}}'
                IFS= read -r setup || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","modes":{"currentModeId":"default","availableModes":[{"id":"default"}]}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","turnId":"fixture-turn","content":{"text":"still working"}}}}'
                while [ ! -f release ]; do
                  sleep 0.01
                done
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """.Replace("__VERSION__", version, StringComparison.Ordinal) + "\n");

            // Invoke the real managed driver with a registration callback, not a
            // mocked capability evaluator. The fixture holds the wire prompt open.
            var root = workspace.FullName;
            var launch = new ProviderLaunch("/bin/sh", ["acp", "--gemini-dir", root, "--app-data-dir", "antigravity-acp"],
                new Dictionary<string, string> { ["GEMINI_HOME"] = root, ["AGY_ACP_FORCE_FILE_STORAGE"] = "1" });
            var leases = new List<ProviderNativeSteerRegistration>();
            var request = new ProviderTurnRequest(root, "initial", new("agy", ProviderDriverKind.Antigravity, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default, launch, ConversationOwnerId: "fixture-owner",
                NativeSteerRunId: Guid.NewGuid(), RegisterNativeSteer: lease => { if (lease is not null) leases.Add(lease); });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = new List<ProviderStreamEvent>();
            await foreach (var evt in new AcpClientDriver().ExecuteTurnAsync(request, timeout.Token))
            {
                events.Add(evt);
                if (evt.Kind != ProviderStreamEventKind.TextDelta) continue;
                Assert.Empty(leases);
                await File.WriteAllTextAsync(Path.Combine(root, "release"), "", timeout.Token);
            }

            using var wire = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "prompt.json"), timeout.Token));
            Assert.Equal("session/prompt", wire.RootElement.GetProperty("method").GetString());
            Assert.Equal("fixture-session", wire.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            Assert.Equal("fixture-session", Assert.Single(events, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text);
            Assert.Equal("still working", Assert.Single(events, e => e.Kind == ProviderStreamEventKind.TextDelta).Text);
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.Empty(leases);
        }
        finally { workspace.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("success", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("reject", NativeSteerOutcome.Rejected)]
    [InlineData("foreign", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("malformed", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("disconnect", NativeSteerOutcome.OutcomeUnknown)]
    public async Task ManagedAcpUsesSeparateConcurrentPromptAndOnlyReportsCorrelatedSessionOutcome(
        string scenario, NativeSteerOutcome expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var workspace = Directory.CreateTempSubdirectory("libercode-agy-active-prompt-");
        try
        {
            var root = workspace.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "scenario"), scenario);
            await File.WriteAllTextAsync(Path.Combine(root, "acp"), """
                IFS= read -r init || exit 1
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentInfo":{"name":"agy","version":"agy_acp_server_1.5.0"}}}'
                IFS= read -r setup || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","modes":{"currentModeId":"default","availableModes":[{"id":"default"}]}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" > initial.json
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","content":{"text":"original reply"}}}}'
                IFS= read -r steer || exit 4
                printf '%s\n' "$steer" > steer.json
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"another-session","update":{"sessionUpdate":"usage_update"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"usage_update"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                case "$(cat scenario)" in
                  success)
                    printf '%s\n' '{"jsonrpc":"2.0","id":21,"result":{"stopReason":"end_turn"}}'
                    printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","content":{"text":"follow-up reply"}}}}'
                    printf '%s\n' '{"jsonrpc":"2.0","id":20,"result":{"stopReason":"end_turn"}}';;
                  reject) printf '%s\n' '{"jsonrpc":"2.0","id":20,"error":{"code":-32600,"message":"ended"}}';;
                  foreign) printf '%s\n' '{"jsonrpc":"2.0","id":20,"result":{"sessionId":"another-session","stopReason":"end_turn"}}';;
                  malformed) printf '%s\n' '{"jsonrpc":"2.0","id":20,"result":{"sessionId":25,"stopReason":"end_turn"}}';;
                  disconnect) exit 0;;
                esac
                IFS= read -r extra && printf '%s\n' "$extra" > duplicate.json
                """ + "\n");

            ProviderNativeSteerRegistration? captured = null;
            var selection = new ModelSelection("agy", ProviderDriverKind.Antigravity, "default", "");
            var request = new ProviderTurnRequest(root, "initial", selection, RuntimeMode.FullAccess, InteractionMode.Default,
                new("/bin/sh", ["acp", "--gemini-dir", root, "--app-data-dir", "antigravity-acp"],
                    new Dictionary<string, string> { ["GEMINI_HOME"] = root, ["AGY_ACP_FORCE_FILE_STORAGE"] = "1" }),
                ConversationOwnerId: "fixture-owner", NativeSteerRunId: Guid.NewGuid(),
                RegisterNativeSteer: registration => captured ??= registration);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            var events = new List<ProviderStreamEvent>();
            Task<NativeSteerOutcome>? result = null;
            await foreach (var evt in new AcpClientDriver().ExecuteTurnAsync(request, budget.Token))
            {
                events.Add(evt);
                if (evt.Kind != ProviderStreamEventKind.TextDelta || result is not null) continue;
                var live = Assert.IsType<ProviderNativeSteerRegistration>(captured);
                Assert.Equal("fixture-session", live.Identity.ThreadId);
                var running = new ComposerRunningTurn(selection, RuntimeMode.FullAccess, InteractionMode.Default);
                result = live.Lease.TrySendAsync("please also check this", true,
                    () => new(live.Identity, running, true, false, false, false), budget.Token).AsTask();
            }

            Assert.Equal(expected, await (result ?? throw new InvalidOperationException("Fixture did not dispatch.")));
            Assert.False(File.Exists(Path.Combine(root, "duplicate.json")));
            using var initial = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "initial.json"), budget.Token));
            using var follow = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "steer.json"), budget.Token));
            Assert.Equal(3, initial.RootElement.GetProperty("id").GetInt32());
            Assert.Equal(20, follow.RootElement.GetProperty("id").GetInt32());
            Assert.Equal("session/prompt", follow.RootElement.GetProperty("method").GetString());
            Assert.Equal("fixture-session", follow.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            Assert.Equal("please also check this", follow.RootElement.GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString());
            Assert.False(follow.RootElement.GetProperty("params").TryGetProperty("turnId", out _));
            var boundary = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.NativeFollowUpReplyBoundary);
            if (scenario == "success")
            {
                var answer = Assert.Single(events, evt => evt is { Kind: ProviderStreamEventKind.TextDelta, Text: "follow-up reply" });
                Assert.True(events.IndexOf(boundary) < events.IndexOf(answer));
                Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            }
            else if (scenario == "disconnect")
                Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
            Assert.False(captured!.Lease.IsAvailable);
        }
        finally { workspace.Delete(recursive: true); }
    }


    [Fact]
    public async Task ObservedInitialTerminalRetiresAdmissionBeforeAnotherPromptCanReachAgy()
    {
        if (!OperatingSystem.IsLinux()) return;
        var workspace = Directory.CreateTempSubdirectory("libercode-agy-steer-terminal-");
        try
        {
            var root = workspace.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "acp"), """
                IFS= read -r init || exit 1
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentInfo":{"version":"v1.5.1"}}}'
                IFS= read -r setup || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","modes":{"currentModeId":"default","availableModes":[{"id":"default"}]}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","content":{"text":"original reply"}}}}'
                while [ ! -f finish ]; do sleep 0.01; done
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                IFS= read -r next && printf '%s\n' "$next" > replay.json
                """);
            ProviderNativeSteerRegistration? captured = null;
            var selection = new ModelSelection("agy", ProviderDriverKind.Antigravity, "default", "");
            var request = new ProviderTurnRequest(root, "initial", selection, RuntimeMode.FullAccess, InteractionMode.Default,
                new("/bin/sh", ["acp", "--gemini-dir", root, "--app-data-dir", "antigravity-acp"],
                    new Dictionary<string, string> { ["GEMINI_HOME"] = root, ["AGY_ACP_FORCE_FILE_STORAGE"] = "1" }),
                ConversationOwnerId: "fixture-owner", NativeSteerRunId: Guid.NewGuid(),
                RegisterNativeSteer: registration => captured ??= registration);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            await foreach (var evt in new AcpClientDriver().ExecuteTurnAsync(request, budget.Token))
            {
                if (evt.Kind != ProviderStreamEventKind.TextDelta) continue;
                var live = Assert.IsType<ProviderNativeSteerRegistration>(captured);
                Assert.True(live.Lease.IsAvailable);
                await File.WriteAllTextAsync(Path.Combine(root, "finish"), "", budget.Token);
                while (live.Lease.IsAvailable) await Task.Delay(10, budget.Token);
                var running = new ComposerRunningTurn(selection, RuntimeMode.FullAccess, InteractionMode.Default);
                Assert.Equal(NativeSteerOutcome.Unavailable, await live.Lease.TrySendAsync("do not replay", true,
                    () => new(live.Identity, running, true, false, false, false), budget.Token));
            }
            Assert.NotNull(captured);
            Assert.False(File.Exists(Path.Combine(root, "replay.json")));
        }
        finally { workspace.Delete(recursive: true); }
    }

}
