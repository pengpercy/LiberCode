using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeDynamicMcpTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-dynamic-mcp-");

    [Theory]
    [InlineData("success")]
    [InlineData("rejected")]
    [InlineData("foreign")]
    [InlineData("detach-rejected")]
    [InlineData("custom-config")]
    [InlineData("settings-opt-in")]
    public async Task LocalOptInAttachesOnlyThisBridgeAndFallsBackOnlyBeforeTheUserPrompt(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude-fixture"), """
            #!/bin/sh
            case " $* " in *" --mcp-config "*) mode=static;; *) mode=dynamic;; esac
            printf '%s\n' "$mode" >> launches
            [ -z "$LIBERCODE_CLAUDE_DYNAMIC_MCP" ] || exit 12
            case " $* " in *" --libercode-dynamic-mcp "*) exit 13;; esac
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            if [ "$mode" = dynamic ]; then
                IFS= read -r attach || exit 3
                printf '%s\n' "$attach" > attach
                case "$FIXTURE_SCENARIO" in
                    rejected) printf '%s\n' '{"type":"control_response","response":{"subtype":"error","request_id":"libercode-attach-bridge","error":"PRIVATE-VENDOR-ERROR"}}';;
                    foreign) printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-attach-bridge","response":{"added":["libercode","someone-else"],"removed":[],"errors":{}}}}';;
                    *) printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-attach-bridge","response":{"added":["libercode"],"removed":[],"errors":{}}}}';;
                esac
            fi
            IFS= read -r prompt || exit 4
            printf '%s\n' "$prompt" >> prompts
            printf '%s\n' '{"type":"result","is_error":false,"result":"fixture complete"}'
            if [ "$mode" = dynamic ]; then
                IFS= read -r detach || exit 5
                printf '%s\n' "$detach" > detach
                if [ "$FIXTURE_SCENARIO" = detach-rejected ]; then
                    printf '%s\n' '{"type":"control_response","response":{"subtype":"error","request_id":"libercode-detach-bridge","error":"PRIVATE-DETACH-ERROR"}}'
                    IFS= read -r unexpected || exit 0
                    printf '%s\n' "$unexpected" > unexpected
                else
                    printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-detach-bridge","response":{"added":[],"removed":["libercode"],"errors":{}}}}'
                fi
            fi
            """);
        string[] args = scenario switch
        {
            "custom-config" => new[] { "--mcp-config", "{\"mcpServers\":{\"custom\":{}}}" },
            "settings-opt-in" => [ClaudeCliDriver.DynamicMcpArgument],
            _ => []
        };
        var launch = new ProviderLaunch(executable, args,
            new Dictionary<string, string>
            {
                [ClaudeCliDriver.DynamicMcpEnvironment] = scenario == "settings-opt-in" ? "0" : "1",
                ["FIXTURE_SCENARIO"] = scenario
            });
        var request = new ProviderTurnRequest(_root.FullName, "first and only prompt", new("fixture", ProviderDriverKind.Claude, "test", "default"),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, Orchestrator: new("/fixture/bridge", ["current-run-token"]));
        var events = await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var output = new List<ProviderStreamEvent>();
            await foreach (var evt in new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token)) output.Add(evt);
            return output;
        });

        var fallback = scenario is "rejected" or "foreign";
        string[] launches = scenario == "custom-config" ? ["static"] : fallback ? ["dynamic", "static"] : ["dynamic"];
        Assert.Equal(launches, await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "launches")));
        Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
        Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
        Assert.DoesNotContain(events, evt => evt.Text.Contains("PRIVATE-", StringComparison.Ordinal));
        Assert.Equal(fallback, events.Any(evt => evt.Kind == ProviderStreamEventKind.PermissionNotice));
        var prompt = Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "prompts")));
        using (var user = JsonDocument.Parse(prompt))
        {
            Assert.Equal("user", user.RootElement.GetProperty("type").GetString());
            Assert.Contains("first and only prompt", prompt);
        }

        if (scenario == "custom-config")
        {
            Assert.False(File.Exists(Path.Combine(_root.FullName, "attach")));
            return;
        }
        using (var attach = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "attach"))))
        {
            var control = attach.RootElement.GetProperty("request");
            Assert.Equal("mcp_set_servers", control.GetProperty("subtype").GetString());
            var server = Assert.Single(control.GetProperty("servers").EnumerateObject());
            Assert.Equal("libercode", server.Name);
            Assert.Equal("current-run-token", server.Value.GetProperty("args")[0].GetString());
        }

        if (fallback)
        {
            Assert.False(File.Exists(Path.Combine(_root.FullName, "detach")));
            return;
        }
        using var detach = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "detach")));
        Assert.Equal("libercode-detach-bridge", detach.RootElement.GetProperty("request_id").GetString());
        Assert.Empty(detach.RootElement.GetProperty("request").GetProperty("servers").EnumerateObject());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
