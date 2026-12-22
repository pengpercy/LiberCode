using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class T3PiOwnedRetryLifecycleTests(ITestOutputHelper log)
{
    private const string NativeId = "e5637585-4a24-4b3d-8a2a-f35d19db255d";

    [Fact]
    public async Task OwnedRetryIntermediateEndDoesNotSettleOrRetireLaterApproval()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-pi-owned-retry-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "pi-fixture"), """
                #!/bin/sh
                [ "$1" = --mode ] && [ "$2" = rpc ] && [ "$3" = --session-dir ] || exit 5
                bucket=$4
                native=e5637585-4a24-4b3d-8a2a-f35d19db255d
                file="$bucket/2026-12-08T12-00-00.000Z_$native.jsonl"
                [ ! -e "$file" ] || exit 6
                count=0
                streaming=false
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> frames
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"type":"get_state"'*)
                      printf '{"id":%s,"type":"response","command":"get_state","success":true,"data":{"sessionId":"%s","sessionFile":"%s","messageCount":%s,"isStreaming":%s,"isCompacting":false}}\n' "$id" "$native" "$file" "$count" "$streaming"
                      ;;
                    *'"type":"prompt"'*)
                      [ "$count" = 0 ] || exit 7
                      printf '{"type":"session","id":"%s","cwd":"%s"}\n' "$native" "$PWD" > "$file"
                      count=2
                      streaming=true
                      printf '%s\n' '{"id":"prompt","type":"response","command":"prompt","success":true}' '{"type":"agent_start"}' '{"type":"agent_end","messages":[],"willRetry":true}' '{"type":"auto_retry_start","attempt":1,"maxAttempts":3,"delayMs":3000,"errorMessage":"PRIVATE-RETRY-FIXTURE"}' '{"type":"auto_retry_end","success":true,"attempt":1}' '{"type":"agent_start"}' '{"type":"extension_ui_request","id":"retry-approval","method":"confirm","title":"Synthetic confirmation","message":"No operation is performed."}'
                      ;;
                    *'"type":"extension_ui_response"'*)
                      case "$line" in *'"id":"retry-approval"'*'"confirmed":false'*) ;; *) exit 8 ;; esac
                      streaming=false
                      printf '%s\n' '{"type":"message_update","assistantMessageEvent":{"type":"text_delta","delta":"Recovered synthetic answer."}}' '{"type":"agent_end","messages":[],"willRetry":false}' '{"type":"agent_settled"}'
                      ;;
                    *'"type":"abort"'*) exit 0 ;;
                    *) exit 9 ;;
                  esac
                done
                """);

            var request = new ProviderTurnRequest(root.FullName, "Synthetic original prompt.",
                new("fixture", ProviderDriverKind.Pi, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string>()),
                SessionDirectory: Path.Combine(root.FullName, "managed"),
                ConversationOwnerId: "fixture-owner", PiSessionScope: "fixture-pi-scope");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var output = new List<ProviderStreamEvent>();
                await foreach (var evt in ProviderSetup.ExecutePiTurnAsync(request, timeout.Token))
                {
                    output.Add(evt);
                    if (evt.Kind == ProviderStreamEventKind.ApprovalRequired)
                        Assert.True(evt.Approval!.TryDecide(ProviderApprovalDecision.Deny));
                }
                return output;
            });

            // Prove setup and ownership before the semantic red. A failed launch,
            // missing prompt, invalid scope or broken fake session is not a red.
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            Assert.Equal(NativeId, Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity).Text);
            var frames = File.ReadAllLines(Path.Combine(root.FullName, "frames")).Select(line =>
            {
                using var json = JsonDocument.Parse(line);
                return json.RootElement.Clone();
            }).ToArray();
            var prompt = Assert.Single(frames, frame => frame.GetProperty("type").GetString() == "prompt");
            Assert.Equal("Synthetic original prompt.", prompt.GetProperty("message").GetString());
            log.WriteLine("native Pi retry preflight: one original prompt and exact owned SessionIdentity; completed without error");

            // The old implementation returns Completed at the intermediate
            // agent_end, losing both the later confirmation and recovered text.
            var recovered = events.Any(evt => evt is { Kind: ProviderStreamEventKind.TextDelta, Text: "Recovered synthetic answer." });
            if (!recovered && !events.Any(evt => evt.Kind is ProviderStreamEventKind.ApprovalRequired or ProviderStreamEventKind.ApprovalResolved) &&
                !frames.Any(frame => frame.GetProperty("type").GetString() == "extension_ui_response"))
                log.WriteLine("native Pi retry old outcome: premature Completed before later approval or recovered answer");
            Assert.True(recovered,
                "native Pi retry red: owned retry must preserve the later confirmation and recovered answer before settling");
            Assert.DoesNotContain(events, evt => evt.Text.Contains("PRIVATE-RETRY-FIXTURE", StringComparison.Ordinal) ||
                (evt.Detail?.Contains("PRIVATE-RETRY-FIXTURE", StringComparison.Ordinal) ?? false));
            var approval = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
            Assert.Same(approval.Approval, Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalResolved).Approval);
            var reply = Assert.Single(frames, frame => frame.GetProperty("type").GetString() == "extension_ui_response");
            Assert.Equal("retry-approval", reply.GetProperty("id").GetString());
            Assert.False(reply.GetProperty("confirmed").GetBoolean());
        }
        finally { root.Delete(recursive: true); }
    }
}
