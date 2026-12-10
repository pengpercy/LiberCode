using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpPlanModeWireTests
{
    [Theory]
    [InlineData("""{"sessionId":"fixture-session","modes":{"currentModeId":"ask","availableModes":[{"id":"ask"},{"id":"plan"}]}}""",
        "session/set_mode", "modeId", "plan", null)]
    [InlineData("""{"sessionId":"fixture-session","configOptions":[{"category":"mode","id":"provider-mode","currentValue":"ask","options":[{"value":"ask"},{"value":"plan"}]}]}""",
        "session/set_config_option", "value", "plan", "provider-mode")]
    [InlineData("""{"sessionId":"fixture-session","modes":{"currentModeId":"ask","availableModes":[{"id":"ask"}]}}""",
        null, null, null, null)]
    public async Task SelectsNativePlanModeBeforePrompt(string session, string? method, string? valueField,
        string? value, string? configId)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-plan-mode-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r init || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r setup || exit 12
                printf '%s\n' '__SESSION__'
                IFS= read -r mode || exit 13
                printf '%s\n' "$mode" > mode.json
                case "$mode" in
                    *'"method":"session/set_mode"'*|*'"method":"session/set_config_option"'*) ;;
                    *) exit 14 ;;
                esac
                printf '%s\n' '{"jsonrpc":"2.0","id":5,"result":{}}'
                IFS= read -r prompt || exit 15
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """.Replace("__SESSION__", """{"jsonrpc":"2.0","id":2,"result":""" + session + "}",
                    StringComparison.Ordinal) + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Outline the test plan.",
                new("fixture", ProviderDriverKind.OpenCode, "default", ""), RuntimeMode.ApprovalRequired,
                InteractionMode.Plan, new(executable, [], new Dictionary<string, string>()));
            var events = new List<ProviderStreamEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var driver = new AcpClientDriver(ProviderDriverKind.OpenCode);
            await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token))
                events.Add(item);

            var modePath = Path.Combine(root.FullName, "mode.json");
            var promptPath = Path.Combine(root.FullName, "prompt.json");
            if (method is null)
            {
                Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(events).Kind);
                Assert.False(File.Exists(modePath));
                Assert.False(File.Exists(promptPath));
                return;
            }

            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            using var mode = JsonDocument.Parse(await File.ReadAllTextAsync(modePath, timeout.Token));
            Assert.Equal(method, mode.RootElement.GetProperty("method").GetString());
            var parameters = mode.RootElement.GetProperty("params");
            Assert.Equal("fixture-session", parameters.GetProperty("sessionId").GetString());
            Assert.Equal(value, parameters.GetProperty(valueField!).GetString());
            if (configId is not null) Assert.Equal(configId, parameters.GetProperty("configId").GetString());
            else Assert.False(parameters.TryGetProperty("configId", out _));
            using var prompt = JsonDocument.Parse(await File.ReadAllTextAsync(promptPath, timeout.Token));
            Assert.Equal("session/prompt", prompt.RootElement.GetProperty("method").GetString());
        }
        finally { root.Delete(recursive: true); }
    }
}
