using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PiTurnSelectionTests
{
    [Theory]
    [InlineData("exact", true)]
    [InlineData("wrong-pair", false)]
    [InlineData("ambiguous", false)]
    [InlineData("inventory-error", false)]
    [InlineData("thinking-denied", false)]
    [InlineData("approval-during-selection", false)]
    public async Task ExplicitModelUsesSameProcessExactInventoryAndAcknowledgementBeforePrompt(string variant, bool allowed)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-pi-select-");
        try
        {
            var profile = Path.Combine(root.FullName, "test profile");
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "pi"), """
                #!/bin/sh
                [ "$PI_CODING_AGENT_DIR" = "$PWD/test profile" ] || exit 10
                [ "$*" = '--mode rpc --no-session --no-approve --agent-dir test profile --model provider/region/model/family --thinking xhigh' ] || exit 11
                IFS= read -r line || exit 12
                printf '%s\n' "$line" >> frames
                case "$line" in *'"id":"1","type":"get_available_models"'*) ;; *) exit 13 ;; esac
                if [ "$TEST_VARIANT" = inventory-error ]; then
                  printf '%s\n' '{"id":"1","type":"response","command":"get_available_models","success":false,"error":"fixture-secret"}'
                elif [ "$TEST_VARIANT" = ambiguous ]; then
                  printf '%s\n' '{"id":"1","type":"response","command":"get_available_models","success":true,"data":{"models":[{"provider":"provider/region","id":"model/family"},{"provider":"provider","id":"region/model/family"}]}}'
                else
                  printf '%s\n' '{"id":"1","type":"response","command":"get_available_models","success":true,"data":{"models":[{"provider":"provider/region","id":"model/family"},{"provider":"another","id":"model/family"}]}}'
                fi
                IFS= read -r line || exit 14
                printf '%s\n' "$line" >> frames
                case "$line" in *'"id":"2","type":"get_state"'*) ;; *) exit 15 ;; esac
                case "$TEST_VARIANT" in
                  approval-during-selection)
                    printf '%s\n' '{"id":"ext","type":"extension_ui_request","method":"confirm","title":"fixture-secret"}'
                    ;;
                  wrong-pair)
                    printf '%s\n' '{"id":"2","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"provider","id":"region/model/family"},"thinkingLevel":"xhigh"}}'
                    ;;
                  thinking-denied)
                    printf '%s\n' '{"id":"2","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"provider/region","id":"model/family"},"thinkingLevel":"high"}}'
                    ;;
                  *)
                    printf '%s\n' '{"id":"2","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"provider/region","id":"model/family"},"thinkingLevel":"xhigh"}}'
                    ;;
                esac
                IFS= read -r line || exit 16
                printf '%s\n' "$line" >> frames
                case "$line" in *'"id":"prompt","type":"prompt","message":"synthetic user turn"'*) ;; *) exit 19 ;; esac
                printf '%s\n' '{"type":"agent_end"}'
                """);
            var launch = new ProviderLaunch(binary,
                ["--provider=old", "--model=old", "--thinking=low", "--agent-dir", "test profile"],
                new Dictionary<string, string> { ["PI_CODING_AGENT_DIR"] = profile, ["TEST_VARIANT"] = variant });
            var request = new ProviderTurnRequest(root.FullName, "synthetic user turn",
                new("test", ProviderDriverKind.Pi, "provider/region/model/family", "xhigh"),
                RuntimeMode.FullAccess, InteractionMode.Default, launch);
            var events = await CaptureAsync(request);
            var frames = await File.ReadAllLinesAsync(Path.Combine(root.FullName, "frames"));
            if (allowed)
            {
                Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
                Assert.Contains("synthetic user turn", frames[^1]);
                Assert.Equal(3, frames.Length);
            }
            else
            {
                var error = Assert.Single(events);
                Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
                Assert.Contains("消息未发送", error.Text);
                Assert.DoesNotContain("fixture-secret", error.Text);
                Assert.DoesNotContain(frames, frame => frame.Contains("\"type\":\"prompt\"", StringComparison.Ordinal));
                Assert.DoesNotContain(frames, frame => frame.Contains("extension_ui_response", StringComparison.Ordinal));
                if (variant == "ambiguous") Assert.Single(frames);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("/compact", null)]
    [InlineData("  /compact\n只保留边界", null)]
    [InlineData("any text", "compact")]
    public async Task EphemeralCompactDoesNotOpenAnotherNativeProcessOrSendAPrompt(string text, string? command)
    {
        var request = new ProviderTurnRequest(Path.GetTempPath(), text, new("test", ProviderDriverKind.Pi, "default", ""),
            RuntimeMode.FullAccess, InteractionMode.Default, new("no-such-pi-executable", [], new Dictionary<string, string>()),
            Command: command, ResumeSessionId: "unconfirmed-prior-session");
        var error = Assert.Single(await CaptureAsync(request));
        Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
        Assert.Contains("需要已确认且空闲的原会话", error.Text);
    }

    private static async Task<List<ProviderStreamEvent>> CaptureAsync(ProviderTurnRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in ProviderSetup.ExecutePiTurnAsync(request, deadline.Token)) events.Add(item);
        return events;
    }
}
