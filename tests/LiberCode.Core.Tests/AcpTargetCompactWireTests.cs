using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpTargetCompactWireTests
{
    [Theory]
    [InlineData("plan", "compact", false, true, 1)]
    [InlineData("plan", "compact", false, false, 0)]
    [InlineData("plan", "compact", false, false, 2)]
    [InlineData("plan", "compact", true, true, 1)]
    [InlineData("compact", "plan", false, false, 1)]
    [InlineData("compact", "", false, false, 1)]
    [InlineData("plan", "compact", true, false, 1)]
    public async Task ManualCompactUsesOnlyTheResumedSessionsAdvertisedCommands(
        string currentCommand, string targetCommand, bool late, bool allowed, int consentMode)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-target-compact-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r initialize || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r resume || exit 12
                printf '%s\n' "$resume" > resume.json
                update() { printf '%s\n' "{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"$1\",\"update\":$2}}"; }
                commands() { update "$1" "{\"sessionUpdate\":\"available_commands_update\",\"availableCommands\":[{\"name\":\"$2\",\"description\":\"fixture command\"}]}"; }
                commands 'current-session' "$CURRENT_COMMAND"
                update 'target-session' '{"sessionUpdate":"state_update","state":"idle"}'
                if [ "$LATE" = 0 ] && [ -n "$TARGET_COMMAND" ]; then commands 'target-session' "$TARGET_COMMAND"; fi
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"target-session"}}'
                if [ "$LATE" = 1 ]; then
                    sleep 0.05
                    printf '%s\n' '{"jsonrpc":"2.0","id":70,"method":"fixture/barrier"}'
                    IFS= read -r barrier || exit 13
                    printf '%s\n' "$barrier" > barrier.json
                    if [ "$BUSY_ON_WAKE" = 1 ]; then
                        update 'target-session' '{"sessionUpdate":"state_update","state":"running"}'
                    fi
                    commands 'target-session' "$TARGET_COMMAND"
                fi
                if IFS= read -r prompt; then printf '%s\n' "$prompt" > prompt.json; fi
                [ -f prompt.json ] || exit 0
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"compact-input"}}'
                update 'target-session' '{"sessionUpdate":"user_message","messageId":"compact-input"}'
                update 'target-session' '{"sessionUpdate":"state_update","state":"running"}'
                update 'target-session' '{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}'
                if IFS= read -r extra; then printf '%s\n' "$extra" > extra.json; fi
                """);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var request = new ProviderTurnRequest(root.FullName, "/compact",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string>
                {
                    ["CURRENT_COMMAND"] = currentCommand,
                    ["TARGET_COMMAND"] = targetCommand,
                    ["LATE"] = late ? "1" : "0",
                    ["BUSY_ON_WAKE"] = late && !allowed ? "1" : "0"
                }), new(AcpV2Preview: true), ResumeSessionId: "target-session")
            {
                RequireExactResume = true,
                ConversationOwnerId = "fixture-owner"
            };
            typeof(ProviderTurnRequest).GetProperty("ExplicitAcpCompaction")?.SetValue(request, true);
            var stillAuthorized = true;
            if (consentMode != 0)
                typeof(ProviderTurnRequest).GetProperty("ConfirmExplicitAcpCompaction")?.SetValue(request, (Func<bool>)(() => stillAuthorized));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var result = new List<ProviderStreamEvent>();
                await foreach (var e in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, timeout.Token))
                {
                    result.Add(e);
                    if (consentMode == 2 && e.Kind == ProviderStreamEventKind.PermissionNotice) stillAuthorized = false;
                }
                return result;
            });

            Assert.True(File.Exists(Path.Combine(root.FullName, "resume.json")),
                "An authorized local /compact must reach native session/resume for its target catalog.");
            using var resume = Read("resume.json");
            Assert.Equal("session/resume", resume.RootElement.GetProperty("method").GetString());
            Assert.Equal("target-session", resume.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            Assert.False(File.Exists(Path.Combine(root.FullName, "extra.json")));
            if (allowed)
            {
                if (late)
                {
                    using var barrier = Read("barrier.json");
                    Assert.Equal(70, barrier.RootElement.GetProperty("id").GetInt32());
                    Assert.False(barrier.RootElement.TryGetProperty("method", out _),
                        "The driver answers the pre-advertisement barrier instead of sending a prompt.");
                }
                Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
                Assert.Single(events, item => item.Kind == ProviderStreamEventKind.Completed);
                Assert.Equal("target-session", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text);
                using var prompt = Read("prompt.json");
                Assert.Equal("session/prompt", prompt.RootElement.GetProperty("method").GetString());
                var args = prompt.RootElement.GetProperty("params");
                Assert.Equal("target-session", args.GetProperty("sessionId").GetString());
                var part = Assert.Single(args.GetProperty("prompt").EnumerateArray());
                Assert.Equal("text", part.GetProperty("type").GetString());
                Assert.Equal("/compact", part.GetProperty("text").GetString());
            }
            else
            {
                var refusal = Assert.Single(events, item => item.Kind == ProviderStreamEventKind.Error);
                Assert.Equal("AcpCompactUnsupported", refusal.ResumeRefusal?.ToString());
                Assert.DoesNotContain(events, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.SessionIdentity);
                Assert.False(File.Exists(Path.Combine(root.FullName, "prompt.json")));
            }
        }
        finally { root.Delete(recursive: true); }

        JsonDocument Read(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, file)));
    }
}
