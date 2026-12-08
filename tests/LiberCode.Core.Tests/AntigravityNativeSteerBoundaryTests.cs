using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AntigravityNativeSteerBoundaryTests
{
    [Theory]
    [InlineData("1.4.9")]
    [InlineData("agy_acp_server_1.5.0")]
    [InlineData("v1.5.1")]
    [InlineData("999.0.0")]
    [InlineData("unknown")]
    [InlineData("")]
    public async Task ManagedAcpAdvertisesNoNativeLeaseWithoutAnExactTurnReceipt(string version)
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
}
