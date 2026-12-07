using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderTransportIsolationTests
{
    [Fact]
    public async Task ReusedCodexProcessDiscardsLateForeignApprovalAndIgnoresOldTextAndCompletion()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-delayed-codex-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), """
                #!/bin/sh
                printf '%s\n' "$$" >> "$CODEX_HOME/pids"
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> "$CODEX_HOME/wire"
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"method":"initialize"'*)
                      printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
                    *'"method":"initialized"'*) ;;
                    *'"method":"thread/start"'*)
                      if [ -f "$CODEX_HOME/a-finished" ]; then
                        native=native-b
                        printf '%s\n' '{"id":902,"method":"item/commandExecution/requestApproval","params":{"threadId":"native-a","turnId":"turn-native-a","itemId":"before-startup","command":"old request during setup"}}'
                      else native=native-a; fi
                      printf '{"id":%s,"result":{"thread":{"id":"%s"}}}\n' "$id" "$native" ;;
                    *'"method":"turn/start"'*)
                      printf '{"id":%s,"result":{"turn":{"id":"turn-%s"}}}\n' "$id" "$native"
                      if [ "$native" = "native-a" ]; then
                        printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"native-a","turnId":"turn-native-a","itemId":"one","delta":"reply A"}}'
                        printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-a","turn":{"id":"turn-native-a","status":"completed"}}}'
                      else
                        printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"native-a","turnId":"turn-native-a","itemId":"one","delta":"foreign A should not leak"}}'
                        printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-a","turn":{"id":"turn-native-a","status":"completed"}}}'
                        printf '%s\n' '{"id":902,"method":"item/commandExecution/requestApproval","params":{"threadId":"native-a","turnId":"turn-native-a","itemId":"stale","command":"foreign A should not be approved"}}'
                        printf '%s\n' '{"id":902,"method":"item/commandExecution/requestApproval","params":{"threadId":"native-b","turnId":"turn-native-b","itemId":"current","command":"current B approval"}}'
                        printf '%s\n' '{"method":"serverRequest/resolved","params":{"threadId":"native-a","requestId":902}}'
                      fi ;;
                    *'"id":902'*)
                      printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"native-b","turnId":"turn-native-b","itemId":"two","delta":"reply B"}}'
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-b","turn":{"id":"turn-native-b","status":"completed"}}}' ;;
                    *'"method":"thread/unsubscribe"'*)
                      printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                      printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native" ;;
                    *) exit 22 ;;
                  esac
                done
                """ + "\n");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var router = new ProviderRouter();
            var adapter = Assert.IsAssignableFrom<IStreamingProviderDriver>(router.Resolve(ProviderDriverKind.Codex));
            var request = new ProviderTurnRequest(root.FullName, "prompt A",
                new("fixture-codex", ProviderDriverKind.Codex, "fixture-model", ""), RuntimeMode.ApprovalRequired,
                InteractionMode.Default,
                new ProviderLaunch(binary, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName }),
                new ProviderConfiguration(BinaryPath: binary, HomePath: root.FullName),
                Orchestrator: new("/fixture/libercode", ["bridge-a"]), ConversationOwnerId: "conversation-a",
                CodexThreadReuseScope: "same-runtime-scope");

            var first = await RunAsync(adapter, request, timeout.Token);
            Assert.Equal("reply A", Assert.Single(first, item => item.Kind == ProviderStreamEventKind.TextDelta).Text);
            Assert.Equal(ProviderStreamEventKind.Completed, first[^1].Kind);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "a-finished"), "", timeout.Token);

            var second = await RunAsync(adapter, request with
            {
                Prompt = "prompt B", ConversationOwnerId = "conversation-b", Orchestrator = new("/fixture/libercode", ["bridge-b"])
            }, timeout.Token);
            Assert.Equal("native-b", Assert.Single(second, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text);
            Assert.Equal("reply B", Assert.Single(second, item => item.Kind == ProviderStreamEventKind.TextDelta).Text);
            var approval = Assert.IsType<ProviderApproval>(Assert.Single(second, item => item.Kind == ProviderStreamEventKind.ApprovalRequired).Approval);
            Assert.Contains("current B approval", approval.Action);
            Assert.Equal(ProviderStreamEventKind.Completed, second[^1].Kind);

            Assert.Single(await File.ReadAllLinesAsync(Path.Combine(root.FullName, "pids"), timeout.Token));
            var wire = await File.ReadAllLinesAsync(Path.Combine(root.FullName, "wire"), timeout.Token);
            Assert.Single(wire, line => line.Contains("\"method\":\"turn/start\"", StringComparison.Ordinal) &&
                line.Contains("prompt A", StringComparison.Ordinal));
            Assert.Single(wire, line => line.Contains("\"method\":\"turn/start\"", StringComparison.Ordinal) &&
                line.Contains("prompt B", StringComparison.Ordinal));
            Assert.Contains("\"decision\":\"decline\"", Assert.Single(wire, line => line.Contains("\"id\":902", StringComparison.Ordinal)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AmbiguousCodexDisconnectAfterDeliveryDoesNotReplayPromptOnAnyWorker()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-corrupt-codex-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), """
                #!/bin/sh
                printf '%s\n' "$$" >> "$CODEX_HOME/pids"
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> "$CODEX_HOME/wire"
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"method":"initialize"'*)
                      printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
                    *'"method":"initialized"'*) ;;
                    *'"method":"thread/start"'*)
                      if [ -f "$CODEX_HOME/allow-explicit-new-turn" ]; then native=fixture-native-new; else native=fixture-native; fi
                      printf '{"id":%s,"result":{"thread":{"id":"%s"}}}\n' "$id" "$native" ;;
                    *'"method":"turn/start"'*)
                      if [ ! -f "$CODEX_HOME/allow-explicit-new-turn" ]; then
                        # We read the prompt, then disconnect part way through a reply.
                        printf '%s' '{"id":'
                        exit 19
                      fi
                      printf '{"id":%s,"result":{"turn":{"id":"fixture-turn"}}}\n' "$id"
                      printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"fixture-turn","status":"completed"}}}\n' "$native" ;;
                    *'"method":"thread/unsubscribe"'*)
                      printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                      printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native" ;;
                    *) exit 22 ;;
                  esac
                done
                """ + "\n");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var router = new ProviderRouter();
            var adapter = Assert.IsAssignableFrom<IStreamingProviderDriver>(router.Resolve(ProviderDriverKind.Codex));
            var request = new ProviderTurnRequest(root.FullName, "delivered but not acknowledged",
                new("fixture-codex", ProviderDriverKind.Codex, "fixture-model", ""), RuntimeMode.ApprovalRequired,
                InteractionMode.Default,
                new ProviderLaunch(binary, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName }),
                new ProviderConfiguration(BinaryPath: binary, HomePath: root.FullName),
                Orchestrator: new("/fixture/libercode", ["bridge-a"]), ConversationOwnerId: "conversation-a",
                CodexThreadReuseScope: "same-runtime-scope");

            var failed = await RunAsync(adapter, request, timeout.Token);
            Assert.Equal([ProviderStreamEventKind.StartupPhase, ProviderStreamEventKind.Error], failed.Select(item => item.Kind));
            Assert.Single(await File.ReadAllLinesAsync(Path.Combine(root.FullName, "pids"), timeout.Token));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "allow-explicit-new-turn"), "", timeout.Token);

            var next = await RunAsync(adapter, request with { Prompt = "new explicit prompt" }, timeout.Token);
            Assert.Equal(ProviderStreamEventKind.Completed, next[^1].Kind);
            Assert.Equal(2, (await File.ReadAllLinesAsync(Path.Combine(root.FullName, "pids"), timeout.Token)).Distinct().Count());
            var prompts = (await File.ReadAllLinesAsync(Path.Combine(root.FullName, "wire"), timeout.Token))
                .Where(line => line.Contains("\"method\":\"turn/start\"", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, prompts.Length);
            Assert.Contains("delivered but not acknowledged", prompts[0]);
            Assert.Contains("new explicit prompt", prompts[1]);
            Assert.DoesNotContain("delivered but not acknowledged", prompts[1]);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<List<ProviderStreamEvent>> RunAsync(IStreamingProviderDriver driver, ProviderTurnRequest request,
        CancellationToken token)
    {
        var events = new List<ProviderStreamEvent>();
        await foreach (var evt in driver.ExecuteTurnAsync(request, token))
        {
            if (evt.Kind == ProviderStreamEventKind.ApprovalRequired)
                Assert.True(evt.Approval!.TryDecide(ProviderApprovalDecision.Deny));
            events.Add(evt);
        }
        return events;
    }
}
