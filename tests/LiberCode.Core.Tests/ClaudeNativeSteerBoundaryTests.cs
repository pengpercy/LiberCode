using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeNativeSteerBoundaryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-steer-");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameProcessOrPromptLifecycleDoesNotAdvertiseSameTurnSteering(bool liveQuery)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude"), """
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            if [ "$LIVE_FIXTURE" = yes ]; then
                IFS= read -r attach || exit 3
                printf '%s\n' "$attach" > attached
                id=$(printf '%s' "$attach" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":["libercode"],"removed":[],"errors":{}}}}\n' "$id"
            fi
            IFS= read -r prompt || exit 4
            printf '%s\n' "$prompt" > prompts
            printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"running"}'
            printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
            printf '%s\n' '{"type":"command_lifecycle","command_uuid":"1e499dde-6402-48c9-9473-2b98bcfecdb2","state":"started","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
            printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"first native response"}]}}'
            while [ ! -f finish ]; do sleep 0.02; done
            printf '%s\n' '{"type":"result","subtype":"success","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","is_error":false,"result":"first native response"}'
            printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"idle"}'
            while IFS= read -r extra; do
                case "$extra" in
                    *'"subtype":"mcp_set_servers"'*'"servers":{}'*)
                        printf '%s\n' "$extra" > detached
                        id=$(printf '%s' "$extra" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                        printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":[],"removed":["libercode"],"errors":{}}}}\n' "$id" ;;
                    *) printf '%s\n' "$extra" >> unexpected ;;
                esac
            done
            """);
        var registrations = new List<ProviderNativeSteerRegistration?>();
        var launch = new ProviderLaunch(executable, liveQuery ? [ClaudeCliDriver.LiveQueryArgument] : [],
            new Dictionary<string, string> { ["LIVE_FIXTURE"] = liveQuery ? "yes" : "no" });
        var request = new ProviderTurnRequest(_root.FullName, "initial Claude prompt",
            new("fixture", ProviderDriverKind.Claude, "test", ""), RuntimeMode.ApprovalRequired,
            InteractionMode.Default, launch,
            Orchestrator: liveQuery ? new("/fixture/bridge", ["one-turn"]) : null,
            ConversationOwnerId: "fixture-thread", NativeSteerRunId: Guid.NewGuid(),
            RegisterNativeSteer: value => registrations.Add(value));
        using var driver = new ClaudeCliDriver(TimeSpan.FromSeconds(3));
        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var events = new List<ProviderStreamEvent>();
            await foreach (var entry in driver.ExecuteTurnAsync(request, deadline.Token))
            {
                events.Add(entry);
                if (entry.Kind != ProviderStreamEventKind.TextDelta) continue;
                Assert.Equal("first native response", entry.Text);
                Assert.All(registrations, Assert.Null);
                await File.WriteAllTextAsync(Path.Combine(_root.FullName, "finish"), "", deadline.Token);
            }
            Assert.Equal("first native response", Assert.Single(events, entry => entry.Kind == ProviderStreamEventKind.Completed).Text);
            Assert.DoesNotContain(events, entry => entry.Kind == ProviderStreamEventKind.Error);
        });
        Assert.All(registrations, Assert.Null);
        Assert.Contains("initial Claude prompt", Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "prompts"))));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
        Assert.Equal(liveQuery, File.Exists(Path.Combine(_root.FullName, "attached")));
        Assert.Equal(liveQuery, File.Exists(Path.Combine(_root.FullName, "detached")));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
