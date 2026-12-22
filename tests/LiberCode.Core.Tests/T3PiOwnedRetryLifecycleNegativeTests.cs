using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PiOwnedRetryLifecycleNegativeTests
{
    [Fact]
    public void ARegisteredCompactTransportNeverReopensRetryAdmission()
    {
        var retry = new PiOwnedRetry(enabled: true, hasCompactTransport: true);
        PiOwnedRetry.Decision Observe(string json)
        {
            using var frame = JsonDocument.Parse(json);
            return retry.Observe(frame.RootElement);
        }
        Assert.Equal(PiOwnedRetry.Decision.Ordinary,
            Observe("""{"id":"prompt","type":"response","command":"prompt","success":true}"""));
        Assert.Equal(PiOwnedRetry.Decision.Ordinary, Observe("""{"type":"agent_start"}"""));
        Assert.Equal(PiOwnedRetry.Decision.Reject, Observe("""{"type":"agent_end","willRetry":true}"""));
        Assert.Equal(PiOwnedRetry.Decision.Reject,
            Observe("""{"type":"auto_retry_start","attempt":1,"maxAttempts":3,"delayMs":3000}"""));
        Assert.Equal(PiOwnedRetry.Decision.Reject,
            Observe("""{"type":"auto_retry_end","attempt":1,"success":true}"""));
    }

    [Theory]
    [InlineData("failed", 2)]
    [InlineData("mismatched-end", 1)]
    [InlineData("malformed-end", 0)]
    [InlineData("prior-approval", 0)]
    [InlineData("escaped-prior-approval", 0)]
    [InlineData("during-approval", 1)]
    [InlineData("early-settle", 1)]
    [InlineData("eof", 1)]
    [InlineData("unmatched-retry", 0)]
    [InlineData("duplicate-prompt-response", 1)]
    [InlineData("probe-streaming", 1)]
    [InlineData("probe-compacting", 1)]
    [InlineData("probe-contradiction", 1)]
    public async Task RetryNeverReplaysPromptOrCarriesAnUnsettledApproval(string mode, int updates)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-pi-retry-negative-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "pi-fixture"), """
                #!/bin/sh
                [ "$1" = --mode ] && [ "$2" = rpc ] && [ "$3" = --session-dir ] || exit 5
                bucket=$4
                native=e5637585-4a24-4b3d-8a2a-f35d19db255d
                file="$bucket/2026-12-08T12-00-00.000Z_$native.jsonl"
                count=0
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> frames
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"type":"get_state"'*)
                      streaming=false
                      compacting=false
                      if [ "$count" = 2 ]; then
                        case "$MODE" in
                          probe-streaming) streaming=true ;;
                          probe-compacting) compacting=true ;;
                          probe-contradiction)
                            printf '%s\n' '{"type":"auto_retry_end","attempt":1,"success":false,"finalError":"PRIVATE-RETRY-FIXTURE"}' ;;
                        esac
                      fi
                      printf '{"id":%s,"type":"response","command":"get_state","success":true,"data":{"sessionId":"%s","sessionFile":"%s","messageCount":%s,"isStreaming":%s,"isCompacting":%s}}\n' "$id" "$native" "$file" "$count" "$streaming" "$compacting"
                      ;;
                    *'"type":"prompt"'*)
                      [ "$count" = 0 ] || exit 7
                      printf '{"type":"session","id":"%s","cwd":"%s"}\n' "$native" "$PWD" > "$file"
                      count=2
                      printf '%s\n' '{"id":"prompt","type":"response","command":"prompt","success":true}' '{"type":"agent_start"}'
                      case "$MODE" in
                        unmatched-retry)
                          printf '%s\n' '{"type":"auto_retry_start","attempt":1,"maxAttempts":3,"delayMs":3000}' '{"type":"auto_retry_end","attempt":1,"success":false}' '{"type":"agent_settled"}'
                          continue ;;
                        malformed-end)
                          printf '%s\n' '{"type":"agent_end","willRetry":"true"}' '{"type":"agent_settled"}'
                          continue ;;
                        prior-approval)
                          printf '%s\n' '{"type":"extension_ui_request","id":"previous","method":"confirm","title":"Synthetic prior","message":"No operation is performed."}' ;;
                        escaped-prior-approval)
                          printf '%s\n' '{"type":"extension_ui_requ\u0065st","id":"previous","method":"confirm","title":"Synthetic prior","message":"No operation is performed."}' ;;
                      esac
                      case "$MODE" in
                        escaped-prior-approval)
                          printf '%s\n' '{"type":"agent_\u0065nd","messages":[],"willRetry":true}' ;;
                        *)
                          printf '%s\n' '{"type":"agent_end","messages":[],"willRetry":true}' ;;
                      esac
                      printf '%s\n' '{"type":"auto_retry_start","attempt":1,"maxAttempts":3,"delayMs":3000,"errorMessage":"PRIVATE-RETRY-FIXTURE"}'
                      case "$MODE" in
                        failed)
                          printf '%s\n' '{"type":"auto_retry_start","attempt":3,"maxAttempts":3,"delayMs":12000,"errorMessage":"PRIVATE-RETRY-FIXTURE"}' '{"type":"auto_retry_end","attempt":3,"success":false,"finalError":"PRIVATE-RETRY-FIXTURE"}' '{"type":"agent_settled"}' ;;
                        probe-streaming|probe-compacting|probe-contradiction)
                          printf '%s\n' '{"type":"auto_retry_end","attempt":1,"success":true}' '{"type":"agent_end","willRetry":false}' ;;
                        duplicate-prompt-response)
                          printf '%s\n' '{"id":"prompt","type":"response","command":"prompt","success":false,"error":"PRIVATE-RETRY-FIXTURE"}' '{"type":"agent_settled"}' ;;
                        mismatched-end)
                          printf '%s\n' '{"type":"auto_retry_end","attempt":2,"success":true}' '{"type":"agent_settled"}' ;;
                        prior-approval|escaped-prior-approval)
                          printf '%s\n' '{"type":"auto_retry_end","attempt":1,"success":true}' '{"type":"agent_settled"}' ;;
                        during-approval)
                          printf '%s\n' '{"type":"extension_ui_request","id":"during","method":"confirm","title":"Synthetic during","message":"No operation is performed."}' '{"type":"auto_retry_end","attempt":1,"success":true}' '{"type":"agent_settled"}' ;;
                        early-settle)
                          printf '%s\n' '{"type":"agent_end","willRetry":false}' ;;
                        eof) exit 0 ;;
                        *) exit 8 ;;
                      esac
                      ;;
                    *'"type":"extension_ui_response"'*) exit 9 ;;
                    *'"type":"abort"'*) exit 0 ;;
                    *) exit 10 ;;
                  esac
                done
                """);
            var request = new ProviderTurnRequest(root.FullName, "Synthetic original prompt.",
                new("fixture", ProviderDriverKind.Pi, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string> { ["MODE"] = mode }),
                SessionDirectory: Path.Combine(root.FullName, "managed"),
                ConversationOwnerId: "fixture-owner", PiSessionScope: "fixture-pi-scope");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var result = new List<ProviderStreamEvent>();
                await foreach (var evt in ProviderSetup.ExecutePiTurnAsync(request, timeout.Token))
                    result.Add(evt); // never approve, even if the first frame arrives before read-ahead
                return result;
            });
            var error = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            Assert.Equal(error, events[^1]);
            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
            if (mode != "eof") Assert.Equal("Pi 原生重试未成功确认。未重新发送消息。", error.Text);
            Assert.DoesNotContain(events, evt => evt.Text.Contains("PRIVATE-RETRY-FIXTURE", StringComparison.Ordinal) ||
                (evt.ProviderRetry?.Detail.Contains("PRIVATE-RETRY-FIXTURE", StringComparison.Ordinal) ?? false));
            var progress = events.Where(evt => evt.Kind == ProviderStreamEventKind.ProviderRetryUpdated)
                .Select(evt => Assert.IsType<ProviderRetryProgress>(evt.ProviderRetry)).ToArray();
            Assert.Equal(updates, progress.Length);
            if (updates > 0)
            {
                Assert.Equal(1, progress[0].Attempt);
                Assert.Equal(3, progress[0].MaxAttempts);
                Assert.All(progress, item => Assert.Equal(progress[0].StartedAt, item.StartedAt));
            }
            if (mode == "failed") Assert.Equal(3, progress[^1].Attempt);
            if (mode is not ("prior-approval" or "escaped-prior-approval"))
                Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
            var frames = File.ReadAllLines(Path.Combine(root.FullName, "frames")).Select(line =>
            {
                using var json = JsonDocument.Parse(line);
                return json.RootElement.Clone();
            }).ToArray();
            Assert.Equal("Synthetic original prompt.", Assert.Single(frames, frame => frame.GetProperty("type").GetString() == "prompt")
                .GetProperty("message").GetString());
            Assert.DoesNotContain(frames, frame => frame.GetProperty("type").GetString() == "extension_ui_response");
            // These three cases must reach the existing second get_state
            // probe; otherwise an unrelated early refusal is not evidence.
            if (mode.StartsWith("probe-", StringComparison.Ordinal))
            {
                var probes = frames.Where(frame => frame.GetProperty("type").GetString() == "get_state").ToArray();
                Assert.Equal(2, probes.Length);
                Assert.NotEqual(probes[0].GetProperty("id").GetString(), probes[1].GetProperty("id").GetString());
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
